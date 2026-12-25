//! Choice of the intra prediction.

use super::cabac::{length, BIT};
use super::coeffs::order;
use super::decide::{Candidate, Coder};
use super::metrics::{satd, Source};
use super::quantize::Shape;
use super::reference::Place;
use super::row::{Cu, Kind};
use crate::contexts as ctx;
use crate::intra::{self as predict, Border};
use crate::work::INTRA;

/// The samples around a block, and the same after smoothing
struct Borders {
    plain: Border,
    smooth: Border,
}

/// Predicts a block. `out` has no gaps between the lines.
fn predict(borders: &Borders, mode: u8, log2: usize, is_chroma: bool, bit_depth: u32, out: &mut [u16]) {
    let size = 1usize << log2;
    let distance = (mode as i32 - 26).abs().min((mode as i32 - 10).abs());
    let is_smooth = !is_chroma && mode != 1 && distance > [99, 7, 1, 0][log2 - 2];
    let border = if is_smooth { &borders.smooth } else { &borders.plain };
    let has_edge = !is_chroma && size < 32;
    match mode {
        0 => predict::planar(out, size, border, log2 as u32),
        1 => predict::dc(out, size, border, log2 as u32, has_edge),
        _ => predict::angular(out, size, border, size, mode as usize, has_edge, bit_depth),
    }
}

/// The three modes that need the fewest bits, in their order
fn likely_modes(left: u8, above: u8) -> [u8; 3] {
    if left != above {
        let third = if left != 0 && above != 0 {
            0
        } else if left != 1 && above != 1 {
            1
        } else {
            26
        };
        [left, above, third]
    } else if left < 2 {
        [0, 1, 26]
    } else {
        [left, 2 + (left + 29) % 32, 2 + (left - 2 + 1) % 32]
    }
}

/// How a mode is written, see `Cu::codes`
fn code(mode: u8, likely: [u8; 3]) -> u8 {
    match likely.iter().position(|&other| other == mode) {
        Some(index) => index as u8,
        None => 3 + mode - likely.iter().filter(|&&other| other < mode).count() as u8,
    }
}

