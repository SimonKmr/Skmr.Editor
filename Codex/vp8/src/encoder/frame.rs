//! Codes whole frames of one size.

use std::sync::Arc;

use codex_common::{Error, Frame, Result};

use crate::filter::{filter_row, Strength};
use crate::header::{FilterDeltas, FilterHeader, Probs, Quantizers, Segmentation};
use crate::modes::{MacroblockModes, Mv, Surroundings};
use crate::picture::{Picture, Pixels};
use crate::reconstruct::RowAbove;
use crate::tables::AC_QUANT;
use crate::tokens::{Context, Factors};

use super::cost::{token_costs, MvCosts};
use super::header::{best_prob, choose_probs, write_header, HeaderSettings};
use super::inter_search::InterSearch;
use super::intra_search::IntraSearch;
use super::macroblock::{Candidate, Coder, FrameSettings, Levels, Position};
use super::metrics::sse_plane;
use super::quantize::Lambda;
use super::syntax::{write_block, write_modes, Count, Counter, ModeProbs, Sink, Writer};
use super::Effort;

/// Intra macroblocks need more filtering, and the ones which are only copied less.
const FILTER_DELTAS: FilterDeltas = FilterDeltas { is_enabled: true, by_reference: [2, 0, -2, -2], by_mode: [4, -2, 2, 4] };

/// How many bits an error is worth, found by experiments
const LAMBDA: f64 = 0.13;

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum Kind {
    Key,
    /// Also becomes the golden frame
    Golden,
    Normal,
}

/// How a macroblock is stored
struct Macroblock {
    modes: MacroblockModes,
    levels: Levels,
}

struct References {
    last: Arc<Picture>,
    golden: Arc<Picture>,
    altref: Arc<Picture>,
}

/// Everything that is known from the frames before
pub struct Stream {
    pub width: usize,
    pub height: usize,
    columns: usize,
    rows: usize,
    source: Picture,
    macroblocks: Vec<Macroblock>,
    references: Option<References>,
    probs: Probs,
    /// Estimates for the next frame of the same kind
    key_probs: (Probs, ModeProbs),
    mode_probs: ModeProbs,
    filter_level: u8,
    /// Of the last frame if it was not a keyframe
    novelty: Option<f64>,
}

impl Stream {
    pub fn new(width: usize, height: usize) -> Self {
        let (columns, rows) = (width.div_ceil(16), height.div_ceil(16));
        let mode_probs = |is_keyframe| ModeProbs { is_keyframe, skip: 128, inter: 30, last: 200, golden: 128 };
        Stream {
            width,
            height,
            columns,
            rows,
            source: Picture::new(columns, rows),
            macroblocks: Vec::new(),
            references: None,
            probs: Probs::default(),
            key_probs: (Probs::default(), mode_probs(true)),
            mode_probs: mode_probs(false),
            filter_level: 0,
            novelty: None,
        }
    }

    #[cfg(test)]
    pub fn last_picture(&self) -> &Picture {
        &self.references.as_ref().expect("a frame was encoded").last
    }

    pub fn set_source(&mut self, frame: &Frame) {
        for (to, from) in self.source.planes.iter_mut().zip(&frame.planes) {
            copy_plane(to, from);
        }
    }

    /// None if the frame would be better as keyframe because the scene changed.
    pub fn encode(&mut self, kind: Kind, quantizer: u8, effort: Effort) -> Result<Option<Vec<u8>>> {
        let is_keyframe = kind == Kind::Key;
        let (mut picture, novelty) = self.decide(is_keyframe, quantizer, effort);
        // With a lot of noise the prediction never helps, therefore only a sudden change counts
        if !is_keyframe && self.novelty.is_some_and(|before| novelty > 0.85_f64.max(before + 0.15)) {
            return Ok(None);
        }
        self.novelty = (!is_keyframe).then_some(novelty);
        self.choose_filter(&mut picture, is_keyframe, quantizer);
        let data = self.write(kind, quantizer)?;

        let picture = Arc::new(picture);
        self.references = Some(match self.references.take() {
            Some(old) if !is_keyframe => {
                let is_golden = kind == Kind::Golden;
                References {
                    altref: if is_golden { old.golden.clone() } else { old.altref },
                    golden: if is_golden { picture.clone() } else { old.golden },
                    last: picture,
                }
            }
            _ => References { last: picture.clone(), golden: picture.clone(), altref: picture },
        });
        Ok(Some(data))
    }

