//! Picture parameter set, and the order of the CTUs that follows from it.

use crate::bits::Bits;
use crate::scaling::Scaling;
use crate::sps::Sps;
use std::sync::Arc;
use codex_common::{Error, Result};

pub enum Tiles {
    Uniform(usize, usize),
    /// Widths and heights in CTUs, without the last one
    Explicit(Vec<usize>, Vec<usize>),
}

pub struct Pps {
    pub id: u32,
    pub sps_id: u32,
    pub dependent_slices: bool,
    pub has_output_flag: bool,
    pub extra_slice_bits: u32,
    pub sign_hiding: bool,
    pub has_cabac_init: bool,
    pub ref_count: [u32; 2],
    pub qp: i32,
    pub constrained_intra: bool,
    pub transform_skip: bool,
    /// How often a CTU is divided for changes of QP, None if QP never changes
    pub qp_delta_depth: Option<u32>,
    pub chroma_qp: [i32; 2],
    pub has_slice_chroma_qp: bool,
    pub weighted_pred: bool,
    pub weighted_bipred: bool,
    pub lossless: bool,
    pub tiles: Option<Tiles>,
    pub wavefront: bool,
    pub filter_across_tiles: bool,
    pub filter_across_slices: bool,
    pub can_override_deblocking: bool,
    pub deblocking_off: bool,
    pub beta_offset: i32,
    pub tc_offset: i32,
    pub scaling: Option<Scaling>,
    pub can_modify_lists: bool,
    pub log2_merge_level: u32,
    pub has_slice_extension: bool,
}

impl Pps {
    /// The number of a set, also if the rest of it can not be read.
    pub fn read_id(data: &[u8]) -> Option<u32> {
        Bits::new(data).ue_max(63).ok()
    }

    /// `data` starts after the header of the NAL unit.
    pub fn parse(data: &[u8]) -> Result<Pps> {
        let bits = &mut Bits::new(data);
        let id = bits.ue_max(63)?;
        let sps_id = bits.ue_max(15)?;
        let dependent_slices = bits.flag()?;
        let has_output_flag = bits.flag()?;
        let extra_slice_bits = bits.bits(3)?;
        let sign_hiding = bits.flag()?;
        let has_cabac_init = bits.flag()?;
        let ref_count = [bits.ue_max(14)? + 1, bits.ue_max(14)? + 1];
        let qp = 26 + bits.se_range(-26 - 48, 25)?;
        let constrained_intra = bits.flag()?;
        let transform_skip = bits.flag()?;
        let qp_delta_depth = if bits.flag()? { Some(bits.ue_max(3)?) } else { None };
        let chroma_qp = [bits.se_range(-12, 12)?, bits.se_range(-12, 12)?];
        let has_slice_chroma_qp = bits.flag()?;
        let weighted_pred = bits.flag()?;
        let weighted_bipred = bits.flag()?;
        let lossless = bits.flag()?;
        let has_tiles = bits.flag()?;
        let wavefront = bits.flag()?;
        let mut tiles = None;
        let mut filter_across_tiles = true;
        if has_tiles {
            let columns = bits.ue_max(1023)? as usize + 1;
            let rows = bits.ue_max(1023)? as usize + 1;
            tiles = Some(if bits.flag()? {
                Tiles::Uniform(columns, rows)
            } else {
                let mut sizes = |count: usize| (1..count).map(|_| Ok(bits.ue_max(16384)? as usize + 1)).collect::<Result<Vec<_>>>();
                Tiles::Explicit(sizes(columns)?, sizes(rows)?)
            });
            filter_across_tiles = bits.flag()?;
        }
        let filter_across_slices = bits.flag()?;
        let (mut can_override_deblocking, mut deblocking_off, mut beta_offset, mut tc_offset) = (false, false, 0, 0);
        if bits.flag()? {
            can_override_deblocking = bits.flag()?;
            deblocking_off = bits.flag()?;
            if !deblocking_off {
                beta_offset = bits.se_range(-6, 6)? * 2;
                tc_offset = bits.se_range(-6, 6)? * 2;
            }
        }
        let mut scaling = None;
        if bits.flag()? {
            // The additional lists for 4:4:4 are never read without the range extensions, but they are always derived.
            scaling = Some(Scaling::parse(bits, true)?);
        }
        let can_modify_lists = bits.flag()?;
        let log2_merge_level = bits.ue_max(4)? + 2;
        let has_slice_extension = bits.flag()?;
        if bits.flag()? {
            let is_range = bits.flag()?;
            bits.skip(7)?;
            if is_range {
                let has_big_skip = transform_skip && bits.ue()? != 0;
                let has_tools = bits.bits(2)? != 0;
                if has_big_skip || has_tools || bits.ue()? != 0 || bits.ue()? != 0 {
                    return Err(Error::Unsupported("tools of the range extensions"));
                }
            }
        }
        Ok(Pps {
            id,
            sps_id,
            dependent_slices,
            has_output_flag,
            extra_slice_bits,
            sign_hiding,
            has_cabac_init,
            ref_count,
            qp,
            constrained_intra,
            transform_skip,
            qp_delta_depth,
            chroma_qp,
            has_slice_chroma_qp,
            weighted_pred,
            weighted_bipred,
            lossless,
            tiles,
            wavefront,
            filter_across_tiles,
            filter_across_slices,
            can_override_deblocking,
            deblocking_off,
            beta_offset,
            tc_offset,
            scaling,
            can_modify_lists,
            log2_merge_level,
            has_slice_extension,
        })
    }
}

