//! Encodes one frame, and keeps what the next ones need from it.

use super::boolwriter::BoolWriter;
use super::filter_level::choose_filter_level;
use super::header;
use super::motion::MvCosts;
use super::search::{Search, Shared};
use super::sink::Counter;
use super::tokens::CoefCosts;
use super::write::{write_tile, TileData};
use super::Effort;
use crate::adapt::{adapt_coefs, adapt_others, Counts};
use crate::block::ModeInfo;
use crate::boolreader::BoolReader;
use crate::decoder::quantizers;
use crate::frame::{Picture, Pool};
use crate::header::{FilterDeltas, Format, Header, Segmentation, SWITCHABLE};
use crate::inter::Reference;
use crate::loopfilter;
use crate::probs::{CompoundReferences, Probs, ReferenceMode, TxMode};
use crate::threads::run_all;
use crate::tile::{split_into_tiles, FrameContext, Tile, TileArea};
use codex_common::Result;
use std::sync::Arc;

/// What the order of the frames decides about one of them
#[derive(Clone, Debug, Default)]
pub struct Plan {
    pub is_key: bool,
    pub is_shown: bool,
    /// Indices of the references: last, golden and alternative
    pub references: [usize; 3],
    /// If the alternative reference is shown later than this frame
    pub has_future: bool,
    /// The references that are replaced by this frame, as bits
    pub refresh: u8,
    /// Index of the quantizer, not 0
    pub quantizer: i32,
    /// Which probabilities are used, frames of the same kind should have the same.
    pub context: usize,
}

/// A frame that has no influence on the next ones until [`Stream::accept`]
pub struct Coded {
    pub data: Vec<u8>,
    header: Header,
    picture: Picture,
    blocks: Vec<ModeInfo>,
    probs: Probs,
    /// Index and new value of [`Stream::filter_offsets`]
    filter_offset: (usize, i32),
}

/// State between frames, like in the decoder
pub struct Stream {
    pub format: Format,
    width: usize,
    height: usize,
    threads: usize,
    effort: Effort,
    references: [Option<Arc<Picture>>; 8],
    contexts: Box<[Probs; 4]>,
    /// Blocks of the previous frame
    blocks: Vec<ModeInfo>,
    is_previous_shown: bool,
    is_previous_key: bool,
    /// Strength of the loop filter compared to a guess, by kind of frame
    filter_offsets: [i32; 4],
    pool: Pool,
    /// All pictures in the order of coding
    #[cfg(test)]
    pub coded: Vec<Arc<Picture>>,
}

impl Stream {
    pub fn new(format: Format, width: usize, height: usize, threads: usize, effort: Effort) -> Self {
        Stream {
            format,
            width,
            height,
            threads,
            effort,
            references: Default::default(),
            contexts: Default::default(),
            blocks: Vec::new(),
            is_previous_shown: false,
            is_previous_key: false,
            filter_offsets: [0; 4],
            pool: Pool::default(),
            #[cfg(test)]
            coded: Vec::new(),
        }
    }

