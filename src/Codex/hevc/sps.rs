//! Sequence parameter set: size, format and tools of the video.

use crate::bits::Bits;
use crate::scaling::Scaling;
use codex_common::{Chroma, Color, Error, Result};

/// A picture with more samples than level 6.2 allows is an error, so that damaged data does not need gigabytes.
const MAX_SAMPLES: u32 = 8192 * 4352;
const MAX_SIDE: u32 = 16384;

/// Pictures before and after the current one that can be used as reference
#[derive(Clone, Debug, Default, PartialEq)]
pub struct ShortTerm {
    /// Difference of the picture number, and whether the current picture itself uses it. The nearest one is the first.
    pub before: Vec<(i32, bool)>,
    pub after: Vec<(i32, bool)>,
}

pub struct Pcm {
    pub bit_depth: [u32; 2],
    pub log2_min: u32,
    pub log2_max: u32,
    pub is_filter_off: bool,
}

pub struct Sps {
    pub id: u32,
    pub chroma: Chroma,
    /// Shift of width and height for every component
    pub shift: [(u32, u32); 3],
    pub width: usize,
    pub height: usize,
    /// Luma samples that are cut off: left, right, top, bottom
    pub crop: [usize; 4],
    pub bit_depth: u32,
    pub log2_max_poc: u32,
    pub max_buffering: usize,
    pub max_reorder: usize,
    /// 0 is without limit
    pub max_latency: usize,
    pub log2_min_cb: u32,
    pub log2_ctb: u32,
    pub log2_min_tb: u32,
    pub log2_max_tb: u32,
    pub max_depth_inter: u32,
    pub max_depth_intra: u32,
    pub scaling: Option<Scaling>,
    pub amp: bool,
    pub sao: bool,
    pub pcm: Option<Pcm>,
    pub short_term: Vec<ShortTerm>,
    pub is_long_term: bool,
    /// Lower bits of the picture number, and whether the current picture uses it
    pub long_term: Vec<(u32, bool)>,
    pub temporal_mvp: bool,
    pub strong_smoothing: bool,
    pub color: Color,
    pub width_ctb: usize,
    pub height_ctb: usize,
}

