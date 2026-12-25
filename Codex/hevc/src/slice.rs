//! Header of a slice.

use crate::bits::Bits;
use crate::nal::Kind;
use crate::pps::Params;
use crate::sps::{parse_short_term, ShortTerm};
use codex_common::{Error, Result};

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum SliceType {
    B,
    P,
    I,
}

#[derive(Clone, Copy, Debug)]
pub struct LongTerm {
    pub poc: u32,
    /// Whether `poc` is the whole number, otherwise only its lower bits
    pub is_full: bool,
    pub is_used: bool,
}

/// Weights for one picture, of the 3 components
#[derive(Clone, Copy, Debug, Default)]
pub struct Weights {
    pub weight: [i32; 3],
    pub offset: [i32; 3],
}

#[derive(Clone, Debug)]
pub struct WeightTable {
    pub log2_denom: [u32; 3],
    pub entries: [Vec<Weights>; 2],
}

#[derive(Clone, Debug)]
pub struct Header {
    /// Where the slice starts, segments that depend on it have the same
    pub address: usize,
    pub kind: SliceType,
    pub is_output: bool,
    pub poc_lsb: u32,
    pub short_term: ShortTerm,
    pub long_term: Vec<LongTerm>,
    pub temporal_mvp: bool,
    pub sao: [bool; 3],
    /// Number of entries in both lists
    pub ref_count: [usize; 2],
    /// Changed order of the lists
    pub modifications: [Option<Vec<usize>>; 2],
    pub mvd_l1_zero: bool,
    pub cabac_init: bool,
    pub collocated_list: usize,
    pub collocated_index: usize,
    pub weights: Option<WeightTable>,
    pub max_merge: usize,
    pub qp: i32,
    pub chroma_qp: [i32; 2],
    pub deblocking_off: bool,
    pub beta_offset: i32,
    pub tc_offset: i32,
    pub filter_across: bool,
}

/// What comes before the header itself
pub struct Start {
    pub is_first: bool,
    pub no_output_of_prior: bool,
    pub pps_id: u32,
}

pub fn parse_start(bits: &mut Bits, nal: Kind) -> Result<Start> {
    let is_first = bits.flag()?;
    let no_output_of_prior = nal.is_irap() && bits.flag()?;
    Ok(Start { is_first, no_output_of_prior, pps_id: bits.ue_max(63)? })
}

/// Number of bits for values below `count`
fn bit_width(count: usize) -> u32 {
    count.next_power_of_two().trailing_zeros()
}

/// Reads the rest after `parse_start`. Returns the header, the address of the segment and whether it depends on the previous one.
pub fn parse(bits: &mut Bits, nal: Kind, is_first: bool, params: &Params, previous: Option<&Header>) -> Result<(Header, usize, bool)> {
    let pps = &*params.pps;
    let count_ctb = params.raster.len();
    let mut is_dependent = false;
    let mut address = 0;
    if !is_first {
        is_dependent = pps.dependent_slices && bits.flag()?;
        address = bits.bits(bit_width(count_ctb))? as usize;
        if address >= count_ctb || address == 0 {
            return Err(Error::Invalid("address of a slice"));
        }
    }
    let header = if is_dependent {
        previous.ok_or(Error::Invalid("the slice before is missing"))?.clone()
    } else {
        parse_independent(bits, nal, address, params)?
    };
    if pps.tiles.is_some() || pps.wavefront {
        // The parts follow each other without a gap, therefore their positions are not needed.
        let count = bits.ue_max(count_ctb as u32)?;
        if count > 0 {
            let length = bits.ue_max(31)? + 1;
            bits.skip(count as usize * length as usize)?;
        }
    }
    if pps.has_slice_extension {
        let length = bits.ue_max(256)?;
        bits.skip(length as usize * 8)?;
    }
    bits.skip(1)?;
    Ok((header, address, is_dependent))
}

fn parse_independent(bits: &mut Bits, nal: Kind, address: usize, params: &Params) -> Result<Header> {
    let (sps, pps) = (&*params.sps, &*params.pps);
    bits.skip(pps.extra_slice_bits as usize)?;
    let kind = match bits.ue_max(2)? {
        0 => SliceType::B,
        1 => SliceType::P,
        _ => SliceType::I,
    };
    let mut header = Header {
        address,
        kind,
        is_output: true,
        poc_lsb: 0,
        short_term: ShortTerm::default(),
        long_term: Vec::new(),
        temporal_mvp: false,
        sao: [false; 3],
        ref_count: [0; 2],
        modifications: [None, None],
        mvd_l1_zero: false,
        cabac_init: false,
        collocated_list: 0,
        collocated_index: 0,
        weights: None,
        max_merge: 5,
        qp: 0,
        chroma_qp: [0; 2],
        deblocking_off: pps.deblocking_off,
        beta_offset: pps.beta_offset,
        tc_offset: pps.tc_offset,
        filter_across: pps.filter_across_slices,
    };
    if pps.has_output_flag {
        header.is_output = bits.flag()?;
    }
    if !nal.is_idr() {
        header.poc_lsb = bits.bits(sps.log2_max_poc)?;
        header.short_term = if !bits.flag()? {
            parse_short_term(bits, &sps.short_term, true)?
        } else {
            let index = bits.bits(bit_width(sps.short_term.len()))? as usize;
            sps.short_term.get(index).ok_or(Error::Invalid("set of reference pictures"))?.clone()
        };
        if sps.is_long_term {
            parse_long_term(bits, params, &mut header)?;
        }
        header.temporal_mvp = sps.temporal_mvp && bits.flag()?;
    }
    let is_color = sps.components() > 1;
    if sps.sao {
        let luma = bits.flag()?;
        let chroma = is_color && bits.flag()?;
        header.sao = [luma, chroma, chroma];
    }
    if kind != SliceType::I {
        parse_inter(bits, params, &mut header, is_color)?;
    }
    header.qp = pps.qp + bits.se_range(-100, 100)?;
    if !(-6 * (sps.bit_depth as i32 - 8)..=51).contains(&header.qp) {
        return Err(Error::Invalid("QP is out of range"));
    }
    if pps.has_slice_chroma_qp {
        header.chroma_qp = [bits.se_range(-12, 12)?, bits.se_range(-12, 12)?];
    }
    if pps.can_override_deblocking && bits.flag()? {
        header.deblocking_off = bits.flag()?;
        if !header.deblocking_off {
            header.beta_offset = bits.se_range(-6, 6)? * 2;
            header.tc_offset = bits.se_range(-6, 6)? * 2;
        }
    }
    if pps.filter_across_slices && (header.sao[0] || header.sao[1] || !header.deblocking_off) {
        header.filter_across = bits.flag()?;
    }
    Ok(header)
}

