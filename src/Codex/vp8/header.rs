//! The header of a frame, and what it changes for the following frames.

use crate::bits::BoolReader;
use crate::coeff_tables::{CoeffProbs, COEFF_UPDATE_PROBS, DEFAULT_COEFF_PROBS};
use crate::tables::*;
use codex_common::{Error, Result};

/// The part of the header before the arithmetic coding
pub struct Tag {
    pub is_keyframe: bool,
    pub version: u8,
    pub is_shown: bool,
    /// Only in keyframes
    pub size: Option<(usize, usize)>,
}

impl Tag {
    /// Returns also the first partition and everything after it.
    pub fn read(data: &[u8]) -> Result<(Tag, &[u8], &[u8])> {
        let (&[a, b, c], mut rest) = data.split_first_chunk::<3>().ok_or(Error::Invalid("frame is too short"))?;
        let bits = a as usize | (b as usize) << 8 | (c as usize) << 16;
        let is_keyframe = bits & 1 == 0;
        let version = (bits >> 1 & 7) as u8;
        if version > 3 {
            return Err(Error::Unsupported("unknown version of VP8"));
        }
        let mut size = None;
        if is_keyframe {
            let (&[s0, s1, s2, w0, w1, h0, h1], after) =
                rest.split_first_chunk::<7>().ok_or(Error::Invalid("keyframe is too short"))?;
            if [s0, s1, s2] != [0x9d, 0x01, 0x2a] {
                return Err(Error::Invalid("no start code in keyframe"));
            }
            // The upper two bits are a wish for scaling during playback, which does not belong to decoding
            let width = u16::from_le_bytes([w0, w1]) & 0x3fff;
            let height = u16::from_le_bytes([h0, h1]) & 0x3fff;
            if width == 0 || height == 0 {
                return Err(Error::Invalid("picture without a size"));
            }
            size = Some((width as usize, height as usize));
            rest = after;
        }
        let (first, others) = rest.split_at_checked(bits >> 5).ok_or(Error::Invalid("first partition is incomplete"))?;
        Ok((Tag { is_keyframe, version, is_shown: bits >> 4 & 1 == 1, size }, first, others))
    }
}

#[derive(Clone)]
pub struct Probs {
    pub coeffs: CoeffProbs,
    pub mv: MvProbs,
    pub y_mode: [u8; 4],
    pub uv_mode: [u8; 3],
}

impl Default for Probs {
    fn default() -> Self {
        Probs {
            coeffs: DEFAULT_COEFF_PROBS,
            mv: DEFAULT_MV_PROBS,
            y_mode: DEFAULT_Y_MODE_PROBS,
            uv_mode: DEFAULT_UV_MODE_PROBS,
        }
    }
}

#[derive(Clone, Default)]
pub struct Segmentation {
    pub is_enabled: bool,
    /// The values replace the ones of the frame instead of being added to them.
    pub is_absolute: bool,
    pub quantizer: [i32; 4],
    pub filter_level: [i32; 4],
}

#[derive(Clone, Default)]
pub struct FilterDeltas {
    pub is_enabled: bool,
    pub by_reference: [i32; 4],
    pub by_mode: [i32; 4],
}

/// What stays valid until a later frame changes it.
#[derive(Clone, Default)]
pub struct Persistent {
    pub probs: Probs,
    pub segmentation: Segmentation,
    pub filter_deltas: FilterDeltas,
    /// For intra, last, golden and altref: whether their vectors point to the other direction
    pub sign_bias: [bool; 4],
}

/// From where golden or altref are replaced after a frame
#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum Update {
    Keep,
    Current,
    Last,
    /// Golden from altref or altref from golden
    Other,
}

impl Update {
    fn read(is_current: bool, reader: &mut BoolReader) -> Update {
        if is_current {
            return Update::Current;
        }
        match reader.literal(2) {
            1 => Update::Last,
            2 => Update::Other,
            _ => Update::Keep,
        }
    }
}

pub struct FilterHeader {
    pub is_simple: bool,
    pub level: i32,
    pub sharpness: i32,
}

/// Index of the quantizer, and what is added to it for the other kinds of coefficients
pub struct Quantizers {
    pub y_ac: i32,
    pub y_dc: i32,
    pub y2_dc: i32,
    pub y2_ac: i32,
    pub uv_dc: i32,
    pub uv_ac: i32,
}

pub struct FrameHeader {
    /// If the frame contains the segment of every macroblock
    pub segment_probs: Option<[u8; 3]>,
    pub filter: FilterHeader,
    pub partitions: usize,
    pub quantizers: Quantizers,
    pub golden: Update,
    pub altref: Update,
    pub updates_last: bool,
    /// Probabilities for the following frames, if they are not the ones of this frame
    pub saved_probs: Option<Probs>,
    pub skip_prob: Option<u8>,
    pub inter_prob: u8,
    pub last_prob: u8,
    pub golden_prob: u8,
}

