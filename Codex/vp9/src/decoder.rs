//! State between frames, and the steps to decode one of them.

use crate::adapt::{adapt_coefs, adapt_others, Counts};
use crate::block::ModeInfo;
use crate::boolreader::BoolReader;
use crate::frame::{Picture, Pool};
use crate::header::{self, FrameKind, Header, Persistent, Segmentation};
use crate::inter::Reference;
use crate::loopfilter;
use crate::probs::{read_compressed_header, CompoundReferences, Probs};
use crate::superframe;
use crate::tables::{AC_QUANT, DC_QUANT};
use crate::tile::{decode_tiles, FrameContext};
use codex_common::{Decoder, Error, Frame, Result};
use std::sync::Arc;

/// Decodes VP9, one packet of the container after the other.
pub struct Vp9Decoder {
    threads: usize,
    persistent: Persistent,
    references: [Option<Arc<Picture>>; 8],
    contexts: Box<[Probs; 4]>,
    /// Blocks of the previous frame
    blocks: Vec<ModeInfo>,
    spare_blocks: Vec<ModeInfo>,
    /// Segment of every 8x8 samples, which other frames can use for their prediction
    segments: Vec<u8>,
    previous: Previous,
    pool: Pool,
}

/// Properties of the previous frame
#[derive(Clone, Copy, Default)]
struct Previous {
    width: usize,
    height: usize,
    is_shown: bool,
    is_key: bool,
}

impl Default for Vp9Decoder {
    fn default() -> Self {
        Self::new()
    }
}

impl Vp9Decoder {
    /// Uses as many threads as the processor has.
    pub fn new() -> Self {
        Self::with_threads(std::thread::available_parallelism().map_or(1, |count| count.get()))
    }

    pub fn with_threads(threads: usize) -> Self {
        Vp9Decoder {
            threads: threads.clamp(1, 16),
            persistent: Persistent::default(),
            references: Default::default(),
            contexts: Default::default(),
            blocks: Vec::new(),
            spare_blocks: Vec::new(),
            segments: Vec::new(),
            previous: Previous::default(),
            pool: Pool::default(),
        }
    }

    /// Returns the picture if it should be shown.
    fn decode_frame(&mut self, data: &[u8]) -> Result<Option<Arc<Picture>>> {
        let sizes = self.references.each_ref().map(|picture| picture.as_ref().map(|p| (p.width, p.height)));
        let mut persistent = self.persistent.clone();
        let h = match header::read(data, &mut persistent, &sizes)? {
            FrameKind::Existing(index) => {
                return match &self.references[index] {
                    Some(picture) => Ok(Some(picture.clone())),
                    None => Err(Error::Invalid("the frame to show is missing")),
                }
            }
            FrameKind::Coded(header) => header,
        };
        let compressed = data.get(h.size..h.size + h.compressed_size).ok_or(Error::Invalid("frame is too short"))?;
        let tile_data = split_tiles(&data[h.size + h.compressed_size..], &h)?;

        let format = persistent.format;
        let pictures = h.references.map(|index| {
            let picture = self.references[index].as_ref().filter(|_| !h.is_intra)?;
            picture.format.has_same_samples(&format).then(|| picture.clone())
        });
        let references = pictures.each_ref().map(|picture| Reference::new(picture.as_ref()?, h.width, h.height));
        if !h.is_intra && references.iter().all(|reference| reference.is_none()) {
            return Err(Error::Invalid("all references are missing or have a wrong size"));
        }
        let mut picture = Picture::new(self.pool.take(), format, h.width, h.height)?;
        let threads = self.threads_for(&picture);

        self.persistent = persistent;
        let previous = self.previous;
        let has_same_size = (previous.width, previous.height) == (h.width, h.height);
        self.previous = Previous { width: h.width, height: h.height, is_shown: h.is_shown, is_key: h.is_key };
        let (cols, rows) = (h.width.div_ceil(8), h.height.div_ceil(8));
        if !has_same_size || h.is_intra || h.is_error_resilient {
            self.segments.clear();
            self.segments.resize(cols * rows, 0);
        }
        let previous_blocks = std::mem::take(&mut self.blocks);
        let uses_previous = has_same_size && previous.is_shown && !h.is_error_resilient && !h.is_intra;

        let index = self.reset_contexts(&h);
        let mut probs = self.contexts[index].clone();
        let mut reader = BoolReader::new(compressed)?;
        let (tx_mode, reference_mode) = read_compressed_header(&mut reader, &h, &mut probs);
        reader.check_end()?;
        let segmentation = &self.persistent.segmentation;
        let frame = FrameContext {
            header: &h,
            format,
            segmentation,
            segments: if segmentation.is_enabled { segmentation.segments } else { Default::default() },
            probs: &probs,
            tx_mode,
            reference_mode,
            compound: CompoundReferences::new(&h.sign_bias),
            references,
            previous: (uses_previous && previous_blocks.len() == cols * rows).then_some(&previous_blocks),
            previous_segments: &self.segments,
            cols,
            rows,
            quantizers: quantizers(&h, segmentation, format.bit_depth),
        };
        let mut blocks = std::mem::take(&mut self.spare_blocks);
        blocks.resize(cols * rows, ModeInfo::default());
        let counts = decode_tiles(&frame, &tile_data, &mut picture, &mut blocks, threads)?;
        if h.filter_level > 0 {
            loopfilter::filter(&mut picture, &blocks, &frame, &self.persistent.filter_deltas, threads);
        }

        if h.adapts {
            let mut all = Counts::default();
            counts.iter().for_each(|counts| all.add(counts));
            let before = &self.contexts[index];
            adapt_coefs(&mut probs, before, &all, h.is_intra, previous.is_key);
            if !h.is_intra {
                adapt_others(&mut probs, before, &all, &h, tx_mode);
            }
        }
        if h.stores_context {
            self.contexts[index] = probs;
        }
        if self.persistent.segmentation.updates_map {
            for (segment, block) in self.segments.iter_mut().zip(&blocks) {
                *segment = block.segment;
            }
        }
        self.blocks = blocks;
        self.spare_blocks = previous_blocks;

        drop(pictures);
        let picture = Arc::new(picture);
        for (i, reference) in self.references.iter_mut().enumerate() {
            if h.refresh >> i & 1 == 1 {
                if let Some(old) = reference.replace(picture.clone()) {
                    self.pool.give_back(old);
                }
            }
        }
        Ok(h.is_shown.then_some(picture))
    }

