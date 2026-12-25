//! Search for the vector to the most similar block of another frame.

use super::cost::bit_cost;
use super::metrics::{sad, satd, Block, View};
use super::search::Search;
use super::sink::{Cost, Sink};
use super::syntax::{mv_part, MV_END};
use crate::block::*;
use crate::inter::{source, SOURCE_SIZE};
use crate::mvpred::{is_small, BestMvs};
use crate::probs::Probs;

/// Size of every difference to the predicted vector
pub struct MvCosts {
    joints: [u32; 4],
    /// With and without a precision of 1/8, by row or column and the value from `-MV_END`
    parts: [[Box<[u16]>; 2]; 2],
}

impl MvCosts {
    pub fn new(probs: &Probs, has_eighths: bool) -> Self {
        let part = |i: usize, precise: bool| -> Box<[u16]> {
            let mut costs = vec![0; 2 * MV_END];
            for size in (1..MV_END).filter(|size| precise || size & 1 == 0) {
                let mut cost = Cost::default();
                mv_part(&mut cost, &probs.mv[i], |c| &mut c[i], size as i32, precise);
                costs[MV_END + size] = cost.0 as u16;
                let sign = bit_cost(true, probs.mv[i].sign) + cost.0 - bit_cost(false, probs.mv[i].sign);
                costs[MV_END - size] = sign as u16;
            }
            costs.into()
        };
        let normal = [part(0, false), part(1, false)];
        let precise = if has_eighths { [part(0, true), part(1, true)] } else { Default::default() };
        let joint = |value| {
            let mut cost = Cost::default();
            cost.tree(&super::sink::MV_JOINT, &probs.mv_joint, value);
            cost.0
        };
        MvCosts { joints: [joint(0), joint(1), joint(2), joint(3)], parts: [normal, precise] }
    }

    #[inline(always)]
    pub fn size(&self, mv: Mv, best: Mv, is_precise: bool) -> u32 {
        let (row, col) = (mv.row as i32 - best.row as i32, mv.col as i32 - best.col as i32);
        let parts = &self.parts[is_precise as usize];
        let index = |value: i32| ((value + MV_END as i32) as usize).min(2 * MV_END - 1);
        let joint = (row != 0) as usize * 2 + (col != 0) as usize;
        self.joints[joint] + parts[0][index(row)] as u32 + parts[1][index(col)] as u32
    }
}

/// Where a vector can point to, in whole samples
struct Range {
    rows: (i32, i32),
    cols: (i32, i32),
}

struct Best {
    row: i32,
    col: i32,
    cost: f32,
}

const AROUND: [(i32, i32); 8] = [(-1, 0), (0, -1), (0, 1), (1, 0), (-1, -1), (-1, 1), (1, -1), (1, 1)];