impl FrameHeader {
    pub fn read(reader: &mut BoolReader, is_keyframe: bool, state: &mut Persistent) -> FrameHeader {
        if is_keyframe {
            *state = Persistent::default();
            // Color space, which has only one defined value, and whether clamping is necessary.
            // Clamping never changes a picture that does not need it, so that it can always be done.
            reader.literal(2);
        }
        let segment_probs = read_segmentation(reader, &mut state.segmentation);
        let filter = FilterHeader {
            is_simple: reader.flag(),
            level: reader.literal(6) as i32,
            sharpness: reader.literal(3) as i32,
        };
        read_filter_deltas(reader, &mut state.filter_deltas);
        let partitions = 1 << reader.literal(2);
        let quantizers = Quantizers {
            y_ac: reader.literal(7) as i32,
            y_dc: reader.optional_signed(4).unwrap_or(0),
            y2_dc: reader.optional_signed(4).unwrap_or(0),
            y2_ac: reader.optional_signed(4).unwrap_or(0),
            uv_dc: reader.optional_signed(4).unwrap_or(0),
            uv_ac: reader.optional_signed(4).unwrap_or(0),
        };

        let (mut golden, mut altref) = (Update::Current, Update::Current);
        if !is_keyframe {
            let is_golden = reader.flag();
            let is_altref = reader.flag();
            golden = Update::read(is_golden, reader);
            altref = Update::read(is_altref, reader);
            state.sign_bias[2] = reader.flag();
            state.sign_bias[3] = reader.flag();
        }
        let saved_probs = if reader.flag() { None } else { Some(state.probs.clone()) };
        let updates_last = is_keyframe || reader.flag();

        let probs = &mut state.probs;
        for (kind, updates) in probs.coeffs.iter_mut().zip(&COEFF_UPDATE_PROBS) {
            for (prob, &update) in kind.as_flattened_mut().as_flattened_mut().iter_mut().zip(updates.as_flattened().as_flattened()) {
                if reader.read(update) {
                    *prob = reader.literal(8) as u8;
                }
            }
        }
        let skip_prob = if reader.flag() { Some(reader.literal(8) as u8) } else { None };
        let (mut inter_prob, mut last_prob, mut golden_prob) = (0, 0, 0);
        if !is_keyframe {
            inter_prob = reader.literal(8) as u8;
            last_prob = reader.literal(8) as u8;
            golden_prob = reader.literal(8) as u8;
            if reader.flag() {
                probs.y_mode = std::array::from_fn(|_| reader.literal(8) as u8);
            }
            if reader.flag() {
                probs.uv_mode = std::array::from_fn(|_| reader.literal(8) as u8);
            }
            for (prob, &update) in probs.mv.as_flattened_mut().iter_mut().zip(MV_UPDATE_PROBS.as_flattened()) {
                if reader.read(update) {
                    *prob = (reader.literal(7) as u8 * 2).max(1);
                }
            }
        }
        FrameHeader {
            segment_probs,
            filter,
            partitions,
            quantizers,
            golden,
            altref,
            updates_last,
            saved_probs,
            skip_prob,
            inter_prob,
            last_prob,
            golden_prob,
        }
    }
}

fn read_segmentation(reader: &mut BoolReader, segmentation: &mut Segmentation) -> Option<[u8; 3]> {
    segmentation.is_enabled = reader.flag();
    if !segmentation.is_enabled {
        return None;
    }
    let updates_map = reader.flag();
    let updates_values = reader.flag();
    if updates_values {
        segmentation.is_absolute = reader.flag();
        segmentation.quantizer = std::array::from_fn(|_| reader.optional_signed(7).unwrap_or(0));
        segmentation.filter_level = std::array::from_fn(|_| reader.optional_signed(6).unwrap_or(0));
    }
    updates_map.then(|| std::array::from_fn(|_| if reader.flag() { reader.literal(8) as u8 } else { 255 }))
}

fn read_filter_deltas(reader: &mut BoolReader, deltas: &mut FilterDeltas) {
    deltas.is_enabled = reader.flag();
    if deltas.is_enabled && reader.flag() {
        for delta in deltas.by_reference.iter_mut().chain(&mut deltas.by_mode) {
            if let Some(value) = reader.optional_signed(6) {
                *delta = value;
            }
        }
    }
}

/// Splits the data after the first partition into the ones with the coefficients.
pub fn split_partitions(data: &[u8], count: usize) -> Result<Vec<BoolReader<'_>>> {
    let incomplete = Error::Invalid("partition with coefficients is incomplete");
    let (sizes, mut rest) = data.split_at_checked((count - 1) * 3).ok_or(incomplete.clone())?;
    let mut partitions = Vec::with_capacity(count);
    for size in sizes.chunks_exact(3) {
        let size = size[0] as usize | (size[1] as usize) << 8 | (size[2] as usize) << 16;
        let (partition, after) = rest.split_at_checked(size).ok_or(incomplete.clone())?;
        partitions.push(BoolReader::new(partition));
        rest = after;
    }
    partitions.push(BoolReader::new(rest));
    Ok(partitions)
}
