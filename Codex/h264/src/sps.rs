//! Sequence parameter set: format of the video.

use crate::bits::Bits;
use crate::scaling::{self, Lists};
use codex_common::{Chroma, Color, Error, Result};

pub struct Sps {
    pub id: u32,
    pub chroma: Chroma,
    pub bit_depth: u32,
    /// With a quantizer of 0 the transform is skipped
    pub is_lossless_possible: bool,
    pub scaling: Option<Lists>,
    pub log2_max_frame_num: u32,
    pub poc: PocType,
    pub max_references: usize,
    pub are_gaps_allowed: bool,
    /// In macroblocks
    pub width_mbs: usize,
    pub height_mbs: usize,
    /// All pictures are progressive
    pub is_frame_only: bool,
    pub has_mbaff: bool,
    pub is_direct_8x8: bool,
    /// Left, right, top and bottom in luma samples
    pub crop: [usize; 4],
    pub color: Color,
    /// How many pictures can be decoded before one but are shown after it
    pub max_reorder: usize,
}

pub enum PocType {
    /// The lower bits are in the slice header
    Lsb { log2_max: u32 },
    /// The number follows from `frame_num` and a cycle of offsets
    Cycle { has_no_delta: bool, non_reference: i32, bottom: i32, offsets: Vec<i32> },
    /// Pictures are shown in the order in which they are decoded
    Order,
}

impl Sps {
    /// Number of the set, also if the rest can not be used
    pub fn read_id(data: &[u8]) -> Option<u32> {
        let mut bits = Bits::new(data.get(3..)?);
        bits.ue_max(31).ok()
    }

    /// `data` begins after the first byte of the NAL unit.
    pub fn parse(data: &[u8]) -> Result<Sps> {
        let mut bits = Bits::new(data);
        let profile = bits.bits(8);
        let constraints = bits.bits(8);
        let level = bits.bits(8);
        let id = bits.ue_max(31)?;
        let (mut chroma, mut bit_depth, mut is_lossless_possible, mut scaling) = (Chroma::Yuv420, 8, false, None);
        if matches!(profile, 100 | 110 | 122 | 244 | 44 | 83 | 86 | 118 | 128 | 138 | 139 | 134 | 135) {
            chroma = [Chroma::Monochrome, Chroma::Yuv420, Chroma::Yuv422, Chroma::Yuv444][bits.ue_max(3)? as usize];
            if chroma == Chroma::Yuv444 && bits.flag() {
                return Err(Error::Unsupported("separate color planes"));
            }
            bit_depth = bits.ue_max(6)? + 8;
            let chroma_depth = bits.ue_max(6)? + 8;
            if chroma != Chroma::Monochrome && chroma_depth != bit_depth {
                return Err(Error::Unsupported("different bit depths of brightness and color"));
            }
            if bit_depth > 10 {
                return Err(Error::Unsupported("more than 10 bits"));
            }
            is_lossless_possible = bits.flag();
            if bits.flag() {
                let count = if chroma == Chroma::Yuv444 { 12 } else { 8 };
                scaling = Some(scaling::parse(&mut bits, count, &scaling::DEFAULT));
            }
        }
        let log2_max_frame_num = bits.ue_max(12)? + 4;
        let poc = match bits.ue_max(2)? {
            0 => PocType::Lsb { log2_max: bits.ue_max(12)? + 4 },
            1 => PocType::Cycle {
                has_no_delta: bits.flag(),
                non_reference: bits.se(),
                bottom: bits.se(),
                offsets: (0..bits.ue_max(255)?).map(|_| bits.se()).collect(),
            },
            _ => PocType::Order,
        };
        let max_references = bits.ue_max(16)? as usize;
        let are_gaps_allowed = bits.flag();
        let width_mbs = bits.ue_max(1023)? as usize + 1;
        let units = bits.ue_max(1023)? as usize + 1;
        let is_frame_only = bits.flag();
        let height_mbs = units * if is_frame_only { 1 } else { 2 };
        let has_mbaff = !is_frame_only && bits.flag();
        let is_direct_8x8 = bits.flag();
        // The largest picture of level 6.2
        if width_mbs * height_mbs > 139264 {
            return Err(Error::Unsupported("the picture is too large"));
        }
        let mut crop = [0; 4];
        if bits.flag() {
            let (sx, sy) = if chroma == Chroma::Monochrome { (0, 0) } else { chroma.shift() };
            let unit_y = if is_frame_only { 1 } else { 2 };
            for (i, value) in crop.iter_mut().enumerate() {
                *value = bits.ue_max(16384)? as usize * if i < 2 { 1 << sx } else { unit_y << sy };
            }
            if crop[0] + crop[1] >= width_mbs * 16 || crop[2] + crop[3] >= height_mbs * 16 {
                return Err(Error::Invalid("nothing of the picture is visible"));
            }
        }

        let mbs_of_level = match level {
            // Level 1b
            11 if constraints & 16 != 0 && matches!(profile, 66 | 77 | 88) => 396,
            0..=10 => 396,
            11 => 900,
            12..=20 => 2376,
            21 => 4752,
            22..=30 => 8100,
            31 => 18000,
            32 => 20480,
            33..=41 => 32768,
            42 => 34816,
            43..=50 => 110400,
            51..=52 => 184320,
            _ => 696320,
        };
        // No level allows more, and without a limit small damaged data could need a lot of memory.
        let most = (696320 / (width_mbs * height_mbs)).clamp(1, 16);
        let max_references = max_references.min(most);
        let mut max_buffering = (mbs_of_level / (width_mbs * height_mbs)).clamp(1, 16);
        let is_intra_only = constraints & 16 != 0 && matches!(profile, 44 | 86 | 100 | 110 | 122 | 244);
        let mut max_reorder = if is_intra_only { Some(0) } else { None };
        let mut color = Color::default();
        // A damaged end does not matter, the pictures can still be decoded.
        if bits.check().is_ok() && bits.flag() {
            let restriction = vui(&mut bits, &mut color);
            if let (Some((reorder, buffering)), Ok(())) = (restriction, bits.check()) {
                max_buffering = buffering.clamp(1, 16);
                max_reorder = Some(reorder.min(16));
            }
        } else {
            bits.check()?;
        }
        if matches!(poc, PocType::Order) {
            max_reorder = Some(0);
        }
        Ok(Sps {
            id,
            chroma,
            bit_depth,
            is_lossless_possible,
            scaling,
            log2_max_frame_num,
            poc,
            max_references,
            are_gaps_allowed,
            width_mbs,
            height_mbs,
            is_frame_only,
            has_mbaff,
            is_direct_8x8,
            crop,
            color,
            max_reorder: max_reorder.unwrap_or(max_buffering.max(max_references)).min(most),
        })
    }

