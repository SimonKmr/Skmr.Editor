//! Finds the best modes for intra prediction.

use super::block_search::Candidates;
use super::metrics::{satd, Block, View};
use super::quantize::Rd;
use super::search::{references, Place, Search, Tried};
use super::syntax::{parts, Leaf};
use super::write::PlaneLayout;
use crate::block::*;

const MODES: std::ops::Range<u8> = DC..TM + 1;

impl Search<'_, '_> {
    /// Replaces `best` if intra prediction is better. `inter_cost` is the rough cost of the best other mode.
    pub fn search_intra(
        &mut self,
        at: Position,
        around: &[Option<ModeInfo>; 2],
        inter_cost: f32,
        limit: f32,
        best: &mut Tried,
    ) {
        let shared = self.shared;
        let is_key = shared.frame.header.is_intra;
        let count = if is_key { shared.effort.intra_modes } else { shared.effort.intra_modes_beside_inter };
        if count == 0 || (best.leaf.block.is_skipped && best.leaf.block.is_inter() && !shared.effort.is_thorough) {
            return;
        }
        let max_tx = MAX_TX[at.size];
        let mut leaf = self.intra_leaf(at, max_tx);
        let layout = self.layout(at, &leaf.block, 0);
        let mut candidates = Candidates::new(count);
        for mode in MODES {
            leaf.block.mode = mode;
            leaf.block.sub_modes = [mode; 4];
            let size = self.size(|syntax, cost| syntax.y_mode(cost, &leaf.block, 0, references(around)));
            let max = if candidates.is_full() { candidates.worst_cost() } else { f32::INFINITY };
            let cost = self.intra_cost(at, &layout, 0, mode, max) + size as f32 * shared.lambda_satd;
            candidates.add(&leaf, cost);
        }
        if candidates.best_cost() > inter_cost * shared.effort.max_intra_cost {
            return;
        }
        let lambda = shared.lambda;
        let mut luma = (f32::INFINITY, Rd::default(), Vec::new(), leaf.clone());
        let mut estimated = (f32::INFINITY, leaf.clone());
        for candidate in candidates.into_iter() {
            let mut leaf = candidate.leaf;
            for tx in (0..=max_tx).rev().take(shared.effort.transforms) {
                if !shared.effort.is_thorough {
                    leaf.block.tx = tx;
                    let cost = self.estimate_intra(at, &leaf, around, estimated.0);
                    if cost >= estimated.0 {
                        break;
                    }
                    estimated = (cost, leaf.clone());
                    continue;
                }
                leaf.block.tx = tx;
                let mut rd = Rd { rate: self.luma_size(&leaf, around), error: 0.0 };
                let mut levels = Vec::new();
                let max = luma.0.min(best.cost).min(limit);
                if !self.code_intra_plane(at, &leaf.block, 0, &mut rd, max, &mut levels) {
                    break;
                }
                luma = (rd.cost(lambda), rd, levels, leaf.clone());
            }
        }
        if estimated.0.is_finite() {
            let leaf = estimated.1;
            let mut rd = Rd { rate: self.luma_size(&leaf, around), error: 0.0 };
            let mut levels = Vec::new();
            if self.code_intra_plane(at, &leaf.block, 0, &mut rd, best.cost.min(limit), &mut levels) {
                luma = (rd.cost(lambda), rd, levels, leaf);
            }
        }
        if luma.0.is_finite() {
            let (_, rd, levels, leaf) = luma;
            self.finish_intra(at, around, leaf, rd, levels, limit, best);
        }
    }

    /// Size of the mode of the first plane and of the size of the transform
    fn luma_size(&self, leaf: &Leaf, around: &[Option<ModeInfo>; 2]) -> u32 {
        self.size(|syntax, cost| {
            syntax.y_mode(cost, &leaf.block, 0, references(around));
            syntax.tx(cost, &leaf.block, references(around));
        })
    }