/// Position and tile of a CTU
#[derive(Clone, Copy, Default)]
pub struct CtbPlace {
    /// Index in decoding order
    pub order: u32,
    pub tile: u16,
    /// First column of the tile
    pub is_tile_left: bool,
    /// First CTU of the tile
    pub is_tile_start: bool,
    /// Column 1 of the tile, after which a wavefront hands over its state
    pub is_second: bool,
}

/// Both parameter sets that a picture uses
pub struct Params {
    pub sps: Arc<Sps>,
    pub pps: Arc<Pps>,
    /// By position from left to right and top to bottom
    pub places: Vec<CtbPlace>,
    /// Position for every index in decoding order
    pub raster: Vec<u32>,
}

impl Params {
    pub fn new(sps: Arc<Sps>, pps: Arc<Pps>) -> Result<Params> {
        let (w, h) = (sps.width_ctb, sps.height_ctb);
        let (columns, rows) = match &pps.tiles {
            None => (vec![0, w], vec![0, h]),
            Some(Tiles::Uniform(columns, rows)) => (uniform(*columns, w)?, uniform(*rows, h)?),
            Some(Tiles::Explicit(columns, rows)) => (explicit(columns, w)?, explicit(rows, h)?),
        };
        if pps.qp < -6 * (sps.bit_depth as i32 - 8) {
            return Err(Error::Invalid("QP is out of range"));
        }
        if pps.qp_delta_depth.is_some_and(|depth| depth > sps.log2_ctb - sps.log2_min_cb) || pps.log2_merge_level > sps.log2_ctb {
            return Err(Error::Invalid("size of the blocks"));
        }
        let mut places = vec![CtbPlace::default(); w * h];
        let mut raster = Vec::with_capacity(w * h);
        let mut tile = 0;
        for row in rows.windows(2) {
            for column in columns.windows(2) {
                for y in row[0]..row[1] {
                    for x in column[0]..column[1] {
                        places[y * w + x] = CtbPlace {
                            order: raster.len() as u32,
                            tile,
                            is_tile_left: x == column[0],
                            is_tile_start: x == column[0] && y == row[0],
                            is_second: x == column[0] + 1,
                        };
                        raster.push((y * w + x) as u32);
                    }
                }
                tile = tile.wrapping_add(1);
            }
        }
        Ok(Params { sps, pps, places, raster })
    }
}

const TILES: Error = Error::Invalid("size of the tiles");

fn uniform(count: usize, size: usize) -> Result<Vec<usize>> {
    if count > size {
        return Err(TILES);
    }
    Ok((0..=count).map(|i| i * size / count).collect())
}

fn explicit(sizes: &[usize], size: usize) -> Result<Vec<usize>> {
    let mut starts = vec![0];
    let mut sum = 0;
    for part in sizes {
        sum += part;
        starts.push(sum);
    }
    if sum >= size {
        return Err(TILES);
    }
    starts.push(size);
    Ok(starts)
}
