//! Finds the best mode for a block.

use super::metrics::sse;
use super::metrics::Block;
use super::motion::Found;
use super::quantize::Rd;
use super::search::{references, Place, Search, Tried};
use super::syntax::Leaf;
use crate::block::*;
use crate::header::SWITCHABLE;
use crate::mvpred::BestMvs;
use crate::probs::ReferenceMode;

/// A mode with its rough cost, in units of absolute differences after a transform
pub struct Candidate {
    pub leaf: Leaf,
    pub cost: f32,
}

/// The best candidates, sorted by cost
pub struct Candidates {
    list: Vec<Candidate>,
    max: usize,
}

impl Candidates {
    pub fn new(max: usize) -> Self {
        Candidates { list: Vec::with_capacity(max + 1), max }
    }

    pub fn add(&mut self, leaf: &Leaf, cost: f32) {
        let index = self.list.partition_point(|other| other.cost <= cost);
        if index < self.max {
            self.list.insert(index, Candidate { leaf: leaf.clone(), cost });
            self.list.truncate(self.max);
        }
    }

    pub fn best_cost(&self) -> f32 {
        self.list.first().map_or(f32::INFINITY, |candidate| candidate.cost)
    }

    pub fn is_full(&self) -> bool {
        self.list.len() == self.max
    }

    pub fn worst_cost(&self) -> f32 {
        self.list.last().map_or(f32::INFINITY, |candidate| candidate.cost)
    }

    #[allow(clippy::should_implement_trait)]
    pub fn into_iter(self) -> impl Iterator<Item = Candidate> {
        self.list.into_iter()
    }
}

/// What is known about one reference for a block
#[derive(Clone, Copy, Default)]
struct ReferenceMotion {
    near: BestMvs,
    context: u8,
    found: Option<Found>,
    new: Option<Mv>,
}

impl Search<'_, '_> {
    /// For blocks from 8x8. The cost can be infinite if it would be more than `limit`.
    pub fn search_block(&mut self, at: Position, limit: f32) -> Tried {
        let around = self.around(at);
        let mut best = Tried { leaf: Leaf::default(), levels: Vec::new(), cost: f32::INFINITY };
        let mut inter_cost = f32::INFINITY;
        if !self.tile.frame.header.is_intra {
            let candidates = self.inter_candidates(at, &around);
            inter_cost = candidates.best_cost();
            let all_sizes = (0..=MAX_TX[at.size]).rev().take(self.shared.effort.transforms);
            let mut estimated: Option<(f32, Leaf, u8)> = None;
            for mut candidate in candidates.into_iter() {
                if candidate.cost > inter_cost * self.shared.effort.max_rough_cost {
                    break;
                }
                self.choose_filter(at, &mut candidate, &around);
                if self.shared.effort.is_thorough {
                    let tried = self.try_inter(at, candidate.leaf, &around, limit.min(best.cost), all_sizes.clone());
                    if tried.cost < best.cost {
                        best = tried;
                    }
                    continue;
                }
                let max = estimated.as_ref().map_or(f32::INFINITY, |estimated| estimated.0);
                if let Some((cost, tx)) = self.estimate_inter(at, &mut candidate.leaf, &around, max) {
                    estimated = Some((cost, candidate.leaf, tx));
                }
            }
            if let Some((_, leaf, tx)) = estimated {
                best = self.try_inter(at, leaf, &around, limit, std::iter::once(tx));
            }
        }
        self.search_intra(at, &around, inter_cost, limit, &mut best);
        best
    }