impl Coder<'_> {
    /// A rough test before the intra prediction is tried in a picture with motion.
    pub fn is_intra_useful(&mut self, best: &Candidate) -> bool {
        if best.cost == f64::MAX {
            return true;
        }
        if !best.cu.has_coeffs() {
            return false;
        }
        true
    }

    /// Collects the samples around a block. The position is in luma samples, `y` relative to the row.
    fn borders(&self, component: usize, x: usize, y: usize, log2: usize, is_smooth: bool) -> Borders {
        let size = 1usize << log2;
        let shift = (component > 0) as usize;
        let luma = size << shift;
        let stride = self.row.stride[component];
        let plane = &self.row.planes[component];
        let (left, top) = (x as isize - 1, y as isize - 1);
        let has_left = x > 0;
        let has_top = y > 0 || self.top > 0;
        let end = self.task.original.height - self.top;
        let below = if has_left && self.is_available(x, y, left, (y + luma) as isize) { size.min((end - y - luma) >> shift) } else { 0 };
        let right = if has_top && self.is_available(x, y, (x + luma) as isize, top) { size.min((self.row.width - x - luma) >> shift) } else { 0 };
        let mut border = [0; 129];
        let corner = 2 * size;
        // Index of the first sample of the block, there is one line more at the beginning
        let start = ((y >> shift) + 1) * stride + (x >> shift);
        if has_left {
            let lines = size + below;
            for (i, sample) in border[corner - lines..corner].iter_mut().rev().enumerate() {
                *sample = plane[start + i * stride - 1];
            }
            let value = border[corner - lines];
            border[..corner - lines].fill(value);
        }
        if has_top {
            let columns = size + right;
            border[corner + 1..][..columns].copy_from_slice(&plane[start - stride..][..columns]);
            let value = border[corner + columns];
            border[corner + 1 + columns..=2 * corner].fill(value);
        }
        match (has_left, has_top) {
            (true, true) => border[corner] = plane[start - stride - 1],
            (true, false) => {
                let value = border[corner - 1];
                border[corner..=2 * corner].fill(value);
            }
            (false, true) => {
                let value = border[corner + 1];
                border[..=corner].fill(value);
            }
            (false, false) => border[..=2 * corner].fill(1 << (self.task.bit_depth - 1)),
        }
        let mut smooth = border;
        if is_smooth {
            predict::smooth(&mut smooth, size, component == 0 && size == 32, self.task.bit_depth);
        }
        Borders { plain: border, smooth }
    }

    fn mode_at(&self, x: usize, y: usize, other_x: isize, other_y: isize) -> u8 {
        // Modes of the row above are not used.
        if other_y < 0 || !self.is_available(x, y, other_x, other_y) {
            return 1;
        }
        let unit = self.row.unit(other_x as usize, other_y);
        if self.row.info[unit] & INTRA != 0 { self.row.modes[unit] } else { 1 }
    }

    /// Tries the intra prediction for a block, and replaces the best candidate if it is better.
    pub fn intra(&mut self, place: Place, skip_context: usize, best: &mut Candidate, other: &mut Candidate) {
        let log2 = place.size.ilog2() as usize;
        for is_split in [false, true] {
            if is_split && (log2 > 3 || !self.task.effort.small_intra) {
                break;
            }
            other.cu = Cu { log2: log2 as u8, kind: Kind::Intra, is_split, ..Cu::default() };
            let mut cost = 0.0;
            let part = place.size >> is_split as usize;
            let limit = if self.task.is_inter() && !is_split { best.error * super::knob("il", 1000.0) as f32 } else { f32::MAX };
            if is_split && self.task.is_inter() && (super::knob("isi", 1.0) == 0.0 || best.cu.kind != Kind::Intra && super::knob("isi", 1.0) == 0.5) {
                break;
            }
            let mut is_hopeless = false;
            for i in 0..if is_split { 4 } else { 1 } {
                let Some(part_cost) = self.intra_luma(place, i, part, other, limit) else {
                    is_hopeless = true;
                    break;
                };
                cost += part_cost;
            }
            if is_hopeless {
                break;
            }
            if cost >= best.cost {
                continue;
            }
            cost += self.intra_chroma(place, other) + self.flags(&other.cu, skip_context) as f64 * self.prices.bit;
            other.is_luma_finished = is_split;
            other.cost = cost;
            if other.cost < best.cost {
                std::mem::swap(best, other);
            }
        }
    }

    /// Chooses the mode of one part and codes its luma samples. Returns the costs without the flags, or nothing
    /// if the rough costs of all modes are above the limit.
    fn intra_luma(&mut self, place: Place, index: usize, size: usize, out: &mut Candidate, limit: f32) -> Option<f64> {
        let (dx, dy) = ((index & 1) * size, (index >> 1) * size);
        let (x, y) = (place.x + dx, place.y - self.top + dy);
        let log2 = size.ilog2() as usize;
        let bit_depth = self.task.bit_depth;
        let borders = self.borders(0, x, y, log2, log2 > 2);
        let likely = likely_modes(self.mode_at(x, y, x as isize - 1, y as isize), self.mode_at(x, y, x as isize, y as isize - 1));
        let flag = [false, true].map(|value| length(&self.contexts, ctx::PREV_INTRA, value));
        let mode_length = |mode: u8| match code(mode, likely) {
            0 => flag[1] + BIT,
            1 | 2 => flag[1] + 2 * BIT,
            _ => flag[0] + 5 * BIT,
        };

        // First a rough estimate for many modes
        let task = self.task;
        let original = task.original.at(0, x, self.top + y);
        let mut samples = std::mem::take(&mut self.scratch.samples);
        let price = self.prices.bit_sad;
        let mut ranking = Ranking::default();
        let mut test = |ranking: &mut Ranking, mode: u8| {
            if !ranking.is_new(mode) {
                return;
            }
            predict(&borders, mode, log2, false, bit_depth, &mut samples[0]);
            let cost = satd(original, Source::new(&samples[0], size), size, size) as f32 + price * mode_length(mode) as f32;
            ranking.add(cost, mode);
        };
        for mode in [0, 1].into_iter().chain(likely).chain((2..=34).step_by(4)) {
            test(&mut ranking, mode);
        }
        for step in [2, 1] {
            if let Some(mode) = ranking.modes().iter().map(|entry| entry.1).find(|&mode| mode > 1) {
                test(&mut ranking, (mode - step).max(2));
                test(&mut ranking, (mode + step).min(34));
            }
        }

        if ranking.modes()[0].0 > limit {
            self.scratch.samples = samples;
            return None;
        }
        // Then really code the best ones
        let is_dst = log2 == 2;
        let count = task.effort.intra_modes;
        let limit = ranking.modes()[0].0 * 1.25;
        let mut best = (f64::MAX, 0, 0.0);
        let mut is_best_coded = false;
        let first = index * size * size;
        let mut levels = std::mem::take(&mut self.scratch.levels);
        for &(_, mode) in ranking.modes().iter().take(count).filter(|entry| entry.0 <= limit) {
            predict(&borders, mode, log2, false, bit_depth, &mut samples[0]);
            let shape = Shape { log2, is_chroma: false, order: order(Some(mode), log2, false) };
            let (own, is_coded) = self.residual(0, x, self.top + y, shape, is_dst, Source::new(&samples[0], size), &mut levels);
            let cost = own + mode_length(mode) as f64 * self.prices.bit;
            if cost < best.0 {
                best = (cost, mode, own);
                is_best_coded = is_coded;
                samples.swap(0, 1);
                if is_coded {
                    out.coeffs[0][first..first + size * size].copy_from_slice(&levels[..size * size]);
                }
            }
        }
        self.scratch.levels = levels;
        out.cu.coded[0] |= (is_best_coded as u8) << index;
        out.cu.modes[index] = best.1;
        out.cu.codes[index] = code(best.1, likely);
        if size < place.size && is_best_coded {
            let shape = Shape { log2, is_chroma: false, order: order(Some(best.1), log2, false) };
            self.restore(&out.coeffs[0][first..], shape, is_dst, &mut samples[1], size);
        }
        let lines = samples[1].chunks_exact(size).take(size);
        for (to, from) in out.planes[0][dy * place.size..].chunks_mut(place.size).zip(lines.clone()) {
            to[dx..dx + size].copy_from_slice(from);
        }
        if size < place.size {
            // The next part is predicted from this one.
            let stride = self.row.stride[0];
            for (to, from) in self.row.planes[0][(y + 1) * stride..].chunks_mut(stride).zip(lines) {
                to[x..x + size].copy_from_slice(from);
            }
            for line in 0..size / 4 {
                let unit = self.row.unit(x, (y + 4 * line) as isize);
                self.row.modes[unit..unit + size / 4].fill(best.1);
                self.row.info[unit..unit + size / 4].fill(INTRA);
            }
        }
        self.scratch.samples = samples;
        Some(best.2)
    }

    /// Chooses the mode for chroma and codes both components. Returns the costs without the flags.
    fn intra_chroma(&mut self, place: Place, out: &mut Candidate) -> f64 {
        let size = place.size / 2;
        let log2 = size.ilog2() as usize;
        let (x, y) = (place.x, place.y - self.top);
        let bit_depth = self.task.bit_depth;
        let borders = [1, 2].map(|component| self.borders(component, x, y, log2, false));
        let task = self.task;
        let luma = out.cu.modes[0];
        let modes = [0, 26, 10, 1, luma];
        let mut samples = std::mem::take(&mut self.scratch.samples);
        let mut best = (f32::MAX, 0, 0);
        for code in [4, 0, 1, 2, 3] {
            let mode = if code < 4 && modes[code] == luma { 34 } else { modes[code] };
            let bits = length(&self.contexts, ctx::CHROMA_MODE, code < 4) + if code < 4 { 2 * BIT } else { 0 };
            let mut cost = self.prices.bit_sad * bits as f32;
            for i in 0..2 {
                predict(&borders[i], mode, log2, true, bit_depth, &mut samples[0]);
                cost += satd(task.original.at(i + 1, x, place.y), Source::new(&samples[0], size), size, size) as f32;
            }
            if cost < best.0 {
                best = (cost, mode, code as u8);
            }
        }
        self.scratch.samples = samples;
        (out.cu.chroma_mode, out.cu.chroma_code) = (best.1, best.2);
        let mut cost = 0.0;
        for i in 0..2 {
            predict(&borders[i], best.1, log2, true, bit_depth, &mut out.planes[i + 1]);
            let shape = Shape { log2, is_chroma: true, order: order(Some(best.1), log2, true) };
            let samples = Source::new(&out.planes[i + 1], size);
            let (part, is_coded) = self.residual(i + 1, x, place.y, shape, false, samples, &mut out.coeffs[i + 1]);
            out.cu.coded[i + 1] = is_coded as u8;
            cost += part * self.prices.chroma_weight;
        }
        cost
    }
}

/// Modes that were tested, the best one first
struct Ranking {
    list: [(f32, u8); 35],
    count: usize,
    is_tested: [bool; 35],
}

impl Default for Ranking {
    fn default() -> Self {
        Ranking { list: [(f32::MAX, 0); 35], count: 0, is_tested: [false; 35] }
    }
}

impl Ranking {
    fn is_new(&mut self, mode: u8) -> bool {
        !std::mem::replace(&mut self.is_tested[mode as usize], true)
    }

    fn add(&mut self, cost: f32, mode: u8) {
        let place = self.modes().iter().position(|entry| entry.0 > cost).unwrap_or(self.count);
        self.list.copy_within(place..self.count, place + 1);
        self.list[place] = (cost, mode);
        self.count += 1;
    }

    fn modes(&self) -> &[(f32, u8)] {
        &self.list[..self.count]
    }
}