    pub fn encode(&mut self, source: &Picture, plan: &Plan) -> Result<Coded> {
        let (cols, rows) = (self.width.div_ceil(8), self.height.div_ceil(8));
        let mut h = self.header(plan);
        if h.is_key {
            self.contexts.fill(Probs::default());
        }
        let context = h.context;
        let mut probs = self.contexts[context].clone();
        let segmentation = Segmentation::default();
        let pictures = h.references.map(|index| self.references[index].clone().filter(|_| !h.is_key));
        let references = pictures.each_ref().map(|picture| Reference::new(picture.as_ref()?, h.width, h.height));
        let uses_previous = self.is_previous_shown && !h.is_intra && self.blocks.len() == cols * rows;
        let mut uses_reference = [true; 3];
        for i in 1..3 {
            uses_reference[i] = !h.references[..i].contains(&h.references[i]);
        }
        let uses_compound = plan.has_future && uses_reference[2] && !h.is_key && self.effort.uses_compound;
        let frame = FrameContext {
            header: &h,
            format: self.format,
            segmentation: &segmentation,
            segments: Default::default(),
            probs: &probs,
            tx_mode: TxMode::Select,
            reference_mode: if uses_compound { ReferenceMode::Select } else { ReferenceMode::Single },
            compound: CompoundReferences::new(&h.sign_bias),
            references,
            previous: uses_previous.then_some(&self.blocks),
            previous_segments: &[],
            cols,
            rows,
            quantizers: quantizers(&h, &segmentation, self.format.bit_depth),
        };
        let quantizer = frame.quantizers[0][0][1] as f32;
        // The same in units of samples with 8 bits or more
        let step = quantizer / 8.0;
        let shared = Shared {
            frame: &frame,
            source,
            coef_costs: CoefCosts::new(&probs.coef, self.format.bit_depth),
            mv_costs: MvCosts::new(&probs, h.has_eighths),
            lambda: self.effort.tuning.lambda * quantizer * quantizer / 512.0,
            lambda_satd: self.effort.tuning.lambda_satd * step / 512.0,
            lambda_sad: self.effort.tuning.lambda_sad * step / 512.0,
            good_sad: self.effort.tuning.good_sad * step,
            accepted_cost: self.effort.tuning.accepted_cost * step * step,
            negligible_error: self.effort.tuning.negligible_error * quantizer * quantizer,
            uses_reference,
            effort: self.effort,
        };

        let mut picture = Picture::new(self.pool.take(), self.format, self.width, self.height)?;
        let mut blocks = vec![ModeInfo::default(); cols * rows];
        let columns = split_into_tiles(&frame, &mut picture, &mut blocks);
        let areas: Vec<_> =
            columns.iter().map(|c| TileArea { row: 0, row_end: rows, col: c.col, col_end: c.col_end }).collect();
        let tiles = run_all(columns, self.threads, |column| -> Result<TileData> {
            // The reader is only needed for decoding.
            let mut search = Search::new(Tile::new(&frame, column, BoolReader::new(&[0])?), &shared);
            search.run();
            Ok(search.data)
        });
        let tiles = tiles.into_iter().collect::<Result<Vec<_>>>()?;

        let mut frame = frame.clone();
        if !blocks.iter().any(|block| block.is_compound()) {
            frame.reference_mode = ReferenceMode::Single;
        }
        let jobs = || areas.iter().zip(&tiles).collect::<Vec<_>>();
        let counts = run_all(jobs(), self.threads, |(area, data)| {
            let mut counter = Counter::default();
            write_tile(&mut counter, &frame, &probs, &blocks, *area, data);
            counter.0
        });
        let mut all = Counts::default();
        counts.iter().for_each(|counts| all.add(counts));
        let mut new_probs = probs.clone();
        let mut compressed = BoolWriter::new();
        header::compressed(&mut compressed, &h, frame.tx_mode, frame.reference_mode, &mut new_probs, &all);
        let compressed = compressed.finish();
        let packets = run_all(jobs(), self.threads, |(area, data)| {
            let mut writer = BoolWriter::new();
            write_tile(&mut writer, &frame, &new_probs, &blocks, *area, data);
            writer.finish()
        });

        // The filter depends on nothing that is written before it.
        let kind = if h.is_key { 0 } else { 1 + plan.context.min(2) };
        let deltas = FilterDeltas { is_enabled: true, by_reference: [1, 0, -1, -1], by_mode: [0; 2] };
        let filter = |picture: &mut Picture, level: i32| {
            if level > 0 {
                let header = Header { filter_level: level, ..h.clone() };
                let frame = FrameContext { header: &header, ..frame.clone() };
                loopfilter::filter(picture, &blocks, &frame, &deltas, self.threads);
            }
        };
        let mut offset = self.filter_offsets[kind];
        let level = choose_filter_level(
            &mut picture,
            source,
            quantizer,
            &mut offset,
            self.effort.filter_tries,
            self.threads,
            filter,
        );

        let tx_mode = frame.tx_mode;
        h.filter_level = level;
        h.compressed_size = compressed.len();
        let mut data = header::uncompressed(&h, &self.format);
        data.extend(compressed);
        for (i, packet) in packets.iter().enumerate() {
            if i + 1 < packets.len() {
                data.extend((packet.len() as u32).to_be_bytes());
            }
            data.extend(packet);
        }

        // From here on exactly like the decoder
        probs = new_probs;
        let before = &self.contexts[context];
        adapt_coefs(&mut probs, before, &all, h.is_intra, self.is_previous_key);
        if !h.is_intra {
            adapt_others(&mut probs, before, &all, &h, tx_mode);
        }
        Ok(Coded { data, header: h, picture, blocks, probs, filter_offset: (kind, offset) })
    }

    /// Makes a frame the previous one of the next. Returns the data.
    pub fn accept(&mut self, coded: Coded) -> Vec<u8> {
        let Coded { data, header, picture, blocks, probs, filter_offset } = coded;
        self.contexts[header.context] = probs;
        self.filter_offsets[filter_offset.0] = filter_offset.1;
        self.is_previous_shown = header.is_shown;
        self.is_previous_key = header.is_key;
        self.blocks = blocks;
        let picture = Arc::new(picture);
        #[cfg(test)]
        self.coded.push(picture.clone());
        for (i, reference) in self.references.iter_mut().enumerate() {
            if header.refresh >> i & 1 == 1 {
                if let Some(old) = reference.replace(picture.clone()) {
                    self.pool.give_back(old);
                }
            }
        }
        data
    }

    fn header(&self, plan: &Plan) -> Header {
        let limits = header::tile_limits(self.width);
        Header {
            is_key: plan.is_key,
            is_intra: plan.is_key,
            is_shown: plan.is_shown,
            refresh: if plan.is_key { 0xff } else { plan.refresh },
            references: plan.references,
            sign_bias: [false, false, false, plan.has_future],
            width: self.width,
            height: self.height,
            // With large quantizers the additional bits are not worth it.
            has_eighths: !plan.is_key && plan.quantizer < 128,
            filter: if self.effort.chooses_filter { SWITCHABLE } else { 0 },
            stores_context: true,
            adapts: true,
            context: if plan.is_key { 0 } else { plan.context },
            quantizer: plan.quantizer,
            tile_cols_log2: (self.width / 480).max(1).ilog2().clamp(limits.0, limits.1),
            ..Default::default()
        }
    }

    pub fn show_existing(&self, index: usize) -> Vec<u8> {
        header::show_existing(&self.format, index)
    }
}