impl Sps {
    /// `data` starts after the header of the NAL unit.
    pub fn parse(data: &[u8]) -> Result<Sps> {
        let bits = &mut Bits::new(data);
        let (max_sub_layers, id) = parse_start(bits)?;
        let chroma = match bits.ue_max(3)? {
            0 => Chroma::Monochrome,
            1 => Chroma::Yuv420,
            2 => Chroma::Yuv422,
            _ => Chroma::Yuv444,
        };
        if chroma == Chroma::Yuv444 && bits.flag()? {
            return Err(Error::Unsupported("separate color planes"));
        }
        let width = bits.ue_max(MAX_SIDE)?;
        let height = bits.ue_max(MAX_SIDE)?;
        if width == 0 || height == 0 || width * height > MAX_SAMPLES {
            return Err(Error::Invalid("size of the picture"));
        }
        let shift = chroma.shift();
        let mut crop = [0; 4];
        if bits.flag()? {
            for (i, value) in crop.iter_mut().enumerate() {
                let unit = if chroma == Chroma::Monochrome { 0 } else if i < 2 { shift.0 } else { shift.1 };
                *value = (bits.ue_max(MAX_SIDE)? as usize) << unit;
            }
            if crop[0] + crop[1] >= width as usize || crop[2] + crop[3] >= height as usize {
                return Err(Error::Invalid("cropping of the picture"));
            }
        }
        let bit_depth = bits.ue_max(8)? + 8;
        let bit_depth_chroma = bits.ue_max(8)? + 8;
        if bit_depth > 12 || (bit_depth != bit_depth_chroma && chroma != Chroma::Monochrome) {
            return Err(Error::Unsupported("bit depth"));
        }
        let log2_max_poc = bits.ue_max(12)? + 4;
        let is_per_layer = bits.flag()?;
        let (mut max_buffering, mut max_reorder, mut max_latency) = (0, 0, 0);
        for _ in if is_per_layer { 0 } else { max_sub_layers - 1 }..max_sub_layers {
            max_buffering = bits.ue_max(15)? as usize + 1;
            max_reorder = bits.ue_max(15)? as usize;
            let latency = bits.ue()? as usize;
            max_latency = if latency == 0 { 0 } else { max_reorder + latency - 1 };
        }

        let log2_min_cb = bits.ue_max(3)? + 3;
        let log2_ctb = log2_min_cb + bits.ue_max(3)?;
        let log2_min_tb = bits.ue_max(3)? + 2;
        let log2_max_tb = log2_min_tb + bits.ue_max(3)?;
        if !(4..=6).contains(&log2_ctb) || log2_min_tb >= log2_min_cb || log2_max_tb > log2_ctb.min(5) {
            return Err(Error::Invalid("size of the blocks"));
        }
        if (width | height) & ((1 << log2_min_cb) - 1) != 0 {
            return Err(Error::Invalid("the picture is not a multiple of the blocks"));
        }
        let max_depth_inter = bits.ue_max(log2_ctb - log2_min_tb)?;
        let max_depth_intra = bits.ue_max(log2_ctb - log2_min_tb)?;
        let mut scaling = None;
        if bits.flag()? {
            scaling = Some(if bits.flag()? { Scaling::parse(bits, chroma == Chroma::Yuv444)? } else { Scaling::standard() });
        }
        let amp = bits.flag()?;
        let sao = bits.flag()?;
        let mut pcm = None;
        if bits.flag()? {
            let depths = [bits.bits(4)? + 1, bits.bits(4)? + 1];
            let log2_min = bits.ue_max(2)? + 3;
            let log2_max = log2_min + bits.ue_max(2)?;
            if depths[0] > bit_depth || depths[1] > bit_depth || log2_max > log2_ctb.min(5) {
                return Err(Error::Invalid("format of PCM"));
            }
            pcm = Some(Pcm { bit_depth: depths, log2_min, log2_max, is_filter_off: bits.flag()? });
        }
        let mut short_term = Vec::new();
        for _ in 0..bits.ue_max(64)? {
            let set = parse_short_term(bits, &short_term, false)?;
            short_term.push(set);
        }
        let is_long_term = bits.flag()?;
        let mut long_term = Vec::new();
        if is_long_term {
            for _ in 0..bits.ue_max(32)? {
                long_term.push((bits.bits(log2_max_poc)?, bits.flag()?));
            }
        }
        let temporal_mvp = bits.flag()?;
        let strong_smoothing = bits.flag()?;
        let mut color = Color::default();
        if bits.flag()? {
            parse_vui(bits, max_sub_layers, &mut color)?;
        }
        if bits.flag()? {
            let is_range = bits.flag()?;
            // Multiple layers and 3D do not change the first layer.
            bits.skip(2)?;
            let is_screen = bits.flag()?;
            bits.skip(4)?;
            if is_range && bits.bits(9)? != 0 {
                return Err(Error::Unsupported("tools of the range extensions"));
            }
            if is_screen {
                return Err(Error::Unsupported("tools for screen content"));
            }
        }

        let ctb = 1 << log2_ctb;
        Ok(Sps {
            id,
            chroma,
            shift: [(0, 0), shift, shift],
            width: width as usize,
            height: height as usize,
            crop,
            bit_depth,
            log2_max_poc,
            max_buffering,
            max_reorder,
            max_latency,
            log2_min_cb,
            log2_ctb,
            log2_min_tb,
            log2_max_tb,
            max_depth_inter,
            max_depth_intra,
            scaling,
            amp,
            sao,
            pcm,
            short_term,
            is_long_term,
            long_term,
            temporal_mvp,
            strong_smoothing,
            color,
            width_ctb: width.div_ceil(ctb) as usize,
            height_ctb: height.div_ceil(ctb) as usize,
        })
    }

    /// The number of a set, also if the rest of it can not be read.
    pub fn read_id(data: &[u8]) -> Option<u32> {
        parse_start(&mut Bits::new(data)).ok().map(|(_, id)| id)
    }

    /// Number of color components
    pub fn components(&self) -> usize {
        if self.chroma == Chroma::Monochrome { 1 } else { 3 }
    }

    /// Size of a plane in samples
    pub fn plane_size(&self, component: usize) -> (usize, usize) {
        let (x, y) = self.shift[component];
        (self.width >> x, self.height >> y)
    }

    /// Whether pictures of both can refer to each other.
    pub fn is_same_format(&self, other: &Sps) -> bool {
        (self.width, self.height, self.chroma, self.bit_depth, self.log2_ctb)
            == (other.width, other.height, other.chroma, other.bit_depth, other.log2_ctb)
    }
}

/// Number of temporal layers, and the number of the parameter set
fn parse_start(bits: &mut Bits) -> Result<(u32, u32)> {
    bits.skip(4)?;
    let max_sub_layers = bits.bits(3)? + 1;
    if max_sub_layers > 7 {
        return Err(Error::Invalid("number of temporal layers"));
    }
    bits.skip(1)?;
    profile_tier_level(bits, max_sub_layers)?;
    Ok((max_sub_layers, bits.ue_max(15)?))
}