    /// To start a thread takes longer than to decode a small picture.
    fn threads_for(&self, picture: &Picture) -> usize {
        self.threads.min(1 + picture.width * picture.height / (1 << 16))
    }

    /// Returns the index of the probabilities for this frame.
    fn reset_contexts(&mut self, h: &Header) -> usize {
        if !h.is_intra && !h.is_error_resilient {
            return h.context;
        }
        if h.is_key || h.is_error_resilient || h.reset_context == 3 {
            self.contexts.fill(Probs::default());
        } else if h.reset_context == 2 {
            self.contexts[h.context] = Probs::default();
        }
        0
    }
}

/// Returns the data of all tiles, by column and row.
fn split_tiles<'a>(mut data: &'a [u8], h: &Header) -> Result<Vec<Vec<&'a [u8]>>> {
    const TOO_SHORT: Error = Error::Invalid("tiles are too short");
    let (cols, rows) = (1 << h.tile_cols_log2, 1 << h.tile_rows_log2);
    let mut tiles = vec![Vec::with_capacity(rows); cols];
    for i in 0..cols * rows {
        let mut size = data.len();
        if i + 1 < cols * rows {
            let (bytes, rest) = data.split_first_chunk().ok_or(TOO_SHORT)?;
            size = u32::from_be_bytes(*bytes) as usize;
            data = rest;
        }
        let (tile, rest) = data.split_at_checked(size).ok_or(TOO_SHORT)?;
        tiles[i % cols].push(tile);
        data = rest;
    }
    Ok(tiles)
}

/// By segment, luma or chroma, and first or other coefficients
pub fn quantizers(h: &Header, segmentation: &Segmentation, bit_depth: u8) -> [[[i32; 2]; 2]; 8] {
    let depth = (bit_depth as usize - 8) / 2;
    segmentation.segments.map(|segment| {
        let index = match segment.quantizer {
            Some(value) if segmentation.is_enabled => {
                (if segmentation.is_absolute { value } else { h.quantizer + value }).clamp(0, 255)
            }
            _ => h.quantizer,
        };
        let find = |table: &[[i32; 256]; 3], delta: i32| table[depth][(index + delta).clamp(0, 255) as usize];
        [
            [find(&DC_QUANT, h.delta_y_dc), find(&AC_QUANT, 0)],
            [find(&DC_QUANT, h.delta_uv_dc), find(&AC_QUANT, h.delta_uv_ac)],
        ]
    })
}

impl Decoder for Vp9Decoder {
    fn decode(&mut self, data: &[u8], timestamp: i64) -> Result<Vec<Arc<Frame>>> {
        let mut frames = Vec::new();
        for frame in superframe::split(data) {
            if let Some(picture) = self.decode_frame(frame)? {
                frames.push(Arc::new(picture.to_frame(timestamp, self.threads_for(&picture))));
                self.pool.give_back(picture);
            }
        }
        Ok(frames)
    }

    fn flush(&mut self) -> Result<Vec<Arc<Frame>>> {
        Ok(Vec::new())
    }

    fn reset(&mut self) {
        let pool = std::mem::take(&mut self.pool);
        *self = Vp9Decoder { pool, ..Self::with_threads(self.threads) };
    }
}
