//! Encodes VP8 with one pass.

mod bits;
mod cost;
mod frame;
mod header;
mod inter_search;
mod intra_search;
mod macroblock;
mod metrics;
mod motion_search;
mod quantize;
mod quick_search;
mod rate;
mod rows;
mod syntax;
mod transform;

use codex_common::{Chroma, Encoder, Error, Frame, Packet, Result};

use frame::{Kind, Stream};
use rate::RateControl;

/// Frames between two golden frames
const GOLDEN_INTERVAL: u32 = 12;

/// How large the encoded video becomes.
#[derive(Clone, Copy, Debug, PartialEq)]
pub enum Rate {
    /// The same quality everywhere, from 0 (best) to 127. The number is the index of the quantizer.
    Quality(u8),
    /// Bits per second on average. Difficult parts get more than others.
    Average(u32),
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Settings {
    pub rate: Rate,
    /// Frames per second, only used for `Rate::Average`
    pub frame_rate: f64,
    /// Largest distance between keyframes, there are more of them when the scene changes.
    pub keyframe_interval: u32,
    pub speed: Speed,
    /// 0 for as many as the computer has. The result is always the same.
    pub threads: usize,
}

impl Default for Settings {
    fn default() -> Self {
        Settings { rate: Rate::Quality(40), frame_rate: 30.0, keyframe_interval: 250, speed: Speed::Good, threads: 0 }
    }
}

/// How much time is spent for making the video smaller.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Speed {
    Best,
    Good,
    Fast,
    /// For recording and encoding at the same time
    Realtime,
}

/// How many modes are really tried after a rough estimate.
#[derive(Clone, Copy)]
pub(crate) struct Effort {
    /// How often a keyframe is coded, with better estimates of the size every time
    key_passes: usize,
    chroma_modes: usize,
    luma_modes: usize,
    /// For blocks of 4x4
    block_modes: usize,
    /// Whether parts of a macroblock can have their own modes or vectors
    has_parts: bool,
    /// How many of last, golden and altref are used
    references: usize,
    inter_modes: usize,
    /// Up to which squared error of a pixel, in squared steps of the quantizer, the first try without coefficients is taken
    accepted_error: f64,
    /// In frames that are predicted from others, intra modes are only tried if their rough cost is less than this many times the other one
    intra_limit: f64,
    /// Whether there is only a short search for motion
    is_quick: bool,
    /// Distance in pixels with which the search for motion starts
    search_step: i32,
    /// The same for golden and altref, which start with the result for the last frame
    other_search_step: i32,
}

impl Speed {
    fn effort(self) -> Effort {
        match self {
            Speed::Best => Effort {
                key_passes: 2,
                chroma_modes: 4,
                luma_modes: 4,
                block_modes: 10,
                has_parts: true,
                references: 3,
                inter_modes: 6,
                accepted_error: 0.0,
                intra_limit: 4.0,
                is_quick: false,
                search_step: 32,
                other_search_step: 32,
            },
            Speed::Good => Effort {
                key_passes: 1,
                chroma_modes: 2,
                luma_modes: 2,
                block_modes: 3,
                has_parts: true,
                references: 3,
                inter_modes: 3,
                accepted_error: 0.007,
                intra_limit: 2.0,
                is_quick: false,
                search_step: 16,
                other_search_step: 2,
            },
            Speed::Fast => Effort {
                key_passes: 1,
                chroma_modes: 1,
                luma_modes: 1,
                block_modes: 2,
                has_parts: true,
                references: 1,
                inter_modes: 1,
                accepted_error: 0.012,
                intra_limit: 1.2,
                is_quick: false,
                search_step: 8,
                other_search_step: 1,
            },
            Speed::Realtime => Effort {
                key_passes: 1,
                chroma_modes: 1,
                luma_modes: 1,
                block_modes: 1,
                has_parts: true,
                references: 1,
                inter_modes: 1,
                accepted_error: 0.0,
                intra_limit: 1.0,
                is_quick: true,
                search_step: 0,
                other_search_step: 0,
            },
        }
    }
}

/// Encodes pictures with 8 bits and 4:2:0. Every one of them becomes one packet immediately.
pub struct Vp8Encoder {
    settings: Settings,
    stream: Option<Stream>,
    rate: RateControl,
    /// Frames since the last keyframe and since the last golden frame
    since_key: u32,
    since_golden: u32,
}

impl Vp8Encoder {
    pub fn new(settings: Settings) -> Self {
        Vp8Encoder { settings, stream: None, rate: RateControl::new(&settings), since_key: 0, since_golden: 0 }
    }

