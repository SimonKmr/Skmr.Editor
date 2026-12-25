//! Codes whole frames of one size.

use std::sync::Arc;

use codex_common::{Error, Frame, Result};

use crate::filter::{filter_plane, Strength};
use crate::header::{FilterDeltas, FilterHeader, Probs, Quantizers, Segmentation};
use crate::modes::{MacroblockModes, Surroundings};
use crate::picture::{Picture, Pixels};
use crate::tables::AC_QUANT;
use crate::tokens::{Context, Factors};

use super::cost::{token_costs, MvCosts};
use super::header::{best_prob, choose_probs, write_header, HeaderSettings};
use super::macroblock::FrameSettings;
use super::metrics::sse_row;
use super::quantize::{Lambda, QuickFactors};
use super::quick_search::estimate_novelty;
use super::rows::{self, Macroblock, Size};
use super::syntax::{write_block, write_modes, Count, Counter, ModeProbs, Sink, Writer};
use super::Effort;

/// Intra macroblocks need more filtering, and the ones which are only copied less.
const FILTER_DELTAS: FilterDeltas = FilterDeltas { is_enabled: true, by_reference: [2, 0, -2, -2], by_mode: [4, -2, 2, 4] };

/// How many bits an error is worth, found by experiments
const LAMBDA: f64 = 0.13;

/// The part of a step from which on `Effort::is_quick` rounds up, in keyframes and in others
const QUICK_ROUNDING: [f64; 2] = [0.33, 0.17];

/// Up to which difference of a pixel, in steps of the quantizer, `Effort::is_quick` does not search for motion
const QUIET: f64 = 0.08;

