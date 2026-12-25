//! Parameter sets and headers of slices.

// The numbers are written in groups that belong to different fields.
#![allow(clippy::unusual_byte_groupings)]

use super::bits::BitWriter;
use crate::slice::{Header, SliceType};
use codex_common::Color;

/// Sizes of the blocks. They are the same for every video, only the first two are the largest and smallest coding block.
pub const LOG2_CTB: usize = 6;
pub const LOG2_CB: usize = 3;
pub const CTB: usize = 1 << LOG2_CTB;
const LOG2_TB: u32 = 2;
const LOG2_MAX_TB: u32 = 5;
const LOG2_MAX_POC: u32 = 8;

/// Merge candidates in a slice
pub const MAX_MERGE: usize = 5;

/// QP of the PPS, slices contain only the difference to it.
const BASE_QP: i32 = 26;

/// What the parameter sets depend on
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Format {
    pub width: usize,
    pub height: usize,
    pub bit_depth: u8,
    pub color: Color,
    /// Pictures that a decoder has to store, with the current one
    pub buffered: usize,
    /// How many pictures can come before one that is shown earlier
    pub reordered: usize,
    /// Whether QP changes inside of a picture
    pub has_qp_delta: bool,
    /// Bits per second if they are known, for the level
    pub bit_rate: f64,
    pub frame_rate: f64,
}

impl Format {
    /// Size with all samples that are coded, the rest is cropped.
    pub fn coded_size(&self) -> (usize, usize) {
        (self.width.next_multiple_of(1 << LOG2_CB), self.height.next_multiple_of(1 << LOG2_CB))
    }

    /// The smallest level that allows this video, times 30. The second value is whether it needs the high tier.
    fn level(&self) -> (u8, bool) {
        // Level, samples of a picture, samples per second, kbit per second in main and high tier
        const LEVELS: [(u8, u32, u64, u32, u32); 13] = [
            (30, 36864, 552_960, 128, 128),
            (60, 122880, 3_686_400, 1500, 1500),
            (63, 245760, 7_372_800, 3000, 3000),
            (90, 552960, 16_588_800, 6000, 6000),
            (93, 983040, 33_177_600, 10000, 10000),
            (120, 2228224, 66_846_720, 12000, 30000),
            (123, 2228224, 133_693_440, 20000, 50000),
            (150, 8912896, 267_386_880, 25000, 100000),
            (153, 8912896, 534_773_760, 40000, 160000),
            (156, 8912896, 1_069_547_520, 60000, 240000),
            (180, 35651584, 1_069_547_520, 60000, 240000),
            (183, 35651584, 2_139_095_040, 120000, 480000),
            (186, 35651584, 4_278_190_080, 240000, 800000),
        ];
        let (width, height) = self.coded_size();
        let samples = width * height;
        let kbit = self.bit_rate / 1000.0;
        let has_space = |&(_, largest, rate, _, high): &(u8, u32, u64, u32, u32)| {
            let largest = largest as usize;
            let side = largest * 8;
            // Up to 6 pictures at the largest size, more if they are smaller
            let stored = if samples * 4 <= largest { 16 } else if samples * 2 <= largest { 12 } else if samples * 4 <= largest * 3 { 8 } else { 6 };
            samples <= largest
                && width * width <= side
                && height * height <= side
                && self.buffered <= stored
                && samples as f64 * self.frame_rate <= rate as f64
                && kbit <= high as f64
        };
        let &(level, _, _, main, _) = LEVELS.iter().find(|level| has_space(level)).unwrap_or(&LEVELS[12]);
        (level, kbit > main as f64)
    }

    /// Profile, tier and level: the 12 bytes that are in the VPS, in the SPS and in the hvcC box.
    pub fn profile(&self) -> [u8; 12] {
        let (level, is_high_tier) = self.level();
        let is_10 = self.bit_depth > 8;
        let mut out = [0; 12];
        out[0] = (is_high_tier as u8) << 5 | if is_10 { 2 } else { 1 };
        // Decoders for Main 10 can also decode Main
        out[1] = if is_10 { 0x20 } else { 0x60 };
        // Progressive, and only frames
        out[5] = 0x90;
        out[11] = level;
        out
    }

    fn buffers(&self, bits: &mut BitWriter) {
        bits.ue(self.buffered as u32 - 1);
        bits.ue(self.reordered as u32);
        bits.ue(0);
    }

    pub fn vps(&self) -> Vec<u8> {
        let mut bits = BitWriter::default();
        // Number 0, one layer, one temporal layer
        bits.bits(0b0000_11_000000_000_1, 16);
        bits.bits(0xffff, 16);
        self.profile().iter().for_each(|&byte| bits.bits(byte as u32, 8));
        bits.flag(true);
        self.buffers(&mut bits);
        bits.bits(0, 6);
        bits.ue(0);
        // Neither times nor extensions
        bits.bits(0, 2);
        bits.finish()
    }