    fn encode_checked(&mut self, frame: &Frame) -> Result<Packet> {
        let size = (frame.width, frame.height);
        let is_new = !self.stream.as_ref().is_some_and(|stream| (stream.width, stream.height) == size);
        if is_new {
            self.rate.set_size(size.0 * size.1);
        }
        let stream = if is_new { self.stream.insert(Stream::new(size.0, size.1)) } else { self.stream.as_mut().expect("checked above") };
        stream.set_source(frame);

        let effort = self.settings.speed.effort();
        let mut kind = match () {
            _ if is_new || self.since_key >= self.settings.keyframe_interval => Kind::Key,
            // Better golden frames would take longer than others
            _ if self.since_golden >= GOLDEN_INTERVAL && !effort.is_quick => Kind::Golden,
            _ => Kind::Normal,
        };
        let threads = match self.settings.threads {
            0 => std::thread::available_parallelism().map_or(1, |count| count.get()),
            threads => threads,
        };
        let mut quantizer = self.rate.quantizer(kind);
        let mut data = None;
        if kind != Kind::Key {
            data = stream.encode(kind, quantizer, effort, threads)?;
        }
        let data = match data {
            Some(data) => {
                self.rate.add(kind, quantizer, data.len());
                data
            }
            None => {
                kind = Kind::Key;
                quantizer = self.rate.quantizer(kind);
                let mut data = stream.encode(kind, quantizer, effort, threads)?;
                if self.rate.add(kind, quantizer, data.as_ref().map_or(0, Vec::len)) {
                    quantizer = self.rate.quantizer(kind);
                    data = stream.encode(kind, quantizer, effort, threads)?;
                    self.rate.add(kind, quantizer, data.as_ref().map_or(0, Vec::len));
                }
                data.expect("keyframes are always possible")
            }
        };
        self.since_key = if kind == Kind::Key { 1 } else { self.since_key + 1 };
        self.since_golden = if kind == Kind::Normal { self.since_golden + 1 } else { 1 };
        Ok(Packet { data, timestamp: frame.timestamp, is_keyframe: kind == Kind::Key })
    }
}

fn check(frame: &Frame) -> Result<()> {
    if frame.bit_depth != 8 || frame.chroma != Chroma::Yuv420 {
        return Err(Error::Unsupported("VP8 has only 8 bits and 4:2:0"));
    }
    let (width, height) = (frame.width, frame.height);
    if !(1..1 << 14).contains(&width) || !(1..1 << 14).contains(&height) {
        return Err(Error::Unsupported("size of the picture"));
    }
    let half = (width.div_ceil(2), height.div_ceil(2));
    let sizes = [(width, height), half, half];
    let is_correct = frame.planes.len() == 3
        && frame.planes.iter().zip(sizes).all(|(plane, (width, height))| {
            (plane.width, plane.height) == (width, height) && plane.data.len() == width * height
        });
    if is_correct { Ok(()) } else { Err(Error::Invalid("planes do not have the size of the picture")) }
}

impl Encoder for Vp8Encoder {
    fn encode(&mut self, frame: &Frame) -> Result<Vec<Packet>> {
        check(frame)?;
        let packet = self.encode_checked(frame);
        if packet.is_err() {
            // The decoder does not get this frame, so that the next one has to be a keyframe
            self.stream = None;
        }
        Ok(vec![packet?])
    }

