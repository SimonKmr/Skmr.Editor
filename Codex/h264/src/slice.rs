//! Slice header.

use crate::bits::Bits;
use crate::pps::Params;
use crate::sps::PocType;
use codex_common::{Chroma, Error, Result};

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum SliceType {
    P,
    B,
    I,
}

/// What a picture consists of
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Structure {
    Frame,
    Top,
    Bottom,
}

impl Structure {
    pub fn is_field(self) -> bool {
        self != Structure::Frame
    }

    /// 0 for the top field, 1 for the bottom one
    pub fn parity(self) -> usize {
        (self == Structure::Bottom) as usize
    }

    pub fn field(parity: usize) -> Structure {
        if parity == 0 { Structure::Top } else { Structure::Bottom }
    }
}

/// How the pictures of a list are put into a different order
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Modification {
    /// Difference to the number of the picture before
    ShortTerm(i64),
    LongTerm(u32),
}

/// Commands for the pictures that are kept as reference
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Marking {
    /// Difference to the number of the current picture
    ForgetShort(i64),
    ForgetLong(u32),
    ShortToLong(i64, u32),
    /// Number of long-term frames that are possible from now on
    LimitLong(u32),
    ForgetAll,
    CurrentToLong(u32),
}

/// Factor and offset for the prediction from a reference picture
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Weight {
    pub factor: i32,
    pub offset: i32,
}

pub struct Weights {
    /// The factors are multiplied by a power of 2, for luma and chroma
    pub log2_denom: [u32; 2],
    /// By list, picture and component
    pub entries: [Vec<[Weight; 3]>; 2],
}

pub struct Header {
    pub first_mb: usize,
    pub kind: SliceType,
    pub is_idr: bool,
    pub is_reference: bool,
    pub frame_num: u32,
    pub structure: Structure,
    pub idr_id: u32,
    pub poc_lsb: u32,
    /// For the bottom field, or for both types of numbers that need two of them
    pub poc_delta: [i32; 2],
    pub is_redundant: bool,
    pub is_spatial_direct: bool,
    pub ref_count: [usize; 2],
    pub modifications: [Vec<Modification>; 2],
    pub weights: Option<Weights>,
    pub is_long_term_idr: bool,
    /// None if the oldest picture is forgotten automatically
    pub marking: Option<Vec<Marking>>,
    pub cabac_table: usize,
    pub qp: i32,
    /// 0 for all edges, 1 for none, 2 for those inside of the slice
    pub deblocking: u32,
    pub alpha_offset: i32,
    pub beta_offset: i32,
}

/// Reads the number of the picture parameter set, everything after it depends on that.
pub fn read_pps_id(data: &[u8]) -> Result<u32> {
    let mut bits = Bits::new(data);
    bits.ue();
    bits.ue();
    bits.ue_max(255)
}

