//! Choice of the prediction from other pictures.

use super::cabac::{Estimate, BIT};
use super::coeffs::order;
use super::decide::{Candidate, Coder};
use super::headers::MAX_MERGE;
use super::metrics::{sad, satd, Source};
use super::quantize::Shape;
use super::reference::{interpolate, predict, Place};
use super::row::{Cu, Kind};
use super::syntax;
use crate::ctu::Part;
use crate::interpolate as filter;
use crate::motion::Area;
use crate::picture::Mv;
use crate::slice::SliceType;
use crate::work::Motion;

/// Largest distance of a block from the picture
const OUTSIDE: isize = 64;

/// Length of one coordinate of a vector in units of `Estimate`, without looking at the contexts
fn coordinate_length(value: i32) -> u32 {
    let size = value.unsigned_abs();
    match size {
        0 => BIT * 3 / 4,
        1 => BIT * 3,
        _ => (4 + 2 * (size / 2).ilog2() + 1) * BIT,
    }
}

fn vector_length(mv: Mv, base: Mv) -> u32 {
    coordinate_length(mv.x as i32 - base.x as i32) + coordinate_length(mv.y as i32 - base.y as i32)
}

/// Motion that was found for one list
#[derive(Clone, Copy)]
struct Found {
    cost: f32,
    mv: Mv,
    index: usize,
    bases: [Mv; 2],
}

impl Found {
    fn choice(&self) -> usize {
        (vector_length(self.mv, self.bases[1]) < vector_length(self.mv, self.bases[0])) as usize
    }

    fn difference(&self) -> Mv {
        let base = self.bases[self.choice()];
        Mv { x: self.mv.x.wrapping_sub(base.x), y: self.mv.y.wrapping_sub(base.y) }
    }
}