/// The size of the first partition has only 19 bits.
const MODES_LIMIT: usize = 1 << 19;

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum Kind {
    Key,
    /// Also becomes the golden frame
    Golden,
    Normal,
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
    estimates: (Probs, ModeProbs),
    filter_level: u8,
    /// Of the last frame if it was not a keyframe
    novelty: Option<f64>,
    /// The modes of a frame must need less bytes than this.
    pub modes_limit: usize,
    /// Coefficients can be written in several partitions by different threads.
    partition_bits: u32,
    /// Whether the modes were too large, for other frames and for keyframes. Then all following ones do without parts.
    is_too_large: [bool; 2],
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
            estimates: (Probs::default(), mode_probs(false)),
            filter_level: 0,
            novelty: None,
            modes_limit: MODES_LIMIT,
            partition_bits: 0,
            is_too_large: [false; 2],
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
    pub fn encode(&mut self, kind: Kind, quantizer: u8, mut effort: Effort, threads: usize) -> Result<Option<Vec<u8>>> {
        let is_keyframe = kind == Kind::Key;
        // In small pictures that would save no time
        self.partition_bits = if effort.is_quick && self.rows >= 16 { 2 } else { 0 };
        effort.has_parts = !self.is_too_large[is_keyframe as usize];
        let Some(rows::Decision { mut picture, macroblocks, novelty }) = self.decide(is_keyframe, quantizer, effort, threads) else {
            return Ok(None);
        };
        self.macroblocks = macroblocks;
        for _ in 1..if is_keyframe { effort.key_passes } else { 1 } {
            // The probabilities of this frame fit better than the ones of the last keyframe
            let (probs, mode_probs) = self.best_probs(is_keyframe, threads);
            self.key_probs = (probs, mode_probs.for_estimates());
            if let Some(decision) = self.decide(is_keyframe, quantizer, effort, threads) {
                rows::Decision { picture, macroblocks: self.macroblocks, .. } = decision;
            }
        }
        let (level, probs) = join(
            threads,
            || self.choose_filter(&picture, is_keyframe, quantizer, effort.is_quick),
            || self.best_probs(is_keyframe, threads),
        );
        self.filter_level = level;
        let (y, uv) = picture.planes.split_at_mut(1);
        let ((), ((), data)) = join(
            threads,
            || self.filter::<16>(&mut y[0], is_keyframe),
            || {
                join(
                    threads - 1,
                    || uv.iter_mut().for_each(|plane| self.filter::<8>(plane, is_keyframe)),
                    || self.write(kind, quantizer, &probs, threads),
                )
            },
        );
        let Some(data) = data else {
            if !effort.has_parts {
                return Err(Error::Unsupported("picture is too large for one partition"));
            }
            self.is_too_large[is_keyframe as usize] = true;
            return self.encode(kind, quantizer, effort, threads);
        };
        self.novelty = (!is_keyframe).then_some(novelty);
        self.remember(is_keyframe, probs);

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

    /// Chooses modes and coefficients for all macroblocks. None if a keyframe would be better.
    fn decide(&self, is_keyframe: bool, quantizer: u8, effort: Effort, threads: usize) -> Option<rows::Decision> {
        let mut references: Vec<(u8, &Picture)> = Vec::new();
        if let (Some(all), false) = (&self.references, is_keyframe) {
            for (number, picture) in [(1, &all.last), (2, &all.golden), (3, &all.altref)].into_iter().take(effort.references) {
                let picture: &Picture = picture;
                if !references.iter().any(|(_, other)| std::ptr::eq(*other, picture)) {
                    references.push((number, picture));
                }
            }
        }
        let (probs, mode_probs) = if is_keyframe { &self.key_probs } else { &self.estimates };
        let quantizers = Quantizers { y_ac: quantizer as i32, y_dc: 0, y2_dc: 0, y2_ac: 0, uv_dc: 0, uv_ac: 0 };
        let factor = AC_QUANT[quantizer as usize] as i32;
        let step = factor as f64 / 2.0;
        let lambda = Lambda::new(factor, LAMBDA);
        let factors = Factors::for_segments(&quantizers, &Segmentation::default())[0];
        let quick = |factors| QuickFactors::new(factors, QUICK_ROUNDING[!is_keyframe as usize]);
        let frame = FrameSettings {
            source: &self.source,
            references,
            mode_probs: *mode_probs,
            probs,
            tokens: token_costs(probs),
            mvs: MvCosts::new(probs),
            factors,
            quick: effort.is_quick.then(|| [factors.y, factors.y2, factors.uv, factors.y].map(quick)),
            lambda,
            good_enough: lambda.cost((384.0 * step * step * effort.accepted_error) as u32, 0),
            quiet: lambda.rough_cost((256.0 * step * QUIET) as u32, 0),
            effort,
        };

        // With a lot of noise the prediction never helps, therefore only a sudden change counts
        let is_new = |novelty: f64| !is_keyframe && self.novelty.is_some_and(|before| novelty > 0.85_f64.max(before + 0.15));
        let size = Size { columns: self.columns, rows: self.rows };
        if effort.is_quick && !is_keyframe && is_new(estimate_novelty(&frame, &size, &self.macroblocks)) {
            return None;
        }
        Some(rows::decide(&frame, &size, &self.macroblocks, threads)).filter(|decision| !is_new(decision.novelty))
    }

    /// The level of the loop filter that comes closest to the source
    fn choose_filter(&self, picture: &Picture, is_keyframe: bool, quantizer: u8, is_quick: bool) -> u8 {
        // In large pictures some of the rows are enough
        let distance = (self.rows / if is_quick { 6 } else { 12 }).max(1);
        let is_tried = |row: usize| row % distance == distance / 2;
        let mut trial = Pixels::new(self.columns * 16, self.rows * 16);
        let mut error = |level: u8| {
            let mut sum = 0;
            for row in (0..self.rows).filter(|&row| is_tried(row)) {
                let width = self.columns * 16;
                // The filter also reads 4 rows of pixels above
                let area = width * (row * 16).saturating_sub(4)..width * (row * 16 + 16);
                trial.data[area.clone()].copy_from_slice(&picture.planes[0].data[area.clone()]);
                self.filter_row::<16>(&mut trial, row, level, is_keyframe);
                let lines = trial.data[area.clone()].chunks(width).zip(self.source.planes[0].data[area].chunks(width));
                sum += lines.map(|(a, b)| sse_row(a, b) as u64).sum::<u64>();
            }
            sum
        };
        let start = if is_keyframe { quantizer / 8 * 3 } else { self.filter_level };
        let mut best = (error(start), start);
        let mut step = match () {
            _ if is_keyframe => 8,
            _ if is_quick => 2,
            _ => 4,
        };
        while step > 0 {
            for level in [best.1.saturating_sub(step), (best.1 + step).min(63)] {
                if level != best.1 {
                    best = best.min((error(level), level));
                }
            }
            step /= 2;
        }
        best.1
    }

    /// Applies the loop filter to one plane, whose macroblocks have a size of N.
    fn filter<const N: usize>(&self, plane: &mut Pixels, is_keyframe: bool) {
        for row in 0..self.rows {
            self.filter_row::<N>(plane, row, self.filter_level, is_keyframe);
        }
    }

    fn filter_row<const N: usize>(&self, plane: &mut Pixels, row: usize, level: u8, is_keyframe: bool) {
        if level == 0 {
            return;
        }
        let header = FilterHeader { is_simple: false, level: level as i32, sharpness: 0 };
        let strength = |macroblock: &Macroblock| {
            let has_coefficients = macroblock.levels.ends != [0; 25];
            Strength::new(&header, &Segmentation::default(), &FILTER_DELTAS, &macroblock.modes, has_coefficients)
        };
        let macroblocks = &self.macroblocks[row * self.columns..][..self.columns];
        let strengths: Vec<Strength> = macroblocks.iter().map(strength).collect();
        filter_plane::<N>(plane, row, &strengths, &header, is_keyframe);
    }

    /// None if the modes are too large.
    fn write(&self, kind: Kind, quantizer: u8, (probs, mode_probs): &(Probs, ModeProbs), threads: usize) -> Option<Vec<u8>> {
        let is_keyframe = kind == Kind::Key;
        let old_probs = if is_keyframe { &Probs::default() } else { &self.probs };
        let settings = HeaderSettings {
            quantizer,
            filter_level: self.filter_level,
            partition_bits: self.partition_bits,
            is_golden: kind == Kind::Golden,
            filter_deltas: FILTER_DELTAS,
        };
        let bits = write_header(&settings, mode_probs, old_probs, probs);
        let mut first = Writer { bits, probs };
        self.write_all_modes(&mut first, mode_probs);
        let first = first.bits.finish();
        if first.len() >= self.modes_limit {
            return None;
        }
        let partitions = self.for_partitions(threads, |index| {
            let mut writer = Writer { bits: super::bits::BoolWriter::new(), probs };
            self.write_coefficients(&mut writer, index);
            writer.bits.finish()
        });

        let is_shown = 1;
        let tag = !is_keyframe as u32 | is_shown << 4 | (first.len() as u32) << 5;
        let mut data = Vec::with_capacity(20 + first.len() + partitions.iter().map(Vec::len).sum::<usize>());
        data.extend(&tag.to_le_bytes()[..3]);
        if is_keyframe {
            data.extend([0x9d, 0x01, 0x2a]);
            data.extend((self.width as u16).to_le_bytes());
            data.extend((self.height as u16).to_le_bytes());
        }
        data.extend(first);
        // The size of the last one is known from the size of the frame
        for partition in &partitions[..partitions.len() - 1] {
            data.extend(&(partition.len() as u32).to_le_bytes()[..3]);
        }
        partitions.iter().for_each(|partition| data.extend(partition));
        Some(data)
    }

    /// Keeps the probabilities of a finished frame for the next ones.
    fn remember(&mut self, is_keyframe: bool, (probs, mode_probs): (Probs, ModeProbs)) {
        self.probs = probs;
        let estimates = (self.probs.clone(), mode_probs.for_estimates());
        if is_keyframe {
            // The next frame starts with them too
            self.estimates.0 = estimates.0.clone();
            self.key_probs = estimates;
        } else {
            self.estimates = estimates;
        }
    }

    /// The probabilities which make the current macroblocks smallest
    fn best_probs(&self, is_keyframe: bool, threads: usize) -> (Probs, ModeProbs) {
        let mut counter = Counter::default();
        let counters = self.for_partitions(threads, |index| {
            let mut counter = Counter::default();
            self.write_coefficients(&mut counter, index);
            counter
        });
        counters.iter().for_each(|other| counter.add_coeffs(other));
        let mode_probs = self.count_modes(is_keyframe);
        self.write_all_modes(&mut counter, &mode_probs);
        let default = Probs::default();
        (choose_probs(if is_keyframe { &default } else { &self.probs }, &counter, is_keyframe), mode_probs)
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

    /// Calls a function with the numbers of all partitions, with several threads if possible.
    fn for_partitions<T: Send>(&self, threads: usize, call: impl Fn(usize) -> T + Sync) -> Vec<T> {
        let count = 1 << self.partition_bits;
        if threads <= 1 || count == 1 {
            return (0..count).map(call).collect();
        }
        std::thread::scope(|scope| {
            let call = &call;
            let others: Vec<_> = (1..count).map(|index| scope.spawn(move || call(index))).collect();
            let first = call(0);
            std::iter::once(first).chain(others.into_iter().map(|other| other.join().expect("threads do not panic"))).collect()
        })
    }

    /// Only every row of macroblocks that belongs to the partition
    fn write_coefficients(&self, sink: &mut impl Sink, partition: usize) {
        let mut contexts = vec![Context::default(); self.columns];
        for (row, macroblocks) in self.macroblocks.chunks_exact(self.columns).enumerate() {
            let mut left = Context::default();
            let is_other = row % (1 << self.partition_bits) != partition;
            for (Macroblock { modes, levels }, above) in macroblocks.iter().zip(&mut contexts) {
                let has_y2 = modes.has_y2();
                if modes.is_skipped {
                    above.clear(has_y2);
                    left.clear(has_y2);
                    continue;
                }
                if is_other {
                    levels.update_contexts(above, &mut left, has_y2);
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

/// Does two things at the same time if there is more than one thread.
fn join<A: Send, B>(threads: usize, first: impl FnOnce() -> A + Send, second: impl FnOnce() -> B) -> (A, B) {
    if threads <= 1 {
        return (first(), second());
    }
    std::thread::scope(|scope| {
        let first = scope.spawn(first);
        let second = second();
        (first.join().expect("threads do not panic"), second)
    })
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