    fn inter_candidates(&mut self, at: Position, around: &[Option<ModeInfo>; 2]) -> Candidates {
        let frame = self.tile.frame;
        let shared = self.shared;
        let lambda = shared.lambda_satd;
        let mut candidates = Candidates::new(shared.effort.inter_modes);
        let mut motions = [ReferenceMotion::default(); 4];
        // For new vectors, and the size of the mode
        let mut nears = Vec::new();
        let default_filter = if frame.header.filter == SWITCHABLE { 0 } else { frame.header.filter };
        let level = 3 - WIDTH_8[at.size].max(HEIGHT_8[at.size]).ilog2() as usize;
        let is_square = WIDTH_8[at.size] == HEIGHT_8[at.size];
        let parent = if is_square { level.checked_sub(1) } else { Some(level) };
        let is_similar = parent.map_or([true; 4], |parent| self.levels[parent].is_similar);
        let range = shared.effort.motion_range >> if parent.is_some() { shared.effort.range_shift } else { 0 };
        for reference in 1..=3i8 {
            if frame.references[reference as usize - 1].is_none() || !shared.uses_reference[reference as usize - 1]
                || !is_similar[reference as usize]
            {
                continue;
            }
            let found = self.tile.find_mvs(at, reference, None);
            let near = self.tile.best_mvs(at, &found);
            let context = found.mode_context;
            let block = ModeInfo {
                references: [reference, 0],
                size: at.size as u8,
                filter: default_filter,
                ..Default::default()
            };
            let mut leaf = Leaf {
                row: at.row,
                col: at.col,
                block,
                mode_context: context as u8,
                best: [near.nearest, Mv::default()],
                ..Default::default()
            };
            let base = self.size(|syntax, cost| syntax.references(cost, &block, references(around)));
            let mode_size = |mode| self.size(|syntax, cost| syntax.inter_mode(cost, context, mode)) + base;
            let sizes = [NEAREST, NEAR, ZERO, NEW].map(mode_size);
            let list = [(NEAREST, near.nearest), (NEAR, near.near), (ZERO, Mv::default())];
            for (i, &(mode, mv)) in list.iter().enumerate() {
                let is_known = |(j, other): (usize, &(u8, Mv))| other.1 == mv && (sizes[j], j) < (sizes[i], i);
                if list.iter().enumerate().any(is_known) {
                    continue;
                }
                leaf.block.mode = mode;
                leaf.block.mvs[0] = [mv; 4];
                let cost = self.prediction_cost(at, &leaf.block) + sizes[i] as f32 * lambda;
                candidates.add(&leaf, cost);
            }
            nears.push((leaf.clone(), sizes[3]));
            let mut starts = vec![near.nearest, near.near, Mv::default()];
            starts.extend(self.levels[..=level].iter().filter_map(|level| level.vectors[reference as usize]));
            motions[reference as usize] = ReferenceMotion {
                near,
                context: context as u8,
                found: self.find_motion(at, reference, near.nearest, &starts, range),
                new: None,
            };
        }
        // The fraction is only searched for the most similar references.
        let costs = motions.iter().flat_map(|motion| motion.found).map(|found| found.cost);
        let min = costs.fold(f32::INFINITY, f32::min);
        let max = min * shared.effort.max_reference_cost;
        if is_square {
            let max = min * shared.effort.max_similar_cost;
            self.levels[level].is_similar = motions.map(|motion| motion.found.is_some_and(|found| found.cost <= max));
        }
        for (mut leaf, mode_size) in nears {
            let reference = leaf.block.references[0];
            let motion = &mut motions[reference as usize];
            let Some(found) = motion.found else { continue };
            motion.new = Some(found.mv);
            if found.cost <= max {
                let (mv, cost) = self.refine_motion(at, reference, motion.near.nearest, found);
                motion.new = Some(mv);
                let BestMvs { nearest, near } = motion.near;
                if ![nearest, near, Mv::default()].contains(&mv) {
                    leaf.block.mode = NEW;
                    leaf.block.mvs[0] = [mv; 4];
                    candidates.add(&leaf, cost + mode_size as f32 * lambda);
                }
            }
            if is_square {
                self.levels[level].vectors[reference as usize] = motion.new;
            }
        }
        if frame.reference_mode == ReferenceMode::Select {
            self.compound_candidates(at, around, &motions, default_filter, &mut candidates);
        }
        candidates
    }