    /// Cost of the first plane. Inside of the block the source is used instead of the coded picture.
    fn estimate_intra(&mut self, at: Position, leaf: &Leaf, around: &[Option<ModeInfo>; 2], limit: f32) -> f32 {
        let layout = self.layout(at, &leaf.block, 0);
        let mut rd = Rd { rate: self.luma_size(leaf, around), error: 0.0 };
        for (x, y) in layout.transforms() {
            let place = Place { plane: 0, x, y };
            self.predict_intra(at, &layout, place, leaf.block.mode);
            rd.add(self.estimate(at, &leaf.block, &layout, place));
            if rd.cost(self.shared.lambda) >= limit {
                break;
            }
            self.copy_source(at, &layout, place);
        }
        rd.cost(self.shared.lambda)
    }

    /// Stores the source in the picture, as neighbor of the next blocks.
    fn copy_source(&mut self, at: Position, layout: &PlaneLayout, place: Place) {
        let size = 4 << layout.tx;
        let source = self.source_view(at, place.plane).at(place.x * 4, place.y * 4);
        let (column, row) = self.start(at, place);
        let rows = &mut self.tile.planes[place.plane].rows[row..row + size];
        for (row, from) in rows.iter_mut().zip(source.data.chunks(source.stride)) {
            row[column..column + size].copy_from_slice(&from[..size]);
        }
    }

    /// For blocks smaller than 8x8
    pub fn search_small_block(&mut self, at: Position, limit: f32) -> Tried {
        let around = self.around(at);
        let mut best = Tried { leaf: Leaf::default(), levels: Vec::new(), cost: f32::INFINITY };
        let shared = self.shared;
        let mut leaf = self.intra_leaf(at, 0);
        let layout = self.layout(at, &leaf.block, 0);
        let mut contexts = self.coef_contexts(at, &layout, 0);
        let mut rd = Rd::default();
        let mut levels = Vec::new();
        let count = shared.effort.intra_modes.max(1);
        for part in parts(at.size) {
            let place = Place { plane: 0, x: part & 1, y: part >> 1 };
            let mut candidates = Candidates::new(count);
            for mode in MODES {
                leaf.block.sub_modes[part] = mode;
                let size = self.size(|syntax, cost| syntax.y_mode(cost, &leaf.block, part, references(&around)));
                self.predict_intra(at, &layout, place, mode);
                let cost = self.place_cost(at, &layout, place) + size as f32 * shared.lambda_satd;
                candidates.add(&leaf, cost);
            }
            let mut part_best = (f32::INFINITY, DC);
            for candidate in candidates.into_iter() {
                let block = &candidate.leaf.block;
                let mode = block.sub_modes[part];
                self.predict_intra(at, &layout, place, mode);
                let mut part_rd = self.estimate(at, block, &layout, place);
                part_rd.rate += self.size(|syntax, cost| syntax.y_mode(cost, block, part, references(&around)));
                let cost = part_rd.cost(shared.lambda);
                if cost < part_best.0 {
                    part_best = (cost, mode);
                }
            }
            leaf.block.sub_modes[part] = part_best.1;
            self.predict_intra(at, &layout, place, part_best.1);
            let start = levels.len();
            rd.add(self.code(at, &leaf.block, &layout, place, &mut contexts, &mut levels));
            rd.rate += self.size(|syntax, cost| syntax.y_mode(cost, &leaf.block, part, references(&around)));
            self.add_levels(at, &leaf.block, &layout, place, &levels[start..]);
            if rd.cost(shared.lambda) >= limit {
                return best;
            }
        }
        leaf.block.mode = leaf.block.sub_modes[3];
        self.finish_intra(at, &around, leaf, rd, levels, limit, &mut best);
        best
    }

    fn intra_leaf(&self, at: Position, tx: u8) -> Leaf {
        let block = ModeInfo { size: at.size as u8, tx, ..Default::default() };
        Leaf { row: at.row, col: at.col, block, ..Default::default() }
    }

