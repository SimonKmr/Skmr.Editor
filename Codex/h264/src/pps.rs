//! Picture parameter set, and everything that follows from both parameter sets.

use crate::bits::Bits;
use crate::scaling::{self, Factors};
use crate::sps::Sps;
use codex_common::{Chroma, Error, Result};
use std::sync::Arc;

pub struct Pps {
    pub is_cabac: bool,
    /// Slice headers contain the difference between the numbers of both fields
    pub has_poc_delta: bool,
    /// Number of reference pictures if the slice says nothing else
    pub ref_count: [usize; 2],
    pub is_weighted: bool,
    pub weighted_b: u32,
    pub qp: i32,
    pub chroma_qp_offset: [i32; 2],
    pub has_deblocking_control: bool,
    /// Intra prediction does not use samples of inter prediction
    pub is_intra_constrained: bool,
    pub has_redundant_pictures: bool,
    pub has_transform_8x8: bool,
}

/// Numbers of the set itself and of the sequence parameter set
pub fn read_ids(data: &[u8]) -> Result<(u32, u32)> {
    let mut bits = Bits::new(data);
    Ok((bits.ue_max(255)?, bits.ue_max(31)?))
}

/// Both parameter sets of a picture
pub struct Params {
    pub sps: Arc<Sps>,
    pub pps: Pps,
    pub factors: Factors,
}

impl Params {
    /// `data` is the picture parameter set. How it has to be read depends on the other one.
    pub fn new(sps: Arc<Sps>, data: &[u8]) -> Result<Self> {
        let mut bits = Bits::new(data);
        bits.ue();
        bits.ue();
        let is_cabac = bits.flag();
        let has_poc_delta = bits.flag();
        if bits.ue() != 0 {
            return Err(Error::Unsupported("slice groups"));
        }
        let ref_count = [bits.ue_max(31)? as usize + 1, bits.ue_max(31)? as usize + 1];
        let is_weighted = bits.flag();
        let weighted_b = bits.bits(2);
        let offset = 6 * (sps.bit_depth as i32 - 8);
        let qp = 26 + bits.se_range(-26 - offset, 25)?;
        bits.se();
        let first_offset = bits.se_range(-12, 12)?;
        let has_deblocking_control = bits.flag();
        let is_intra_constrained = bits.flag();
        let has_redundant_pictures = bits.flag();
        bits.check()?;
        let mut second_offset = first_offset;
        let mut has_transform_8x8 = false;
        let mut lists = sps.scaling.clone().unwrap_or(scaling::FLAT.clone());
        if bits.has_more() {
            has_transform_8x8 = bits.flag();
            if bits.flag() {
                let of_kind = if sps.chroma == Chroma::Yuv444 { 6 } else { 2 };
                let count = 6 + if has_transform_8x8 { of_kind } else { 0 };
                lists = scaling::parse(&mut bits, count, sps.scaling.as_ref().unwrap_or(&scaling::DEFAULT));
            }
            second_offset = bits.se_range(-12, 12)?;
        }
        let factors = Factors::new(&lists, sps.bit_depth);
        let pps = Pps {
            is_cabac,
            has_poc_delta,
            ref_count,
            is_weighted,
            weighted_b,
            qp,
            chroma_qp_offset: [first_offset, second_offset],
            has_deblocking_control,
            is_intra_constrained,
            has_redundant_pictures,
            has_transform_8x8,
        };
        Ok(Params { sps, pps, factors })
    }

    /// Quantizer of a color component for the one of luma, without the offset of larger bit depths
    pub fn chroma_qp(&self, component: usize, qp: i32) -> i32 {
        #[rustfmt::skip]
        const TABLE: [i8; 22] = [29, 30, 31, 32, 32, 33, 34, 34, 35, 35, 36, 36, 37, 37, 37, 38, 38, 38, 39, 39, 39, 39];
        let qp = (qp + self.pps.chroma_qp_offset[component - 1]).clamp(-6 * (self.sps.bit_depth as i32 - 8), 51);
        if qp < 30 { qp } else { TABLE[qp as usize - 30] as i32 }
    }
}