    fn compound_candidates(
        &mut self,
        at: Position,
        around: &[Option<ModeInfo>; 2],
        motions: &[ReferenceMotion; 4],
        filter: u8,
        candidates: &mut Candidates,
    ) {
        let frame = self.tile.frame;
        let lambda = self.shared.lambda_satd;
        let fixed_index = frame.header.sign_bias[frame.compound.fixed as usize] as usize;
        for variable in frame.compound.variable {
            let mut pair = [variable; 2];
            pair[fixed_index] = frame.compound.fixed;
            let [first, second] = pair.map(|reference| motions[reference as usize]);
            let (Some(first_new), Some(second_new)) = (first.new, second.new) else { continue };
            let block = ModeInfo { references: pair, size: at.size as u8, filter, ..Default::default() };
            let mut leaf = Leaf {
                row: at.row,
                col: at.col,
                block,
                mode_context: first.context,
                best: [first.near.nearest, second.near.nearest],
                ..Default::default()
            };
            let base = self.size(|syntax, cost| syntax.references(cost, &block, references(around)));
            let list = [
                (NEAREST, [first.near.nearest, second.near.nearest]),
                (NEAR, [first.near.near, second.near.near]),
                (NEW, [first_new, second_new]),
                (ZERO, Default::default()),
            ];
            for (i, &(mode, mvs)) in list.iter().enumerate() {
                if list[..i].iter().any(|other| other.1 == mvs) {
                    continue;
                }
                leaf.block.mode = mode;
                leaf.block.mvs = mvs.map(|mv| [mv; 4]);
                let mut size = base + self.size(|syntax, cost| syntax.inter_mode(cost, first.context as usize, mode));
                if mode == NEW {
                    size += self.size(|syntax, cost| {
                        syntax.mv(cost, mvs[0], leaf.best[0]);
                        syntax.mv(cost, mvs[1], leaf.best[1]);
                    });
                }
                let cost = self.prediction_cost(at, &leaf.block) + size as f32 * lambda;
                candidates.add(&leaf, cost);
            }
        }
    }

    fn choose_filter(&mut self, at: Position, candidate: &mut Candidate, around: &[Option<ModeInfo>; 2]) {
        let block = &mut candidate.leaf.block;
        let is_whole = block.mvs.iter().all(|mvs| (mvs[0].row | mvs[0].col) & 7 == 0);
        if self.tile.frame.header.filter != SWITCHABLE || is_whole {
            return;
        }
        let mut best = (f32::INFINITY, 0);
        for filter in 0..3 {
            block.filter = filter;
            let size = self.size(|syntax, cost| syntax.filter(cost, filter, references(around)));
            let cost = self.prediction_cost(at, block) + size as f32 * self.shared.lambda_satd;
            if cost < best.0 {
                best = (cost, filter);
            }
        }
        block.filter = best.1;
    }

    /// Finds the best size of the transform and the cost without the colors, if it is less than `limit`.
    fn estimate_inter(
        &mut self,
        at: Position,
        leaf: &mut Leaf,
        around: &[Option<ModeInfo>; 2],
        limit: f32,
    ) -> Option<(f32, u8)> {
        let around = references(around);
        let lambda = self.shared.lambda;
        leaf.block.is_skipped = true;
        let mode_size = self.size(|syntax, cost| syntax.block(cost, leaf, around));
        self.tile.predict_inter(at, &leaf.block, 0).ok()?;
        let mut best = None;
        let mut max = limit;
        for tx in (0..=MAX_TX[at.size]).rev().take(self.shared.effort.transforms) {
            leaf.block.tx = tx;
            let layout = self.layout(at, &leaf.block, 0);
            let rate = mode_size + self.size(|syntax, cost| syntax.tx(cost, &leaf.block, around));
            let mut rd = Rd { rate, error: 0.0 };
            for (x, y) in layout.transforms() {
                rd.add(self.estimate(at, &leaf.block, &layout, Place { plane: 0, x, y }));
                if rd.cost(lambda) >= max {
                    break;
                }
            }
            if rd.cost(lambda) >= max {
                break;
            }
            max = rd.cost(lambda);
            best = Some((max, tx));
        }
        best
    }