pub fn parse(bits: &mut Bits, is_idr: bool, is_reference: bool, params: &Params) -> Result<Header> {
    let Params { sps, pps, .. } = params;
    let first_mb = bits.ue() as usize;
    let kind = match bits.ue_max(9)? % 5 {
        0 => SliceType::P,
        1 => SliceType::B,
        2 => SliceType::I,
        _ => return Err(Error::Unsupported("switching slices")),
    };
    // Already read by `read_pps_id`
    bits.ue();
    let frame_num = bits.bits(sps.log2_max_frame_num);
    let structure = if sps.is_frame_only || !bits.flag() { Structure::Frame } else { Structure::field(bits.bits(1) as usize) };
    let is_mbaff = sps.has_mbaff && structure == Structure::Frame;
    let mbs = (sps.width_mbs * sps.height_mbs) >> structure.is_field() as usize;
    let first_mb = first_mb.checked_mul(1 + is_mbaff as usize).filter(|&first| first < mbs).ok_or(Error::Invalid("a slice begins outside of the picture"))?;
    let idr_id = if is_idr { bits.ue_max(65535)? } else { 0 };
    let mut poc_lsb = 0;
    let mut poc_delta = [0; 2];
    let has_second = pps.has_poc_delta && !structure.is_field();
    match &sps.poc {
        PocType::Lsb { log2_max } => {
            poc_lsb = bits.bits(*log2_max);
            if has_second {
                poc_delta[1] = bits.se();
            }
        }
        PocType::Cycle { has_no_delta: false, .. } => {
            poc_delta[0] = bits.se();
            if has_second {
                poc_delta[1] = bits.se();
            }
        }
        _ => {}
    }
    let is_redundant = pps.has_redundant_pictures && bits.ue_max(127)? > 0;
    let is_spatial_direct = kind == SliceType::B && bits.flag();
    let mut ref_count = pps.ref_count;
    let lists = match kind {
        SliceType::I => 0,
        SliceType::P => 1,
        SliceType::B => 2,
    };
    if lists > 0 && bits.flag() {
        for count in &mut ref_count[..lists] {
            *count = bits.ue_max(31)? as usize + 1;
        }
    }
    ref_count[lists..].fill(0);
    if ref_count.iter().any(|&count| count > if structure.is_field() { 32 } else { 16 }) {
        return Err(Error::Invalid("too many reference pictures"));
    }
    let mut modifications = [Vec::new(), Vec::new()];
    for modifications in &mut modifications[..lists] {
        if bits.flag() {
            read_modifications(bits, modifications)?;
        }
    }
    let is_weighted = match kind {
        SliceType::I => false,
        SliceType::P => pps.is_weighted,
        SliceType::B => pps.weighted_b == 1,
    };
    let weights = if is_weighted { Some(read_weights(bits, ref_count, sps.chroma != Chroma::Monochrome, sps.bit_depth)?) } else { None };
    let mut is_long_term_idr = false;
    let mut marking = None;
    if is_reference {
        if is_idr {
            // Pictures before are always shown, although a strict decoder could drop them.
            bits.flag();
            is_long_term_idr = bits.flag();
        } else if bits.flag() {
            marking = Some(read_marking(bits)?);
        }
    }
    let cabac_table = if pps.is_cabac && lists > 0 { bits.ue_max(2)? as usize + 1 } else { 0 };
    let qp = pps.qp + bits.se_range(-200, 200)?;
    if qp < -6 * (sps.bit_depth as i32 - 8) || qp > 51 {
        return Err(Error::Invalid("the quantizer is out of range"));
    }
    let (mut deblocking, mut alpha_offset, mut beta_offset) = (0, 0, 0);
    if pps.has_deblocking_control {
        deblocking = bits.ue_max(2)?;
        if deblocking != 1 {
            alpha_offset = bits.se_range(-6, 6)? * 2;
            beta_offset = bits.se_range(-6, 6)? * 2;
        }
    }
    bits.check()?;
    Ok(Header {
        first_mb,
        kind,
        is_idr,
        is_reference,
        frame_num,
        structure,
        idr_id,
        poc_lsb,
        poc_delta,
        is_redundant,
        is_spatial_direct,
        ref_count,
        modifications,
        weights,
        is_long_term_idr,
        marking,
        cabac_table,
        qp,
        deblocking,
        alpha_offset,
        beta_offset,
    })
}

fn read_modifications(bits: &mut Bits, out: &mut Vec<Modification>) -> Result<()> {
    // One for every entry of the list, and the end
    for _ in 0..=33 {
        out.push(match bits.ue_max(3)? {
            0 => Modification::ShortTerm(-(bits.ue() as i64) - 1),
            1 => Modification::ShortTerm(bits.ue() as i64 + 1),
            2 => Modification::LongTerm(bits.ue()),
            _ => return Ok(()),
        });
    }
    Err(Error::Invalid("too many changes of a list"))
}

fn read_marking(bits: &mut Bits) -> Result<Vec<Marking>> {
    let mut out = Vec::new();
    for _ in 0..=66 {
        out.push(match bits.ue_max(6)? {
            0 => return Ok(out),
            1 => Marking::ForgetShort(bits.ue() as i64 + 1),
            2 => Marking::ForgetLong(bits.ue()),
            3 => Marking::ShortToLong(bits.ue() as i64 + 1, bits.ue()),
            4 => Marking::LimitLong(bits.ue()),
            5 => Marking::ForgetAll,
            _ => Marking::CurrentToLong(bits.ue()),
        });
    }
    Err(Error::Invalid("too many commands for reference pictures"))
}

fn read_weights(bits: &mut Bits, ref_count: [usize; 2], has_chroma: bool, bit_depth: u32) -> Result<Weights> {
    let mut log2_denom = [bits.ue_max(7)?, 0];
    if has_chroma {
        log2_denom[1] = bits.ue_max(7)?;
    }
    let mut entries = [Vec::new(), Vec::new()];
    for (entries, count) in entries.iter_mut().zip(ref_count) {
        for _ in 0..count {
            let mut entry = [0, 1, 1].map(|kind| Weight { factor: 1 << log2_denom[kind], offset: 0 });
            for components in [0..1, 1..3] {
                if (components.start == 0 || has_chroma) && bits.flag() {
                    for weight in &mut entry[components] {
                        weight.factor = bits.se_range(-128, 127)?;
                        weight.offset = bits.se_range(-128, 127)? << (bit_depth - 8);
                    }
                }
            }
            entries.push(entry);
        }
    }
    Ok(Weights { log2_denom, entries })
}