fn parse_long_term(bits: &mut Bits, params: &Params, header: &mut Header) -> Result<()> {
    let sps = &params.sps;
    let known = sps.long_term.len();
    let from_sps = if known > 0 { bits.ue_max(16)? } else { 0 };
    let total = from_sps + bits.ue_max(16)?;
    let mut cycle = 0;
    for i in 0..total {
        let (lsb, is_used) = if i < from_sps {
            let index = if known > 1 { bits.bits(bit_width(known))? } else { 0 };
            *sps.long_term.get(index as usize).ok_or(Error::Invalid("index of a long term picture"))?
        } else {
            (bits.bits(sps.log2_max_poc)?, bits.flag()?)
        };
        let is_full = bits.flag()?;
        if i == 0 || i == from_sps {
            cycle = 0;
        }
        if is_full {
            cycle = bits.ue()?.wrapping_add(cycle);
        }
        // The difference is applied when the number of the picture is known.
        let poc = if is_full { lsb.wrapping_sub(header.poc_lsb).wrapping_sub(cycle << sps.log2_max_poc) } else { lsb };
        header.long_term.push(LongTerm { poc, is_full, is_used });
    }
    Ok(())
}

fn parse_inter(bits: &mut Bits, params: &Params, header: &mut Header, is_color: bool) -> Result<()> {
    let pps = &params.pps;
    let is_b = header.kind == SliceType::B;
    let lists = if is_b { 2 } else { 1 };
    let mut counts = pps.ref_count;
    if bits.flag()? {
        for count in &mut counts[..lists] {
            *count = bits.ue_max(14)? + 1;
        }
    }
    for (to, from) in header.ref_count[..lists].iter_mut().zip(counts) {
        *to = from as usize;
    }
    let short = header.short_term.before.iter().chain(&header.short_term.after).filter(|entry| entry.1).count();
    let total = short + header.long_term.iter().filter(|entry| entry.is_used).count();
    if total == 0 {
        return Err(Error::Invalid("a slice has no reference pictures"));
    }
    if pps.can_modify_lists && total > 1 {
        for list in 0..lists {
            if bits.flag()? {
                let mut entries = Vec::new();
                for _ in 0..header.ref_count[list] {
                    let index = bits.bits(bit_width(total))? as usize;
                    if index >= total {
                        return Err(Error::Invalid("list of reference pictures"));
                    }
                    entries.push(index);
                }
                header.modifications[list] = Some(entries);
            }
        }
    }
    header.mvd_l1_zero = is_b && bits.flag()?;
    header.cabac_init = pps.has_cabac_init && bits.flag()?;
    if header.temporal_mvp {
        if is_b && !bits.flag()? {
            header.collocated_list = 1;
        }
        let count = header.ref_count[header.collocated_list];
        if count > 1 {
            header.collocated_index = bits.ue_max(count as u32 - 1)? as usize;
        }
    }
    if if is_b { pps.weighted_bipred } else { pps.weighted_pred } {
        header.weights = Some(parse_weights(bits, &header.ref_count, is_color)?);
    }
    header.max_merge = 5 - bits.ue_max(4)? as usize;
    Ok(())
}

fn parse_weights(bits: &mut Bits, ref_count: &[usize; 2], is_color: bool) -> Result<WeightTable> {
    let luma = bits.ue_max(7)?;
    let chroma = if is_color { luma as i32 + bits.se_range(-7, 7)? } else { 0 };
    if !(0..=7).contains(&chroma) {
        return Err(Error::Invalid("weights of the prediction"));
    }
    let log2_denom = [luma, chroma as u32, chroma as u32];
    let mut entries = [Vec::new(), Vec::new()];
    for (list, &count) in entries.iter_mut().zip(ref_count) {
        let mut flags = vec![[false; 2]; count];
        for kind in 0..if is_color { 2 } else { 1 } {
            for flag in &mut flags {
                flag[kind] = bits.flag()?;
            }
        }
        for [has_luma, has_chroma] in flags {
            let mut entry = Weights { weight: log2_denom.map(|denom| 1 << denom), offset: [0; 3] };
            if has_luma {
                entry.weight[0] += bits.se_range(-128, 127)?;
                entry.offset[0] = bits.se_range(-128, 127)?;
            }
            if has_chroma {
                for i in 1..3 {
                    entry.weight[i] += bits.se_range(-128, 127)?;
                    let delta = bits.se_range(-512, 511)?;
                    entry.offset[i] = (128 + delta - ((128 * entry.weight[i]) >> chroma)).clamp(-128, 127);
                }
            }
            list.push(entry);
        }
    }
    Ok(WeightTable { log2_denom, entries })
}