impl Coder<'_> {
    /// Tries the prediction from other pictures for a block, and replaces the best candidate if it is better.
    pub fn inter(&mut self, place: Place, skip_context: usize, best: &mut Candidate, other: &mut Candidate, prediction: &mut Candidate) {
        let area = Area { x: place.x, y: place.y, w: place.size, h: place.size };
        let log2 = place.size.ilog2() as u8;
        let original = self.task.original.at(0, place.x, place.y);
        let price = self.prices.bit_sad;

        // The merge candidates by their rough costs
        let mut merges: Vec<(f32, u8, Motion)> = Vec::with_capacity(MAX_MERGE);
        for index in 0..MAX_MERGE {
            let motion = self.task.rules.merge(|x, y| self.neighbour(place, x, y), area, 0, Part::Whole, index);
            if merges.iter().any(|entry| entry.2 == motion) {
                continue;
            }
            self.predict(place, 0, &motion, &mut prediction.planes[0]);
            let cost = satd(original, Source::new(&prediction.planes[0], place.size), place.size, place.size) as f32;
            merges.push((cost + price * ((index as u32 + 1).min(4) * BIT) as f32, index as u8, motion));
        }
        merges.sort_by(|a, b| a.0.total_cmp(&b.0));
        let limit = merges[0].0 * 1.3;
        let count = self.task.effort.merges;
        for &(_, index, motion) in merges.iter().take(count).filter(|entry| entry.0 <= limit) {
            let cu = Cu { log2, kind: Kind::Inter, merge: Some(index), motion, ..Cu::default() };
            self.try_motion(place, cu, skip_context, best, other, prediction);
        }
        if best.cu.kind == Kind::Skip && self.task.effort.early_skip && other.cu.kind == Kind::Inter && !other.cu.has_coeffs() {
            return;
        }

        // Search for motion
        let lists = if self.task.rules.header.kind == SliceType::B { 2 } else { 1 };
        let mut found = [None; 2];
        for list in 0..lists {
            for index in 0..self.task.rules.header.ref_count[list] {
                let result = self.search(place, area, list, index);
                if found[list].is_none_or(|other: Found| result.cost < other.cost) {
                    found[list] = Some(result);
                }
            }
        }
        let mut options = Vec::with_capacity(3);
        for (list, found) in found.iter().enumerate() {
            if let Some(found) = found {
                let mut cu = Cu { log2, kind: Kind::Inter, ..Cu::default() };
                self.use_vector(&mut cu, list, found);
                options.push((found.cost, cu));
            }
        }
        if let [Some(first), Some(second)] = found {
            let mut cu = Cu { log2, kind: Kind::Inter, ..Cu::default() };
            self.use_vector(&mut cu, 0, &first);
            self.use_vector(&mut cu, 1, &second);
            self.predict(place, 0, &cu.motion, &mut prediction.planes[0]);
            let error = satd(original, Source::new(&prediction.planes[0], place.size), place.size, place.size) as f32;
            let bits = [first, second].map(|found| vector_length(found.mv, found.bases[found.choice()])).iter().sum::<u32>() + 3 * BIT;
            options.push((error + price * bits as f32, cu));
        }
        options.sort_by(|a, b| a.0.total_cmp(&b.0));
        if let Some((cost, cu)) = options.first() {
            let is_merged = merges.iter().any(|entry| entry.2 == cu.motion);
            if !is_merged && *cost < merges[0].0 * 1.1 {
                self.try_motion(place, *cu, skip_context, best, other, prediction);
            }
        }
    }

    fn use_vector(&self, cu: &mut Cu, list: usize, found: &Found) {
        cu.motion.mv[list] = found.mv;
        cu.motion.index[list] = found.index as i8;
        cu.motion.picture[list] = self.task.rules.lists[list][found.index];
        cu.difference[list] = found.difference();
        cu.choice[list] = found.choice() as u8;
    }

    fn predict(&mut self, place: Place, component: usize, motion: &Motion, out: &mut [u16]) {
        let stride = if component == 0 { place.size } else { place.size / 2 };
        predict(self.task.references, component, place, motion, self.task.bit_depth, &mut self.scratch.buffers, out, stride);
    }

    /// Codes a block with a motion, and also without coefficients if it is merged.
    fn try_motion(&mut self, place: Place, cu: Cu, skip_context: usize, best: &mut Candidate, other: &mut Candidate, prediction: &mut Candidate) {
        for i in 0..3 {
            self.predict(place, i, &cu.motion, &mut prediction.planes[i]);
        }
        let errors = [0, 1, 2].map(|i| self.error(place, i, &prediction.planes[i]));
        if cu.merge.is_some() {
            let skip = Cu { kind: Kind::Skip, ..cu };
            let cost = errors.iter().sum::<f64>() + self.flags(&skip, skip_context) as f64 * self.prices.bit;
            if cost < best.cost {
                best.cu = skip;
                best.cost = cost;
                best.planes.clone_from(&prediction.planes);
            }
        }
        for is_split in [false, true] {
            if is_split && (place.size == 64 || !self.task.effort.split_transform || other.cu.coded[0] == 0) {
                break;
            }
            other.cu = Cu { is_split: is_split || place.size == 64, ..cu };
            let mut cost = 0.0;
            let mut bits = 0;
            for i in 0..3 {
                other.planes[i].copy_from_slice(&prediction.planes[i]);
                bits += self.inter_residual(place, i, other);
                cost += if other.cu.coded[i] != 0 { self.error(place, i, &other.planes[i]) } else { errors[i] };
            }
            if cu.merge.is_some() && !other.cu.has_coeffs() {
                break;
            }
            if !other.cu.has_coeffs() {
                other.cu.is_split = false;
            }
            other.cost = cost + (bits + self.flags(&other.cu, skip_context)) as f64 * self.prices.bit;
            if other.cost < best.cost {
                best.cu = other.cu;
                best.cost = other.cost;
                best.planes.clone_from(&other.planes);
                best.coeffs.clone_from(&other.coeffs);
            }
            if !other.cu.has_coeffs() {
                break;
            }
        }
    }

    /// Codes a component of a block, the prediction is already there. Returns the length of the coefficients.
    fn inter_residual(&mut self, place: Place, component: usize, out: &mut Candidate) -> u32 {
        let is_chroma = component > 0;
        let shift = is_chroma as usize;
        let stride = place.size >> shift;
        let is_split = out.cu.is_split && !(is_chroma && out.cu.has_one_chroma());
        let size = stride >> is_split as usize;
        let log2 = size.ilog2() as usize;
        let shape = Shape { log2, is_chroma, order: order(None, log2, is_chroma) };
        let mut bits = 0;
        for i in 0..if is_split { 4 } else { 1 } {
            let (dx, dy) = ((i & 1) * size, (i >> 1) * size);
            let samples = &mut out.planes[component][dy * stride + dx..];
            let levels = &mut out.coeffs[component][i * size * size..];
            let (x, y) = (place.x + (dx << shift), place.y + (dy << shift));
            let (is_coded, length) = self.residual(component, x, y, shape, false, samples, stride, levels);
            out.cu.coded[component] |= (is_coded as u8) << i;
            bits += length;
        }
        bits
    }

    /// Searches the best vector for one reference picture.
    fn search(&mut self, place: Place, area: Area, list: usize, index: usize) -> Found {
        let task = self.task;
        let size = place.size;
        let picture = task.rules.lists[list][index];
        let reference = &task.references[picture as usize];
        let bases = [0, 1].map(|choice| task.rules.predict_mv(|x, y| self.neighbour(place, x, y), area, list, picture, choice));
        let original = task.original.at(0, place.x, place.y);
        let price = self.prices.bit_sad;
        let vector_cost = |mv: Mv| price * bases.map(|base| vector_length(mv, base)).into_iter().min().unwrap_or(0) as f32;
        let depth = 6 - size.ilog2() as usize;

        // Whole positions
        let limit = |value: isize, start: usize, length: usize| value.clamp(-(start as isize) - OUTSIDE, (length - start) as isize);
        let clamp = |x: isize, y: isize| (limit(x, place.x, task.original.width), limit(y, place.y, task.original.height));
        let measure = |x: isize, y: isize| {
            let samples = reference.luma(place.x as isize + x, place.y as isize + y, size, size);
            sad(original, samples, size, size) as f32 + vector_cost(Mv { x: (x * 4) as i16, y: (y * 4) as i16 })
        };
        let mut best = (f32::MAX, 0, 0);
        let test = |best: &mut (f32, isize, isize), x: isize, y: isize| {
            let (x, y) = clamp(x, y);
            let cost = measure(x, y);
            let is_better = cost < best.0;
            if is_better {
                *best = (cost, x, y);
            }
            is_better
        };
        let larger = self.scratch.vectors[depth][list][index];
        let mut starts = [bases[0], bases[1], Mv::default(), larger, Mv::default(), Mv::default()];
        for (start, (x, y)) in starts[4..].iter_mut().zip([(-1, 0), (0, -1)]) {
            if let Some(motion) = self.neighbour(place, place.x as isize + x, place.y as isize + y) {
                if motion.is_used(list) && motion.picture[list] == picture {
                    *start = motion.mv[list];
                }
            }
        }
        for (i, start) in starts.iter().enumerate() {
            if !starts[..i].contains(start) {
                test(&mut best, (start.x as isize + 2) >> 2, (start.y as isize + 2) >> 2);
            }
        }
        // Large distances around the best start
        let mut step = task.effort.range;
        while step >= 4 {
            let (_, x, y) = best;
            for (dx, dy) in [(-1, 0), (1, 0), (0, -1), (0, 1), (-1, -1), (1, -1), (-1, 1), (1, 1)] {
                test(&mut best, x + dx * step, y + dy * step);
            }
            step /= 2;
        }
        for _ in 0..task.effort.steps {
            let (_, x, y) = best;
            let mut is_better = false;
            for (dx, dy) in [(-2, 0), (-1, 2), (1, 2), (2, 0), (1, -2), (-1, -2)] {
                is_better |= test(&mut best, x + dx, y + dy);
            }
            if !is_better {
                break;
            }
        }
        let (_, x, y) = best;
        for (dx, dy) in [(-1, 0), (1, 0), (0, -1), (0, 1), (-1, -1), (1, -1), (-1, 1), (1, 1)] {
            test(&mut best, x + dx, y + dy);
        }

        // Positions between the samples
        let mut samples = std::mem::take(&mut self.scratch.samples);
        let buffers = &mut self.scratch.buffers;
        let mut measure = |mv: Mv| {
            let block = if mv.x & 3 == 0 && mv.y & 3 == 0 {
                reference.luma(place.x as isize + (mv.x as isize >> 2), place.y as isize + (mv.y as isize >> 2), size, size)
            } else {
                interpolate(reference, 0, place, mv, task.bit_depth, &mut buffers.middle, &mut buffers.parts[0]);
                filter::store(&mut samples[0], size, &buffers.parts[0], size, size, task.bit_depth);
                Source::new(&samples[0], size)
            };
            satd(original, block, size, size) as f32 + vector_cost(mv)
        };
        let mut mv = Mv { x: (best.1 * 4) as i16, y: (best.2 * 4) as i16 };
        let mut cost = measure(mv);
        for step in [2, 1] {
            let center = mv;
            let mut costs = [0f32; 4];
            for (own, (dx, dy)) in costs.iter_mut().zip([(-step, 0), (step, 0), (0, -step), (0, step)]) {
                let next = Mv { x: center.x + dx, y: center.y + dy };
                *own = measure(next);
                if *own < cost {
                    (cost, mv) = (*own, next);
                }
            }
            // The corner between the two better sides
            let dx = if costs[0] < costs[1] { -step } else { step };
            let dy = if costs[2] < costs[3] { -step } else { step };
            let next = Mv { x: center.x + dx, y: center.y + dy };
            let own = measure(next);
            if own < cost {
                (cost, mv) = (own, next);
            }
        }
        self.scratch.samples = samples;
        self.scratch.vectors[depth][list][index] = mv;
        let mut estimate = Estimate::new(&self.contexts);
        syntax::reference(&mut estimate, index, task.rules.header.ref_count[list]);
        Found { cost: cost + price * estimate.bits as f32, mv, index, bases }
    }
}