    /// Adds the color to a block whose first plane is decided.
    #[allow(clippy::too_many_arguments)]
    fn finish_intra(
        &mut self,
        at: Position,
        around: &[Option<ModeInfo>; 2],
        mut leaf: Leaf,
        mut rd: Rd,
        mut levels: Vec<i32>,
        limit: f32,
        best: &mut Tried,
    ) {
        let shared = self.shared;
        let lambda = shared.lambda;
        let layout = self.layout(at, &leaf.block, 1);
        let mut color = (f32::INFINITY, DC);
        for mode in MODES {
            leaf.block.uv_mode = mode;
            let size = self.size(|syntax, cost| syntax.uv_mode(cost, &leaf.block));
            let mut cost = size as f32 * shared.lambda_satd;
            for plane in 1..3 {
                cost += self.intra_cost(at, &layout, plane, mode, color.0 - cost);
            }
            if cost < color.0 {
                color = (cost, mode);
            }
        }
        leaf.block.uv_mode = color.1;
        let rate = self.size(|syntax, cost| {
            syntax.uv_mode(cost, &leaf.block);
            if !shared.frame.header.is_intra {
                syntax.is_inter(cost, false, references(around));
            }
        });
        let skip_sizes = [false, true]
            .map(|is_skipped| self.size(|syntax, cost| syntax.skip(cost, is_skipped, references(around))));
        rd.rate += rate + skip_sizes[0];
        for plane in 1..3 {
            if !self.code_intra_plane(at, &leaf.block, plane, &mut rd, best.cost.min(limit), &mut levels) {
                return;
            }
        }
        if levels.iter().all(|&level| level == 0) {
            leaf.block.is_skipped = true;
            rd.rate = rd.rate - skip_sizes[0] + skip_sizes[1];
            levels.clear();
        }
        *best = Tried { leaf, levels, cost: rd.cost(lambda) };
    }

    /// Rough cost of a mode for one plane. Inside of the block the source is used instead of the coded picture.
    fn intra_cost(&mut self, at: Position, layout: &PlaneLayout, plane: usize, mode: u8, limit: f32) -> f32 {
        let step = 1 << layout.tx;
        let mut sum = 0.0;
        let is_single = step >= layout.visible.0 && step >= layout.visible.1;
        for (x, y) in layout.transforms() {
            let place = Place { plane, x, y };
            self.predict_intra(at, layout, place, mode);
            sum += self.place_cost(at, layout, place);
            if sum >= limit {
                break;
            }
            if !is_single {
                self.copy_source(at, layout, place);
            }
        }
        sum
    }

    /// Difference between the source and the picture in one transform block
    fn place_cost(&self, at: Position, layout: &PlaneLayout, place: Place) -> f32 {
        let Place { plane, x, y } = place;
        let step = 1 << layout.tx;
        let (column, row) = self.start(at, place);
        let block = Block { rows: &self.tile.planes[plane].rows[row..], x: column };
        let source: View = self.source_view(at, plane).at(x * 4, y * 4);
        let size = |visible: usize, start: usize| 4 * step.min(visible - start);
        satd(source, block, size(layout.visible.0, x), size(layout.visible.1, y)) as f32
    }

    /// Codes and reconstructs a plane. Returns false if the cost is not less than `limit`.
    fn code_intra_plane(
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
        let mode = if plane > 0 { block.uv_mode } else { block.mode };
        for (x, y) in layout.transforms() {
            let place = Place { plane, x, y };
            self.predict_intra(at, &layout, place, mode);
            let start = levels.len();
            rd.add(self.code(at, block, &layout, place, &mut contexts, levels));
            if rd.cost(self.shared.lambda) >= limit {
                return false;
            }
            self.add_levels(at, block, &layout, place, &levels[start..]);
        }
        true
    }
}