    /// Codes a block with inter prediction completely, and selects one of the transforms.
    fn try_inter(
        &mut self,
        at: Position,
        mut leaf: Leaf,
        around: &[Option<ModeInfo>; 2],
        limit: f32,
        transforms: impl Iterator<Item = u8>,
    ) -> Tried {
        let failed = Tried { leaf: Leaf::default(), levels: Vec::new(), cost: f32::INFINITY };
        let lambda = self.shared.lambda;
        let around = references(around);
        let max_tx = MAX_TX[at.size];
        leaf.block.is_skipped = true;
        leaf.block.tx = max_tx;
        let mode_size = self.size(|syntax, cost| syntax.block(cost, &leaf, around));
        let mut errors = [0.0; 3];
        for (plane, error) in errors.iter_mut().enumerate() {
            if self.tile.predict_inter(at, &leaf.block, plane).is_err() {
                return failed;
            }
            *error = self.prediction_error(at, plane);
        }
        let skipped = Rd { rate: mode_size, error: errors.iter().sum() };
        let mut best = Tried { leaf: leaf.clone(), levels: Vec::new(), cost: skipped.cost(lambda) };
        if skipped.error <= self.shared.negligible_error * (WIDTH_8[at.size] * HEIGHT_8[at.size]) as f32 {
            return best;
        }

        let skip_size = |is_skipped| self.size(|syntax, cost| syntax.skip(cost, is_skipped, around));
        let base = mode_size - skip_size(true) + skip_size(false);
        leaf.block.is_skipped = false;
        let mut luma = (f32::INFINITY, Rd::default(), Vec::new(), 0);
        for tx in transforms {
            leaf.block.tx = tx;
            let mut levels = Vec::new();
            let mut rd = Rd { rate: self.size(|syntax, cost| syntax.tx(cost, &leaf.block, around)), error: 0.0 };
            let max = luma.0.min(limit);
            if !self.code_inter_plane(at, &leaf.block, 0, &mut rd, max, &mut levels) {
                break;
            }
            luma = (rd.cost(lambda), rd, levels, tx);
        }
        let (_, mut rd, mut levels, tx) = luma;
        leaf.block.tx = tx;
        if luma.0.is_finite() {
            rd.rate += base;
            for plane in 1..3 {
                if !self.code_inter_plane(at, &leaf.block, plane, &mut rd, best.cost.min(limit), &mut levels) {
                    return best;
                }
            }
            if levels.iter().any(|&level| level != 0) && rd.cost(lambda) < best.cost {
                best = Tried { leaf, levels, cost: rd.cost(lambda) };
            }
        }
        best
    }

    /// Returns false if the cost is not less than `limit`.
    fn code_inter_plane(
        &mut self,
        at: Position,
        block: &ModeInfo,
        plane: usize,
        rd: &mut Rd,
        limit: f32,
        levels: &mut Vec<i32>,
    ) -> bool {
        let layout = self.layout(at, block, plane);
        let mut contexts = self.coef_contexts(at, &layout, plane);
        for (x, y) in layout.transforms() {
            let place = Place { plane, x, y };
            rd.add(self.code(at, block, &layout, place, &mut contexts, levels));
            if rd.cost(self.shared.lambda) >= limit {
                return false;
            }
        }
        true
    }

    /// Of the visible part of a block, in the units of [`Rd`]
    fn prediction_error(&self, at: Position, plane: usize) -> f32 {
        let (width, height) = self.visible_size(at);
        let shift = (plane > 0) as usize;
        let samples = &self.tile.planes[plane];
        let rows = &samples.rows[(at.row * 8) >> shift..];
        let block = Block { rows, x: ((at.col * 8) >> shift) - samples.start };
        64.0 * sse(self.source_view(at, plane), block, width >> shift, height >> shift) as f32
    }
}