    /// Chooses modes and coefficients for all macroblocks, and returns the picture before the loop filter
    /// and how large the difference to the last frames is, from 0 to 1. That is what remains after the prediction,
    /// compared to a prediction only from the same frame.
    fn decide(&mut self, is_keyframe: bool, quantizer: u8, effort: Effort) -> (Picture, f64) {
        let mut references: Vec<(u8, &Picture)> = Vec::new();
        if let (Some(all), false) = (&self.references, is_keyframe) {
            for (number, picture) in [(1, &all.last), (2, &all.golden), (3, &all.altref)] {
                let picture: &Picture = picture;
                if !references.iter().any(|(_, other)| std::ptr::eq(*other, picture)) {
                    references.push((number, picture));
                }
            }
        }
        let (probs, mode_probs) = if is_keyframe { (&self.key_probs.0, self.key_probs.1) } else { (&self.probs, self.mode_probs) };
        let quantizers = Quantizers { y_ac: quantizer as i32, y_dc: 0, y2_dc: 0, y2_ac: 0, uv_dc: 0, uv_ac: 0 };
        let frame = FrameSettings {
            source: &self.source,
            references,
            mode_probs,
            probs,
            tokens: token_costs(probs),
            mvs: MvCosts::new(probs),
            factors: Factors::for_segments(&quantizers, &Segmentation::default())[0],
            lambda: Lambda::new(AC_QUANT[quantizer as usize] as i32, LAMBDA),
            effort,
        };

        let mut picture = Picture::new(self.columns, self.rows);
        let mut surroundings = Surroundings::new(self.columns, self.rows);
        let mut row_above = RowAbove::new(self.columns);
        let mut contexts = vec![Context::default(); self.columns];
        let (mut coder, mut intra, mut inter) = (Coder::new(), IntraSearch::new(), InterSearch::new());
        let mut best = Candidate::new();
        let mut macroblocks = Vec::with_capacity(self.columns * self.rows);
        let (mut inter_sum, mut intra_sum) = (0, 0);
        for row in 0..self.rows {
            surroundings.start_row();
            let mut left = Context::default();
            for column in 0..self.columns {
                let position =
                    Position { column, row, surroundings: &surroundings, above: contexts[column], left, row_above: &row_above };
                best.cost = u64::MAX;
                let mut with_blocks = true;
                let mut with_intra = true;
                if !frame.references.is_empty() {
                    let before = self.vectors_before(column, row);
                    let estimate = inter.search(&frame, &position, &mut coder, &mut best, &before);
                    let intra_estimate = intra.estimate(&frame, &position, &picture);
                    inter_sum += estimate.min(intra_estimate);
                    intra_sum += intra_estimate;
                    with_intra = !best.modes.is_skipped || intra_estimate < estimate;
                    with_blocks = intra_estimate < estimate * 2;
                }
                if with_intra {
                    intra.search(&frame, &position, &mut coder, &mut picture, &mut best, with_blocks);
                }

                let has_y2 = best.modes.has_y2();
                best.levels.update_contexts(&mut contexts[column], &mut left, has_y2);
                store(&best.picture, &mut picture, column, row);
                surroundings.remember(column, &best.modes);
                macroblocks.push(Macroblock { modes: best.modes.clone(), levels: best.levels.clone() });
            }
            row_above.save(&picture, row);
        }
        self.macroblocks = macroblocks;
        (picture, inter_sum as f64 / intra_sum.max(1) as f64)
    }