fn profile_tier_level(bits: &mut Bits, max_sub_layers: u32) -> Result<()> {
    bits.skip(88 + 8)?;
    let mut present = [(false, false); 8];
    let count = max_sub_layers as usize - 1;
    for layer in &mut present[..count] {
        *layer = (bits.flag()?, bits.flag()?);
    }
    if count > 0 {
        bits.skip((8 - count) * 2)?;
    }
    for (has_profile, has_level) in present {
        bits.skip(if has_profile { 88 } else { 0 } + if has_level { 8 } else { 0 })?;
    }
    Ok(())
}

/// `known` are the sets that were read before.
pub fn parse_short_term(bits: &mut Bits, known: &[ShortTerm], is_in_slice: bool) -> Result<ShortTerm> {
    let index = known.len();
    let mut set = ShortTerm::default();
    if index != 0 && bits.flag()? {
        let distance = if is_in_slice { bits.ue_max(index as u32 - 1)? as usize + 1 } else { 1 };
        let base = &known[index - distance];
        let is_negative = bits.flag()?;
        let size = bits.ue_max(32767)? as i32 + 1;
        let delta = if is_negative { -size } else { size };
        // The entries of the other set in its own order, and at the end the picture itself
        let shifted = base.before.iter().chain(&base.after).map(|&(poc, _)| poc).chain([0]);
        for poc in shifted {
            let is_used = bits.flag()?;
            if is_used || bits.flag()? {
                let poc = poc + delta;
                match poc {
                    ..0 => set.before.push((poc, is_used)),
                    0 => {}
                    _ => set.after.push((poc, is_used)),
                }
            }
        }
        set.before.sort_by_key(|&(poc, _)| -poc);
        set.after.sort_by_key(|&(poc, _)| poc);
        if set.before.len() + set.after.len() > 16 {
            return Err(Error::Invalid("too many reference pictures"));
        }
        return Ok(set);
    }
    let before = bits.ue_max(16)?;
    let after = bits.ue_max(16 - before)?;
    for (count, sign, list) in [(before, -1, &mut set.before), (after, 1, &mut set.after)] {
        let mut poc = 0;
        for _ in 0..count {
            poc += sign * (bits.ue_max(32767)? as i32 + 1);
            list.push((poc, bits.flag()?));
        }
    }
    Ok(set)
}

fn parse_vui(bits: &mut Bits, max_sub_layers: u32, color: &mut Color) -> Result<()> {
    if bits.flag()? && bits.bits(8)? == 255 {
        bits.skip(32)?;
    }
    if bits.flag()? {
        bits.skip(1)?;
    }
    if bits.flag()? {
        bits.skip(3)?;
        color.is_full_range = bits.flag()?;
        if bits.flag()? {
            color.primaries = bits.bits(8)? as u8;
            color.transfer = bits.bits(8)? as u8;
            color.matrix = bits.bits(8)? as u8;
        }
    }
    if bits.flag()? {
        bits.ue()?;
        bits.ue()?;
    }
    bits.skip(3)?;
    if bits.flag()? {
        for _ in 0..4 {
            bits.ue()?;
        }
    }
    if bits.flag()? {
        bits.skip(64)?;
        if bits.flag()? {
            bits.ue()?;
        }
        if bits.flag()? {
            skip_hrd(bits, max_sub_layers)?;
        }
    }
    if bits.flag()? {
        bits.skip(3)?;
        for _ in 0..5 {
            bits.ue()?;
        }
    }
    Ok(())
}

/// Parameters for the buffers of a receiver, they are only read to find the end.
fn skip_hrd(bits: &mut Bits, max_sub_layers: u32) -> Result<()> {
    let has_nal = bits.flag()?;
    let has_vcl = bits.flag()?;
    let mut has_sub_pic = false;
    if has_nal || has_vcl {
        has_sub_pic = bits.flag()?;
        if has_sub_pic {
            bits.skip(8 + 5 + 1 + 5)?;
        }
        bits.skip(8)?;
        if has_sub_pic {
            bits.skip(4)?;
        }
        bits.skip(15)?;
    }
    for _ in 0..max_sub_layers {
        let is_fixed = bits.flag()?;
        let is_fixed_in_sequence = is_fixed || bits.flag()?;
        let mut is_low_delay = false;
        if is_fixed_in_sequence {
            bits.ue()?;
        } else {
            is_low_delay = bits.flag()?;
        }
        let count = if is_low_delay { 1 } else { bits.ue_max(31)? + 1 };
        for _ in 0..count * (has_nal as u32 + has_vcl as u32) {
            for _ in 0..if has_sub_pic { 4 } else { 2 } {
                bits.ue()?;
            }
            bits.skip(1)?;
        }
    }
    Ok(())
}