    pub fn components(&self) -> usize {
        if self.chroma == Chroma::Monochrome { 1 } else { 3 }
    }

    /// How much smaller a component is than luma, as shifts of width and height
    pub fn shift(&self, component: usize) -> (u32, u32) {
        if component == 0 { (0, 0) } else { self.chroma.shift() }
    }

    /// Whether pictures of both sets can refer to each other
    pub fn is_same_format(&self, other: &Sps) -> bool {
        let format = |sps: &Sps| (sps.width_mbs, sps.height_mbs, sps.chroma, sps.bit_depth);
        format(self) == format(other)
    }
}

/// Reads the color, and how many pictures are reordered and kept.
fn vui(bits: &mut Bits, color: &mut Color) -> Option<(usize, usize)> {
    if bits.flag() && bits.bits(8) == 255 {
        bits.skip(32);
    }
    if bits.flag() {
        bits.skip(1);
    }
    if bits.flag() {
        bits.skip(3);
        color.is_full_range = bits.flag();
        if bits.flag() {
            color.primaries = bits.bits(8) as u8;
            color.transfer = bits.bits(8) as u8;
            color.matrix = bits.bits(8) as u8;
        }
    }
    if bits.flag() {
        bits.ue();
        bits.ue();
    }
    if bits.flag() {
        bits.skip(65);
    }
    let mut has_hrd = false;
    for _ in 0..2 {
        if bits.flag() {
            has_hrd = true;
            let count = bits.ue_max(31).ok()?;
            bits.skip(8);
            for _ in 0..=count {
                bits.ue();
                bits.ue();
                bits.skip(1);
            }
            bits.skip(20);
        }
    }
    if has_hrd {
        bits.skip(1);
    }
    bits.skip(1);
    if !bits.flag() {
        return None;
    }
    bits.skip(1);
    for _ in 0..4 {
        bits.ue();
    }
    let reorder = bits.ue();
    Some((reorder as usize, bits.ue() as usize))
}

#[cfg(test)]
mod tests {
    use super::*;

    /// 8192 x 4352 samples with 16 reference pictures would need several GB.
    #[test]
    fn limits_the_memory() {
        let sps = Sps::parse(&[0x42, 0, 0x3e, 0xe5, 8, 0x80, 0x10, 0, 4, 0x43, 0x20]).unwrap();
        assert_eq!((sps.width_mbs, sps.height_mbs), (512, 272));
        assert_eq!((sps.max_references, sps.max_reorder), (5, 5));
    }
}