    pub fn sps(&self) -> Vec<u8> {
        let mut bits = BitWriter::default();
        bits.bits(0b0000_000_1, 8);
        self.profile().iter().for_each(|&byte| bits.bits(byte as u32, 8));
        bits.ue(0);
        bits.ue(1);
        let (width, height) = self.coded_size();
        bits.ue(width as u32);
        bits.ue(height as u32);
        let is_cropped = (width, height) != (self.width, self.height);
        bits.flag(is_cropped);
        if is_cropped {
            for value in [0, width - self.width, 0, height - self.height] {
                bits.ue(value as u32 / 2);
            }
        }
        bits.ue(self.bit_depth as u32 - 8);
        bits.ue(self.bit_depth as u32 - 8);
        bits.ue(LOG2_MAX_POC - 4);
        bits.flag(true);
        self.buffers(&mut bits);
        bits.ue(LOG2_CB as u32 - 3);
        bits.ue((LOG2_CTB - LOG2_CB) as u32);
        bits.ue(LOG2_TB - 2);
        bits.ue(LOG2_MAX_TB - LOG2_TB);
        // Transform blocks are divided once with inter prediction, and not at all with intra prediction.
        bits.ue(1);
        bits.ue(0);
        // Scaling lists, asymmetric parts, SAO, PCM
        bits.bits(0b0010, 4);
        // No sets of references, they are in the slices. No long term references.
        bits.ue(0);
        bits.flag(false);
        // Temporal prediction of motion, strong smoothing
        bits.bits(0b11, 2);
        let color = self.color;
        let has_color = color != Color::default();
        bits.flag(has_color);
        if has_color {
            bits.bits(0b00_1_101, 6);
            bits.flag(color.is_full_range);
            bits.flag(true);
            for value in [color.primaries, color.transfer, color.matrix] {
                bits.bits(value as u32, 8);
            }
            bits.bits(0, 7);
        }
        bits.flag(false);
        bits.finish()
    }

    pub fn pps(&self) -> Vec<u8> {
        let mut bits = BitWriter::default();
        bits.ue(0);
        bits.ue(0);
        // Of these only sign hiding is used
        bits.bits(0b00_000_1_0, 7);
        bits.ue(0);
        bits.ue(0);
        bits.se(BASE_QP - 26);
        bits.bits(0, 2);
        bits.flag(self.has_qp_delta);
        if self.has_qp_delta {
            bits.ue((LOG2_CTB - super::LOG2_QP_GROUP) as u32);
        }
        bits.se(0);
        bits.se(0);
        // Offsets of slices, weights, lossless, tiles: nothing. Then wavefront.
        bits.bits(0b0000_01, 6);
        // Filters across slices and their settings, scaling lists, changed lists
        bits.bits(0, 4);
        bits.ue(0);
        bits.bits(0, 2);
        bits.finish()
    }
}

/// The header of the only slice of a picture. `sizes` are the ones of the rows of CTUs in bytes.
pub fn slice(header: &Header, is_idr: bool, sizes: &[usize]) -> Vec<u8> {
    let mut bits = BitWriter::default();
    bits.flag(true);
    if is_idr {
        bits.flag(false);
    }
    bits.ue(0);
    bits.ue(match header.kind {
        SliceType::B => 0,
        SliceType::P => 1,
        SliceType::I => 2,
    });
    if !is_idr {
        bits.bits(header.poc_lsb, LOG2_MAX_POC);
        bits.flag(false);
        let set = &header.short_term;
        bits.ue(set.before.len() as u32);
        bits.ue(set.after.len() as u32);
        for list in [&set.before, &set.after] {
            let mut last = 0i32;
            for &(poc, is_used) in list {
                bits.ue((poc - last).unsigned_abs() - 1);
                bits.flag(is_used);
                last = poc;
            }
        }
        bits.flag(header.temporal_mvp);
    }
    bits.flag(header.sao[0]);
    bits.flag(header.sao[1]);
    if header.kind != SliceType::I {
        let is_b = header.kind == SliceType::B;
        let counts = &header.ref_count[..if is_b { 2 } else { 1 }];
        let is_changed = counts.iter().any(|&count| count != 1);
        bits.flag(is_changed);
        if is_changed {
            counts.iter().for_each(|&count| bits.ue(count as u32 - 1));
        }
        if is_b {
            bits.flag(header.mvd_l1_zero);
        }
        if header.temporal_mvp {
            if is_b {
                bits.flag(header.collocated_list == 0);
            }
            if header.ref_count[header.collocated_list] > 1 {
                bits.ue(header.collocated_index as u32);
            }
        }
        bits.ue(5 - header.max_merge as u32);
    }
    bits.se(header.qp - BASE_QP);
    bits.ue(sizes.len() as u32 - 1);
    if let Some(largest) = sizes[..sizes.len() - 1].iter().max() {
        let length = 32 - (*largest as u32 - 1).leading_zeros().min(31);
        bits.ue(length - 1);
        for &size in &sizes[..sizes.len() - 1] {
            bits.bits(size as u32 - 1, length);
        }
    }
    bits.finish()
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::pps::Pps;
    use crate::sps::Sps;

    #[test]
    fn parameter_sets_can_be_read() {
        let color = Color { primaries: 9, transfer: 16, matrix: 9, is_full_range: true };
        let format = Format {
            width: 1918,
            height: 1080,
            bit_depth: 10,
            color,
            buffered: 5,
            reordered: 2,
            has_qp_delta: true,
            bit_rate: 0.0,
            frame_rate: 60.0,
        };
        let sps = Sps::parse(&format.sps()).unwrap();
        assert_eq!((sps.width, sps.height, sps.crop, sps.bit_depth), (1920, 1080, [0, 2, 0, 0], 10));
        assert_eq!((sps.color, sps.max_buffering, sps.max_reorder), (color, 5, 2));
        let pps = Pps::parse(&format.pps()).unwrap();
        assert!(pps.wavefront && pps.sign_hiding && !pps.transform_skip && pps.qp == 26);
        assert_eq!(format.level(), (123, false));
        assert_eq!(Format { width: 3840, height: 2160, bit_rate: 5e7, ..format }.level(), (153, true));
        assert_eq!(Format { width: 64, height: 64, buffered: 2, ..format }.level(), (30, false));
    }
}
