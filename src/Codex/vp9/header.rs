//! The uncompressed header of a frame, section 6.2 of the specification.

use crate::bits::BitReader;
use codex_common::{Chroma, Color, Error, Result};

pub const SWITCHABLE: u8 = 4;

/// Values that are kept until another frame changes them.
#[derive(Clone, Debug, Default)]
pub struct Persistent {
    pub format: Format,
    pub filter_deltas: FilterDeltas,
    pub segmentation: Segmentation,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Format {
    pub bit_depth: u8,
    /// By how many bits the color planes are smaller
    pub shift_x: u32,
    pub shift_y: u32,
    pub color: Color,
}

impl Default for Format {
    fn default() -> Self {
        Format { bit_depth: 8, shift_x: 1, shift_y: 1, color: color(1, false) }
    }
}

impl Format {
    pub fn chroma(&self) -> Chroma {
        match (self.shift_x, self.shift_y) {
            (0, 0) => Chroma::Yuv444,
            (1, 0) => Chroma::Yuv422,
            _ => Chroma::Yuv420,
        }
    }

    pub fn has_same_samples(&self, other: &Format) -> bool {
        (self.bit_depth, self.shift_x, self.shift_y) == (other.bit_depth, other.shift_x, other.shift_y)
    }
}

/// Changes of the strength of the loop filter
#[derive(Clone, Debug, Default)]
pub struct FilterDeltas {
    pub is_enabled: bool,
    pub by_reference: [i32; 4],
    pub by_mode: [i32; 2],
}

#[derive(Clone, Debug, Default)]
pub struct Segmentation {
    pub is_enabled: bool,
    pub updates_map: bool,
    pub is_temporal: bool,
    pub is_absolute: bool,
    pub tree: [u8; 7],
    pub predicted: [u8; 3],
    pub segments: [Segment; 8],
}

#[derive(Clone, Copy, Debug, Default)]
pub struct Segment {
    pub quantizer: Option<i32>,
    pub filter_level: Option<i32>,
    pub reference: Option<u8>,
    pub is_skipped: bool,
}

#[derive(Clone, Debug, Default)]
pub struct Header {
    pub is_key: bool,
    pub is_shown: bool,
    pub is_error_resilient: bool,
    pub is_intra: bool,
    pub reset_context: u8,
    pub refresh: u8,
    pub references: [usize; 3],
    /// By the number of the reference, the first one stands for intra prediction
    pub sign_bias: [bool; 4],
    pub width: usize,
    pub height: usize,
    pub has_eighths: bool,
    pub filter: u8,
    pub stores_context: bool,
    pub adapts: bool,
    pub context: usize,
    pub filter_level: i32,
    pub sharpness: i32,
    pub quantizer: i32,
    pub delta_y_dc: i32,
    pub delta_uv_dc: i32,
    pub delta_uv_ac: i32,
    pub is_lossless: bool,
    pub tile_cols_log2: u32,
    pub tile_rows_log2: u32,
    pub compressed_size: usize,
    /// Size of this header
    pub size: usize,
}

pub enum FrameKind {
    /// Shows a frame that was decoded earlier.
    Existing(usize),
    Coded(Box<Header>),
}

/// `sizes` has the width and height of all available references.
pub fn read(data: &[u8], state: &mut Persistent, sizes: &[Option<(usize, usize)>; 8]) -> Result<FrameKind> {
    let r = &mut BitReader::new(data);
    if r.bits(2)? != 2 {
        return Err(Error::Invalid("marker of a frame"));
    }
    let profile = r.bit()? as u8 | (r.bit()? as u8) << 1;
    if profile == 3 && r.bit()? {
        return Err(Error::Unsupported("profile"));
    }
    if r.bit()? {
        return Ok(FrameKind::Existing(r.bits(3)? as usize));
    }
    let mut h = Header { is_key: !r.bit()?, is_shown: r.bit()?, is_error_resilient: r.bit()?, ..Default::default() };
    if h.is_key {
        read_sync_code(r)?;
        state.format = read_format(r, profile)?;
        (h.width, h.height) = read_size(r)?;
        skip_render_size(r)?;
        h.refresh = 0xff;
        h.is_intra = true;
    } else {
        h.is_intra = !h.is_shown && r.bit()?;
        h.reset_context = if h.is_error_resilient { 0 } else { r.bits(2)? as u8 };
        if h.is_intra {
            read_sync_code(r)?;
            state.format = if profile > 0 { read_format(r, profile)? } else { Format::default() };
            h.refresh = r.bits(8)? as u8;
            (h.width, h.height) = read_size(r)?;
            skip_render_size(r)?;
        } else {
            h.refresh = r.bits(8)? as u8;
            for i in 0..3 {
                h.references[i] = r.bits(3)? as usize;
                // Not in the specification, but the usual decoders ignore the bit in error resilient frames.
                h.sign_bias[i + 1] = r.bit()? && !h.is_error_resilient;
            }
            (h.width, h.height) = read_size_with_references(r, &h.references, sizes)?;
            skip_render_size(r)?;
            h.has_eighths = r.bit()?;
            h.filter = if r.bit()? { SWITCHABLE } else { [1, 0, 2, 3][r.bits(2)? as usize] };
        }
    }
    if h.is_error_resilient {
        (h.stores_context, h.adapts) = (false, false);
    } else {
        h.stores_context = r.bit()?;
        h.adapts = !r.bit()?;
    }
    h.context = r.bits(2)? as usize;
    if h.is_intra || h.is_error_resilient {
        state.filter_deltas = FilterDeltas { is_enabled: true, by_reference: [1, 0, -1, -1], by_mode: [0; 2] };
        state.segmentation = Segmentation::default();
    }
    h.filter_level = r.bits(6)? as i32;
    h.sharpness = r.bits(3)? as i32;
    read_filter_deltas(r, &mut state.filter_deltas)?;
    h.quantizer = r.bits(8)? as i32;
    for delta in [&mut h.delta_y_dc, &mut h.delta_uv_dc, &mut h.delta_uv_ac] {
        *delta = if r.bit()? { r.signed(4)? } else { 0 };
    }
    h.is_lossless = h.quantizer == 0 && h.delta_y_dc == 0 && h.delta_uv_dc == 0 && h.delta_uv_ac == 0;
    read_segmentation(r, &mut state.segmentation)?;
    read_tiles(r, &mut h)?;
    h.compressed_size = r.bits(16)? as usize;
    if h.compressed_size == 0 {
        return Err(Error::Invalid("size of the compressed header"));
    }
    h.size = r.bytes();
    Ok(FrameKind::Coded(Box::new(h)))
}

fn read_sync_code(r: &mut BitReader) -> Result<()> {
    if r.bits(24)? != 0x498342 {
        return Err(Error::Invalid("sync code"));
    }
    Ok(())
}

fn read_format(r: &mut BitReader, profile: u8) -> Result<Format> {
    let bit_depth = if profile < 2 {
        8
    } else if r.bit()? {
        12
    } else {
        10
    };
    let has_subsampling = profile & 1 == 1;
    let space = r.bits(3)?;
    if space == 7 {
        if !has_subsampling {
            return Err(Error::Invalid("RGB is not possible in this profile"));
        }
        if r.bit()? {
            return Err(Error::Unsupported("reserved bit"));
        }
        return Ok(Format { bit_depth, shift_x: 0, shift_y: 0, color: color(space, true) });
    }
    let color = color(space, r.bit()?);
    let (mut shift_x, mut shift_y) = (1, 1);
    if has_subsampling {
        (shift_x, shift_y) = (r.bit()? as u32, r.bit()? as u32);
        if r.bit()? {
            return Err(Error::Unsupported("reserved bit"));
        }
        match (shift_x, shift_y) {
            (1, 1) => return Err(Error::Invalid("4:2:0 is not possible in this profile")),
            (0, 1) => return Err(Error::Unsupported("4:4:0")),
            _ => {}
        }
    }
    Ok(Format { bit_depth, shift_x, shift_y, color })
}

/// The numbers of H.273 for the color space. BT.2020 says nothing about PQ and HLG, only the container knows them.
fn color(space: u32, is_full_range: bool) -> Color {
    let (primaries, transfer, matrix) = match space {
        1 => (5, 6, 5),
        2 => (1, 1, 1),
        3 => (6, 6, 6),
        4 => (7, 7, 7),
        5 => (9, 2, 9),
        7 => (1, 13, 0),
        _ => (2, 2, 2),
    };
    Color { primaries, transfer, matrix, is_full_range }
}

fn read_size(r: &mut BitReader) -> Result<(usize, usize)> {
    Ok((r.bits(16)? as usize + 1, r.bits(16)? as usize + 1))
}

fn read_size_with_references(
    r: &mut BitReader,
    references: &[usize; 3],
    sizes: &[Option<(usize, usize)>; 8],
) -> Result<(usize, usize)> {
    for &reference in references {
        if r.bit()? {
            return sizes[reference].ok_or(Error::Invalid("a reference is missing"));
        }
    }
    read_size(r)
}

/// Only a hint how large the video should be shown
fn skip_render_size(r: &mut BitReader) -> Result<()> {
    if r.bit()? {
        r.bits(32)?;
    }
    Ok(())
}

fn read_filter_deltas(r: &mut BitReader, deltas: &mut FilterDeltas) -> Result<()> {
    deltas.is_enabled = r.bit()?;
    if deltas.is_enabled && r.bit()? {
        for delta in deltas.by_reference.iter_mut().chain(&mut deltas.by_mode) {
            if r.bit()? {
                *delta = r.signed(6)?;
            }
        }
    }
    Ok(())
}

fn read_segmentation(r: &mut BitReader, s: &mut Segmentation) -> Result<()> {
    s.is_enabled = r.bit()?;
    s.updates_map = false;
    s.is_temporal = false;
    if !s.is_enabled {
        return Ok(());
    }
    s.updates_map = r.bit()?;
    if s.updates_map {
        for probability in &mut s.tree {
            *probability = read_probability(r)?;
        }
        s.is_temporal = r.bit()?;
        s.predicted = [255; 3];
        if s.is_temporal {
            for probability in &mut s.predicted {
                *probability = read_probability(r)?;
            }
        }
    }
    if r.bit()? {
        s.is_absolute = r.bit()?;
        for segment in &mut s.segments {
            segment.quantizer = if r.bit()? { Some(r.signed(8)?) } else { None };
            segment.filter_level = if r.bit()? { Some(r.signed(6)?) } else { None };
            segment.reference = if r.bit()? { Some(r.bits(2)? as u8) } else { None };
            segment.is_skipped = r.bit()?;
        }
    }
    Ok(())
}

fn read_probability(r: &mut BitReader) -> Result<u8> {
    Ok(if r.bit()? { r.bits(8)? as u8 } else { 255 })
}

fn read_tiles(r: &mut BitReader, h: &mut Header) -> Result<()> {
    let cols = h.width.div_ceil(64);
    let mut min = 0;
    while 64 << min < cols {
        min += 1;
    }
    let mut max = 1;
    while cols >> max >= 4 {
        max += 1;
    }
    h.tile_cols_log2 = min;
    while h.tile_cols_log2 < max - 1 && r.bit()? {
        h.tile_cols_log2 += 1;
    }
    if r.bit()? {
        h.tile_rows_log2 = 1 + r.bit()? as u32;
    }
    Ok(())
}