    /// Vectors of the last frame at the same place, and right and below where the current frame has none yet
    fn vectors_before(&self, column: usize, row: usize) -> [Mv; 3] {
        [(0, 0), (1, 0), (0, 1)].map(|(x, y)| {
            let (column, row) = ((column + x).min(self.columns - 1), (row + y).min(self.rows - 1));
            self.macroblocks.get(row * self.columns + column).map_or(Mv::ZERO, |macroblock| macroblock.modes.mvs[0])
        })
    }

    /// Applies the loop filter with the level that comes closest to the source.
    fn choose_filter(&mut self, picture: &mut Picture, is_keyframe: bool, quantizer: u8) {
        let mut trial = Picture::new(self.columns, self.rows);
        let mut error = |level: u8| {
            trial.planes[0].data.copy_from_slice(&picture.planes[0].data);
            self.filter(&mut trial, level, is_keyframe, false);
            sse_plane(&trial.planes[0], &self.source.planes[0])
        };
        let start = if is_keyframe { quantizer * 3 / 8 } else { self.filter_level };
        let mut best = (error(start), start);
        let mut step = if is_keyframe { 8 } else { 4 };
        while step > 0 {
            for level in [best.1.saturating_sub(step), (best.1 + step).min(63)] {
                if level != best.1 {
                    best = best.min((error(level), level));
                }
            }
            step /= 2;
        }
        self.filter_level = best.1;
        self.filter(picture, best.1, is_keyframe, true);
    }

    fn filter(&self, picture: &mut Picture, level: u8, is_keyframe: bool, with_color: bool) {
        if level == 0 {
            return;
        }
        let header = FilterHeader { is_simple: false, level: level as i32, sharpness: 0 };
        for (row, macroblocks) in self.macroblocks.chunks_exact(self.columns).enumerate() {
            let strength = |macroblock: &Macroblock| {
                let has_coefficients = macroblock.levels.ends != [0; 25];
                Strength::new(&header, &Segmentation::default(), &FILTER_DELTAS, &macroblock.modes, has_coefficients)
            };
            let strengths: Vec<Strength> = macroblocks.iter().map(strength).collect();
            filter_row(picture, row, &strengths, &header, is_keyframe, with_color);
        }
    }

    fn write(&mut self, kind: Kind, quantizer: u8) -> Result<Vec<u8>> {
        let is_keyframe = kind == Kind::Key;
        if is_keyframe {
            self.probs = Probs::default();
        }
        let mut counter = Counter::default();
        self.write_coefficients(&mut counter);
        let mut mode_probs = self.count_modes(is_keyframe);
        self.write_all_modes(&mut counter, &mode_probs);
        let probs = choose_probs(&self.probs, &counter, is_keyframe);

        let settings = HeaderSettings {
            quantizer,
            filter_level: self.filter_level,
            is_golden: kind == Kind::Golden,
            filter_deltas: FILTER_DELTAS,
        };
        let bits = write_header(&settings, &mode_probs, &self.probs, &probs);
        let mut first = Writer { bits, probs: &probs };
        self.write_all_modes(&mut first, &mode_probs);
        let first = first.bits.finish();
        let mut second = Writer { bits: super::bits::BoolWriter::new(), probs: &probs };
        self.write_coefficients(&mut second);
        let second = second.bits.finish();

        if first.len() >= 1 << 19 {
            return Err(Error::Unsupported("picture is too large for one partition"));
        }
        let is_shown = 1;
        let tag = !is_keyframe as u32 | is_shown << 4 | (first.len() as u32) << 5;
        let mut data = Vec::with_capacity(10 + first.len() + second.len());
        data.extend(&tag.to_le_bytes()[..3]);
        if is_keyframe {
            data.extend([0x9d, 0x01, 0x2a]);
            data.extend((self.width as u16).to_le_bytes());
            data.extend((self.height as u16).to_le_bytes());
        }
        data.extend(first);
        data.extend(second);

        self.probs = probs;
        // Zero would be no estimate, even if nothing happened in this frame
        mode_probs.last = mode_probs.last.clamp(8, 248);
        mode_probs.golden = mode_probs.golden.clamp(8, 248);
        mode_probs.inter = mode_probs.inter.clamp(8, 248);
        mode_probs.skip = mode_probs.skip.clamp(8, 248);
        if is_keyframe {
            self.key_probs = (self.probs.clone(), mode_probs);
        } else {
            self.mode_probs = mode_probs;
        }
        Ok(data)
    }

