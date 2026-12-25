//! Encoder for profile 0, and profile 2 with 10 bits.
//!
//! Frames are held back to code them in another order: the last one of a group first, with better quality, then the one
//! in the middle and so on. So most frames are predicted from both directions.

mod block_search;
mod boolwriter;
mod cost;
mod filter_level;
mod forward;
mod frame;
mod group;
mod header;
mod intra_search;
mod metrics;
mod motion;
mod partition;
mod quantize;
mod rate;
mod scene;
mod search;
mod sink;
mod syntax;
#[cfg(test)]
mod tests;
mod tokens;
mod write;

use crate::frame::Picture;
use crate::header::Format;
use codex_common::{Chroma, Encoder, Error, Frame, Packet, Result};
use group::Groups;

/// What decides about the size of the video
#[derive(Clone, Copy, Debug, PartialEq)]
pub enum Rate {
    /// The same quality everywhere, from 1 (best) to 255. The number is the index of the quantizer for most frames,
    /// those from which others are predicted are better.
    Quality(u8),
    /// Bits per second on average
    Average(u32),
}

/// How much time is spent for making the video smaller
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Speed {
    Best,
    Good,
    Fast,
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Settings {
    pub rate: Rate,
    /// Frames per second, only used for [`Rate::Average`]
    pub frame_rate: f64,
    /// Largest distance between keyframes, there are more of them when the scene changes.
    pub keyframe_interval: u32,
    pub speed: Speed,
    /// 0 for as many as the computer has. The result is always the same.
    pub threads: usize,
}

impl Default for Settings {
    fn default() -> Self {
        Settings { rate: Rate::Quality(100), frame_rate: 30.0, keyframe_interval: 250, speed: Speed::Good, threads: 0 }
    }
}

/// What is tried for each speed
#[derive(Clone, Copy, Debug)]
struct Effort {
    /// Frames that are coded in another order, a power of two
    group: usize,
    uses_compound: bool,
    chooses_filter: bool,
    /// Largest step at the start of the search for motion, in samples
    motion_range: i32,
    /// Only references whose rough cost is less than this many times the best one are searched exactly.
    max_reference_cost: f32,
    /// Only references whose rough cost is less than this many times the best one are used for the halves of a block.
    max_similar_cost: f32,
    /// How much smaller the first step of the search is for the parts of a block, as a shift
    range_shift: u32,
    /// If the parts of a block cost less than this many times the whole, halves are not tried.
    min_split_gain: f32,
    /// How many modes are really tried after a rough estimate
    inter_modes: usize,
    intra_modes: usize,
    intra_modes_beside_inter: usize,
    /// Modes with a rough cost of more than this many times the best one are not tried.
    max_rough_cost: f32,
    max_intra_cost: f32,
    /// Number of sizes of transforms for each block
    transforms: usize,
    uses_rectangles: bool,
    /// Blocks smaller than 8x8
    uses_small_blocks: bool,
    /// Without shortcuts for simple blocks
    is_thorough: bool,
    /// Steps of the search for the level of the loop filter
    filter_tries: usize,
    tuning: Tuning,
}

/// Factors that were found by experiments, relative to the step of the quantizer or its square
#[derive(Clone, Copy, Debug)]
struct Tuning {
    lambda: f32,
    lambda_satd: f32,
    lambda_sad: f32,
    good_sad: f32,
    accepted_cost: f32,
    negligible_error: f32,
}

const TUNING: Tuning = Tuning {
    lambda: 0.115,
    lambda_satd: 0.38,
    lambda_sad: 0.5,
    good_sad: 0.2,
    accepted_cost: 0.6,
    negligible_error: 0.005,
};

impl Effort {
    fn new(speed: Speed) -> Self {
        let good = Effort {
            group: 16,
            uses_compound: true,
            chooses_filter: true,
            motion_range: 16,
            max_reference_cost: 1.3,
            max_similar_cost: 9.0,
            range_shift: 0,
            min_split_gain: 0.8,
            inter_modes: 2,
            intra_modes: 3,
            intra_modes_beside_inter: 1,
            max_rough_cost: 1.15,
            max_intra_cost: 1.2,
            transforms: 2,
            uses_rectangles: true,
            uses_small_blocks: true,
            is_thorough: false,
            filter_tries: 3,
            tuning: TUNING,
        };
        match speed {
            Speed::Best => Effort {
                motion_range: 32,
                max_reference_cost: 1.5,
                inter_modes: 4,
                intra_modes: 4,
                intra_modes_beside_inter: 2,
                max_rough_cost: 1.3,
                max_intra_cost: 1.5,
                transforms: 4,
                is_thorough: true,
                filter_tries: 6,
                ..good
            },
            Speed::Good => good,
            Speed::Fast => Effort {
                inter_modes: 1,
                intra_modes: 1,
                transforms: 1,
                uses_rectangles: false,
                uses_small_blocks: false,
                max_intra_cost: 0.9,
                filter_tries: 1,
                chooses_filter: false,
                motion_range: 8,
                max_reference_cost: 1.05,
                tuning: Tuning { accepted_cost: 1.5, ..TUNING },
                ..good
            },
        }
    }
}

/// Encodes VP9, several packets can be returned later than their frames.
pub struct Vp9Encoder {
    settings: Settings,
    groups: Option<Groups>,
}

impl Vp9Encoder {
    /// The size and the format are taken from the first frame.
    pub fn new(settings: Settings) -> Self {
        Vp9Encoder { settings, groups: None }
    }
}

impl Encoder for Vp9Encoder {
    /// If the size or the format changes, a new keyframe is started.
    fn encode(&mut self, frame: &Frame) -> Result<Vec<Packet>> {
        if !matches!(frame.chroma, Chroma::Yuv420 | Chroma::Monochrome) {
            return Err(Error::Unsupported("only 4:2:0 can be encoded"));
        }
        if !matches!(frame.bit_depth, 8 | 10) {
            return Err(Error::Unsupported("only 8 and 10 bits can be encoded"));
        }
        if !(1..=1 << 16).contains(&frame.width) || !(1..=1 << 16).contains(&frame.height) {
            return Err(Error::Unsupported("size of the picture"));
        }
        let format = Format { bit_depth: frame.bit_depth, shift_x: 1, shift_y: 1, color: frame.color };
        let max = 1 << frame.bit_depth;
        if frame.planes.iter().any(|plane| plane.data.iter().any(|&sample| sample >= max)) {
            return Err(Error::Invalid("a sample is too large"));
        }
        let picture = Picture::from_frame(frame, format)?;
        let mut packets = Vec::new();
        if self.groups.as_ref().is_some_and(|groups| !groups.is_same_format(&picture)) {
            packets = self.flush()?;
            self.groups = None;
        }
        let groups = self.groups.get_or_insert_with(|| Groups::new(&picture, &self.settings));
        groups.push(picture, frame.timestamp);
        packets.extend(groups.encode(false)?);
        Ok(packets)
    }

    /// Returns the packets of all frames that were held back. Afterwards a new video can be started.
    fn flush(&mut self) -> Result<Vec<Packet>> {
        match self.groups.take() {
            Some(mut groups) => groups.encode(true),
            None => Ok(Vec::new()),
        }
    }
}