    fn flush(&mut self) -> Result<Vec<Packet>> {
        Ok(Vec::new())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::Vp8Decoder;
    use codex_common::{Color, Decoder, Plane};

    /// Waves which move with parts of pixels, a square that moves in another direction, and noise
    pub fn frame(width: usize, height: usize, time: usize, noise: u32) -> Frame {
        let mut random = time as u32 + 1;
        let mut plane = |width: usize, height: usize, scale: f64| {
            let mut data = Vec::with_capacity(width * height);
            for y in 0..height {
                for x in 0..width {
                    let (fx, fy, t) = (x as f64 * scale, y as f64 * scale, time as f64);
                    let mut value = 120.0 + 50.0 * ((fx + t * 1.3) / 9.0).sin() + 40.0 * ((fy * 1.7 + fx * 0.5 - t * 0.6) / 7.0).cos();
                    let (sx, sy) = (fx - 80.0 + t * 3.0, fy - 10.0 - t * 2.0);
                    if (0.0..24.0).contains(&sx) && (0.0..24.0).contains(&sy) {
                        value = if (sx as i32 / 4 + sy as i32 / 4) % 2 == 0 { 250.0 } else { 5.0 };
                    }
                    random = random.wrapping_mul(1664525).wrapping_add(1013904223);
                    data.push((value + ((random >> 16) % (noise + 1)) as f64).clamp(0.0, 255.0) as u16);
                }
            }
            Plane { width, height, data }
        };
        let (half_width, half_height) = (width.div_ceil(2), height.div_ceil(2));
        let planes = vec![plane(width, height, 1.0), plane(half_width, half_height, 2.0), plane(half_width, half_height, 1.0)];
        Frame { width, height, bit_depth: 8, chroma: Chroma::Yuv420, color: Color::default(), planes, timestamp: time as i64 }
    }

    /// The decoder must get exactly the pictures from which the encoder predicts the next ones.
    fn check(settings: Settings, width: usize, height: usize, noise: u32) {
        let mut encoder = Vp8Encoder::new(settings);
        let mut decoder = Vp8Decoder::new();
        for time in 0..16 {
            // Another scene in the middle
            let source = frame(width, height, if time < 9 { time } else { time * 50 }, noise);
            let packets = encoder.encode(&source).unwrap();
            let decoded = decoder.decode(&packets[0].data, source.timestamp).unwrap();
            let expected = encoder.stream.as_ref().unwrap().last_picture().to_frame(width, height, source.timestamp);
            assert!(*decoded[0] == expected, "frame {time} of {width}x{height} with {settings:?}");
        }
    }

    #[test]
    fn decoder_gets_the_same_pictures() {
        for speed in [Speed::Best, Speed::Good, Speed::Fast, Speed::Realtime] {
            for quality in [0, 20, 60, 127] {
                check(Settings { rate: Rate::Quality(quality), speed, ..Settings::default() }, 97, 66, 6);
            }
        }
        for (width, height) in [(1, 1), (16, 16), (3, 70), (130, 17)] {
            check(Settings { keyframe_interval: 5, ..Settings::default() }, width, height, 0);
        }
        check(Settings { rate: Rate::Average(100_000), ..Settings::default() }, 97, 66, 3);
        // High enough for several partitions
        let recording = Settings { rate: Rate::Average(500_000), speed: Speed::Realtime, ..Settings::default() };
        for (width, height, noise) in [(1, 1, 0), (3, 70, 9), (70, 290, 9), (40, 260, 255)] {
            check(recording, width, height, noise);
        }
    }

    #[test]
    fn partitions_do_not_depend_on_threads() {
        let [one, two, many] = [1, 2, 9].map(|threads| {
            let mut encoder = Vp8Encoder::new(Settings { speed: Speed::Realtime, threads, ..Settings::default() });
            (0..4).map(|time| encoder.encode(&frame(120, 300, time, 9)).unwrap()).collect::<Vec<_>>()
        });
        assert!(one == two && one == many);
    }

    /// Many modes can need more bytes than a frame has space for, but only in pictures that are too large for a test.
    #[test]
    fn modes_which_are_too_large() {
        let mut encoder = Vp8Encoder::new(Settings { rate: Rate::Quality(10), threads: 2, ..Settings::default() });
        let mut decoder = Vp8Decoder::new();
        let modes_size = |data: &[u8]| (data[0] as usize | (data[1] as usize) << 8 | (data[2] as usize) << 16) >> 5;
        let free = encoder.encode(&frame(160, 128, 0, 30)).unwrap();
        let limit = modes_size(&free[0].data) * 3 / 4;
        decoder.decode(&free[0].data, 0).unwrap();
        for time in 1..12 {
            if let Some(stream) = &mut encoder.stream {
                // For one frame nothing is enough
                stream.modes_limit = if time == 5 { 10 } else { limit };
            }
            let source = frame(160, 128, if time < 3 { time } else { time * 50 }, 30);
            let packets = encoder.encode(&source);
            if time == 5 {
                assert!(packets.is_err());
                continue;
            }
            let packet = &packets.unwrap()[0];
            // After an error a new stream starts, which has the usual limit
            assert!(packet.is_keyframe || time != 6);
            assert!(time == 6 || modes_size(&packet.data) < limit);
            let decoded = decoder.decode(&packet.data, 0).unwrap();
            assert!(*decoded[0] == encoder.stream.as_ref().unwrap().last_picture().to_frame(160, 128, 0), "frame {time}");
        }
    }

    /// Extreme differences need the largest coefficients.
    #[test]
    fn noise_with_the_best_quality() {
        check(Settings { rate: Rate::Quality(0), ..Settings::default() }, 64, 48, 255);
    }
}