    fn count_modes(&self, is_keyframe: bool) -> ModeProbs {
        let prob = |is_counted: fn(&MacroblockModes) -> bool, is_one: fn(&MacroblockModes) -> bool| {
            let mut count: Count = [0; 2];
            for macroblock in self.macroblocks.iter().filter(|macroblock| is_counted(&macroblock.modes)) {
                count[is_one(&macroblock.modes) as usize] += 1;
            }
            best_prob(count)
        };
        ModeProbs {
            is_keyframe,
            skip: prob(|_| true, |modes| modes.is_skipped),
            inter: prob(|_| true, |modes| modes.reference > 0),
            last: prob(|modes| modes.reference > 0, |modes| modes.reference > 1),
            golden: prob(|modes| modes.reference > 1, |modes| modes.reference > 2),
        }
    }

    fn write_all_modes(&self, sink: &mut impl Sink, probs: &ModeProbs) {
        let mut surroundings = Surroundings::new(self.columns, self.rows);
        for (row, macroblocks) in self.macroblocks.chunks_exact(self.columns).enumerate() {
            surroundings.start_row();
            for (column, Macroblock { modes, .. }) in macroblocks.iter().enumerate() {
                write_modes(sink, probs, &surroundings, modes, column, row);
                surroundings.remember(column, modes);
            }
        }
    }

    fn write_coefficients(&self, sink: &mut impl Sink) {
        let mut contexts = vec![Context::default(); self.columns];
        for macroblocks in self.macroblocks.chunks_exact(self.columns) {
            let mut left = Context::default();
            for (Macroblock { modes, levels }, above) in macroblocks.iter().zip(&mut contexts) {
                let has_y2 = modes.has_y2();
                if modes.is_skipped {
                    above.clear(has_y2);
                    left.clear(has_y2);
                    continue;
                }
                let mut write = |index: usize, kind: usize, above: &mut u8, left: &mut u8| {
                    let end = levels.ends[index];
                    write_block(sink, kind, (*above + *left) as usize, &levels.blocks[index], end);
                    *above = (end > 0) as u8;
                    *left = *above;
                };
                if has_y2 {
                    write(24, 1, &mut above.0[8], &mut left.0[8]);
                }
                for i in 0..16 {
                    write(i, if has_y2 { 0 } else { 3 }, &mut above.0[i % 4], &mut left.0[i / 4]);
                }
                for i in 0..8 {
                    let plane = 4 + i / 4 * 2;
                    write(16 + i, 2, &mut above.0[plane + i % 2], &mut left.0[plane + i / 2 % 2]);
                }
            }
        }
    }
}

/// Copies a macroblock into the picture.
fn store(from: &Picture, to: &mut Picture, column: usize, row: usize) {
    for (from, to) in from.planes.iter().zip(to.macroblock(column, row)) {
        for (from, to) in from.data.chunks_exact(from.width).zip(to.data.chunks_mut(to.stride)) {
            to[..from.len()].copy_from_slice(from);
        }
    }
}

/// The space up to whole macroblocks is filled with the last pixels.
fn copy_plane(to: &mut Pixels, from: &codex_common::Plane) {
    let width = to.width;
    for (y, to) in to.data.chunks_exact_mut(width).enumerate() {
        let from = from.row(y.min(from.height - 1));
        let (inside, outside) = to.split_at_mut(from.len());
        for (to, &from) in inside.iter_mut().zip(from) {
            *to = from.min(255) as u8;
        }
        outside.fill(inside[from.len() - 1]);
    }
}