impl Search<'_, '_> {
    /// Returns the vector and its rough cost without the size of the mode. `starts` are likely vectors.
    pub fn find_motion(&mut self, at: Position, reference: i8, near: &BestMvs, starts: &[Mv]) -> Option<(Mv, f32)> {
        let frame = self.tile.frame;
        let picture = frame.references[reference as usize - 1]?.picture;
        let plane = &picture.planes[0];
        let (x, y) = (at.col as i32 * 8, at.row as i32 * 8);
        let (width, height) = self.visible_size(at);
        let target = self.source_view(at, 0);
        let best = near.nearest;
        let range = |position: i32, size: usize, end: usize, best: i16| {
            let around = best as i32 >> 3;
            let min = (-position - size as i32).max(around - 1000).max(-2000);
            let max = (end as i32 * 8 - position).min(around + 1000).min(2000);
            (min, max)
        };
        let range = Range {
            rows: range(y, 8 * HEIGHT_8[at.size], frame.rows, best.row),
            cols: range(x, 8 * WIDTH_8[at.size], frame.cols, best.col),
        };
        if range.rows.0 > range.rows.1 || range.cols.0 > range.cols.1 {
            return None;
        }
        let shared = self.shared;
        let lambda = shared.lambda_sad;
        let memory = &mut self.memory[..];
        let mut cost_at = |row: i32, col: i32| {
            let from = source(plane, memory, (x + col, y + row), (width, height));
            let sad = sad(target, View { data: from.data, stride: from.stride }, width, height);
            let mv = Mv { row: (row * 8) as i16, col: (col * 8) as i16 };
            sad as f32 + shared.mv_costs.size(mv, best, false) as f32 * lambda
        };

        let mut found = Best { row: 0, col: 0, cost: f32::INFINITY };
        let mut seen = [(i32::MIN, 0); 12];
        for (i, mv) in starts.iter().enumerate().take(12) {
            let row = ((mv.row as i32 + 4) >> 3).clamp(range.rows.0, range.rows.1);
            let col = ((mv.col as i32 + 4) >> 3).clamp(range.cols.0, range.cols.1);
            if seen.contains(&(row, col)) {
                continue;
            }
            seen[i] = (row, col);
            let cost = cost_at(row, col);
            if cost < found.cost {
                found = Best { row, col, cost };
            }
        }
        // A good start needs only a small search.
        let is_good = found.cost < (width * height) as f32 * shared.good_sad;
        let mut step = if is_good { 2 } else { shared.effort.motion_range };
        while step > 0 {
            for _ in 0..8 {
                let (row, col) = (found.row, found.col);
                for (dy, dx) in &AROUND[..if step > 1 { 8 } else { 4 }] {
                    let (row, col) = (row + dy * step, col + dx * step);
                    if row < range.rows.0 || row > range.rows.1 || col < range.cols.0 || col > range.cols.1 {
                        continue;
                    }
                    let cost = cost_at(row, col);
                    if cost < found.cost {
                        found = Best { row, col, cost };
                    }
                }
                if (row, col) == (found.row, found.col) {
                    break;
                }
            }
            step /= 2;
        }

        // Now in units of 1/8
        let mut block = ModeInfo { references: [reference, 0], size: at.size as u8, ..Default::default() };
        let is_precise = frame.header.has_eighths && is_small(best);
        let mut center = Mv { row: (found.row * 8) as i16, col: (found.col * 8) as i16 };
        let mut cost = self.motion_cost(at, &mut block, center, best, is_precise);
        let last_step = if is_precise { 1 } else { 2 };
        let mut step = 4;
        while step >= last_step {
            let before = center;
            let mut costs = [cost; 4];
            for (i, (dy, dx)) in AROUND[..4].iter().enumerate() {
                let mv = Mv { row: before.row + *dy as i16 * step, col: before.col + *dx as i16 * step };
                costs[i] = self.motion_cost(at, &mut block, mv, best, is_precise);
                if costs[i] < cost {
                    (cost, center) = (costs[i], mv);
                }
            }
            // Only the diagonal between the two better sides
            let row = if costs[0] < costs[3] { -step } else { step };
            let col = if costs[1] < costs[2] { -step } else { step };
            let mv = Mv { row: before.row + row, col: before.col + col };
            let diagonal = self.motion_cost(at, &mut block, mv, best, is_precise);
            if diagonal < cost {
                (cost, center) = (diagonal, mv);
            }
            step /= 2;
        }
        Some((center, cost))
    }

    fn motion_cost(&mut self, at: Position, block: &mut ModeInfo, mv: Mv, best: Mv, is_precise: bool) -> f32 {
        block.mvs[0] = [mv; 4];
        let size = self.shared.mv_costs.size(mv, best, is_precise);
        self.prediction_cost(at, block) + size as f32 * self.shared.lambda_satd
    }

    /// Predicts the first plane and compares it with the source.
    pub fn prediction_cost(&mut self, at: Position, block: &ModeInfo) -> f32 {
        if self.tile.predict_inter(at, block, 0).is_err() {
            return f32::INFINITY;
        }
        let (width, height) = self.visible_size(at);
        let plane = &self.tile.planes[0];
        let rows = &plane.rows[at.row * 8..][..height];
        satd(self.source_view(at, 0), Block { rows, x: at.col * 8 - plane.start }, width, height) as f32
    }
}

/// Memory for blocks at the edge of a frame
pub type EdgeMemory = [u16; SOURCE_SIZE * SOURCE_SIZE];
