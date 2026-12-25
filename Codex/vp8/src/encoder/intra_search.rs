//! Finds the best intra modes of a macroblock.

use std::sync::LazyLock;

use crate::header::Probs;
use crate::intra::{predict, predict_block};
use crate::picture::Picture;
use crate::reconstruct::{block_edge, edges};
use crate::tables::*;
use crate::transform::add_block;

use super::cost::Cost;
use super::macroblock::{difference, finish, from, Candidate, Coder, FrameSettings, Part, Position};
use super::metrics::{sad, satd, sse};
use super::syntax::{write_b_mode, write_uv_mode, write_y_mode};
use super::transform::forward;

/// Bits of the modes of 4x4 blocks in inter frames, and by the modes around them in keyframes
static B_MODE_COSTS: LazyLock<([u32; 10], [[[u32; 10]; 10]; 10])> = LazyLock::new(|| {
    let probs = Probs::default();
    let costs = |around| std::array::from_fn(|mode| Cost::of(&probs, |cost| write_b_mode(cost, mode as u8, around)));
    let key = |above, left| costs(Some((above as u8, left as u8)));
    (costs(None), std::array::from_fn(|above| std::array::from_fn(|left| key(above, left))))
});

/// Places for trying something, so that no memory has to be allocated
pub struct IntraSearch {
    trial: Candidate,
    best: Candidate,
}

impl IntraSearch {
    pub fn new() -> Self {
        IntraSearch { trial: Candidate::new(), best: Candidate::new() }
    }

    /// The rough cost of the best mode for the whole macroblock
    pub fn estimate(&self, frame: &FrameSettings, position: &Position, picture: &Picture) -> u64 {
        self.rank_luma(frame, position, picture)[0].0
    }

    /// All 16x16 modes with their rough costs, the best one first
    fn rank_luma(&self, frame: &FrameSettings, position: &Position, picture: &Picture) -> [(u64, u8); 4] {
        let edges = edges::<16>(&picture.planes[0], &position.row_above.0[0], position.column, 0, position.row > 0);
        let (source, stride) = from(&frame.source.planes[0], position.column * 16, position.row * 16);
        let mut pixels = [0; 256];
        let mut ranking = [DC, VERTICAL, HORIZONTAL, TRUE_MOTION].map(|mode| {
            predict(mode, &edges, &mut pixels, 16);
            let metric = if frame.effort.is_quick { sad::<16> } else { satd::<16> };
            (frame.lambda.rough_cost(metric(source, stride, &pixels, 16), luma_mode_bits(frame, mode)), mode)
        });
        ranking.sort();
        ranking
    }

    /// Replaces `result` if there is a cheaper intra mode. `picture` contains the row of macroblocks,
    /// the brightness of the current one is overwritten.
    pub fn search(
        &mut self,
        frame: &FrameSettings,
        position: &Position,
        coder: &mut Coder,
        picture: &mut Picture,
        result: &mut Candidate,
    ) {
        let IntraSearch { trial, best } = self;
        best.modes = crate::modes::MacroblockModes::new(0);
        trial.modes = best.modes.clone();
        let mut chroma = Part::default();
        let mut chroma_cost = u64::MAX;
        for mode in rank_chroma(frame, position, picture).into_iter().take(frame.effort.chroma_modes) {
            for plane in [1, 2] {
                let edges = edges::<8>(&picture.planes[plane], &position.row_above.0[plane], position.column, 0, position.row > 0);
                predict(mode, &edges, &mut trial.picture.planes[plane].data, 8);
            }
            let part = coder.chroma(frame, position, trial);
            let cost = frame.lambda.cost(part.error, part.bits + chroma_mode_bits(frame, mode));
            if cost < chroma_cost {
                (chroma, chroma_cost) = (part, cost);
                trial.modes.uv_mode = mode;
                std::mem::swap(trial, best);
            }
        }
        // Everything else needs the color of the best mode
        trial.modes.uv_mode = best.modes.uv_mode;
        let mut has_chroma = [false, true];
        if chroma_cost >= result.cost {
            return;
        }

        let ranking = self.rank_luma(frame, position, picture);
        let IntraSearch { trial, best } = self;
        let edges = edges::<16>(&picture.planes[0], &position.row_above.0[0], position.column, 0, position.row > 0);
        let mut luma = Part::default();
        let mut luma_cost = u64::MAX;
        for (_, mode) in ranking.into_iter().take(frame.effort.luma_modes) {
            trial.modes.y_mode = mode;
            trial.modes.b_modes = [trial.modes.same_b_mode(); 16];
            predict(mode, &edges, &mut trial.picture.planes[0].data, 16);
            let part = coder.luma(frame, position, trial);
            let cost = frame.lambda.cost(part.error, part.bits + luma_mode_bits(frame, mode));
            if cost < luma_cost {
                (luma, luma_cost) = (part, cost);
                std::mem::swap(trial, best);
                has_chroma.swap(0, 1);
            }
        }
        let limit = luma_cost.min(result.cost.saturating_sub(chroma_cost));
        let parts = if frame.effort.has_parts { blocks(frame, position, picture, trial, limit) } else { None };
        if let Some(part) = parts {
            luma = part;
            std::mem::swap(trial, best);
            has_chroma.swap(0, 1);
        }
        if !has_chroma[1] {
            for i in 16..24 {
                best.levels.blocks[i] = trial.levels.blocks[i];
                best.levels.ends[i] = trial.levels.ends[i];
            }
            for plane in [1, 2] {
                best.copy_plane(trial, plane);
            }
        }
        finish(frame, position, best, luma, chroma);
        if best.cost < result.cost {
            std::mem::swap(best, result);
        }
    }
}

fn luma_mode_bits(frame: &FrameSettings, mode: u8) -> u32 {
    Cost::of(frame.probs, |cost| write_y_mode(cost, mode, frame.mode_probs.is_keyframe))
}

fn chroma_mode_bits(frame: &FrameSettings, mode: u8) -> u32 {
    Cost::of(frame.probs, |cost| write_uv_mode(cost, mode, frame.mode_probs.is_keyframe))
}

fn rank_chroma(frame: &FrameSettings, position: &Position, picture: &Picture) -> [u8; 4] {
    let mut costs = [DC, VERTICAL, HORIZONTAL, TRUE_MOTION].map(|mode| (0, mode));
    for plane in [1, 2] {
        let edges = edges::<8>(&picture.planes[plane], &position.row_above.0[plane], position.column, 0, position.row > 0);
        let (source, stride) = from(&frame.source.planes[plane], position.column * 8, position.row * 8);
        let mut pixels = [0; 64];
        for (cost, mode) in &mut costs {
            predict(*mode, &edges, &mut pixels, 8);
            let metric = if frame.effort.is_quick { sad::<8> } else { satd::<8> };
            *cost += frame.lambda.rough_cost(metric(source, stride, &pixels, 8), chroma_mode_bits(frame, *mode) / 2);
        }
    }
    costs.sort();
    costs.map(|(_, mode)| mode)
}

/// Chooses a mode for every 4x4 block, one after the other because each of them is predicted from the ones before.
/// None if the cost is higher than the limit.
fn blocks(frame: &FrameSettings, position: &Position, picture: &mut Picture, trial: &mut Candidate, limit: u64) -> Option<Part> {
    let (source, stride) = from(&frame.source.planes[0], position.column * 16, position.row * 16);
    let settings = frame.block(frame.factors.y, 3);
    let is_keyframe = frame.mode_probs.is_keyframe;
    let (mut above, mut left) = (position.above, position.left);
    let plane = &mut picture.planes[0];
    let is_quick = frame.effort.is_quick;
    let mut part = Part { bits: luma_mode_bits(frame, BLOCKS), ..Part::default() };
    trial.modes.y_mode = BLOCKS;
    trial.levels.blocks[24] = [0; 16];
    trial.levels.ends[24] = 0;
    for i in 0..16 {
        let source = &source[i / 4 * 4 * stride + i % 4 * 4..];
        let edge = block_edge(plane, &position.row_above.0[0], position.column, 0, i);
        let mode_costs = if is_keyframe {
            let (above, left) = position.surroundings.b_modes(position.column, &trial.modes, i);
            &B_MODE_COSTS.1[above as usize][left as usize]
        } else {
            &B_MODE_COSTS.0
        };
        let mut ranking = [(u64::MAX, 0, [0; 16]); 10];
        if is_quick {
            // All rows together, so that a difference is only one instruction
            let source: [u8; 16] = std::array::from_fn(|i| source[i / 4 * stride + i % 4]);
            for (mode, &bits) in mode_costs.iter().enumerate() {
                let mut pixels = [0; 16];
                predict_block(mode as u8, &edge, &mut pixels, 4);
                let difference = source.iter().zip(&pixels).map(|(a, b)| a.abs_diff(*b) as u32).sum();
                let cost = frame.lambda.rough_cost(difference, bits);
                if cost < ranking[0].0 {
                    ranking[0] = (cost, mode as u8, pixels);
                }
            }
        } else {
            for (mode, (cost, number, pixels)) in ranking.iter_mut().enumerate() {
                predict_block(mode as u8, &edge, pixels, 4);
                (*cost, *number) = (frame.lambda.rough_cost(satd::<4>(source, stride, pixels, 4), mode_costs[mode]), mode as u8);
            }
            ranking.sort_unstable_by_key(|&(cost, mode, _)| (cost, mode));
        }

        let (above, left) = (&mut above.0[i % 4], &mut left.0[i / 4]);
        let mut best_cost = u64::MAX;
        let mut best = (Part::default(), [0; 16]);
        for (_, mode, mut pixels) in ranking.into_iter().take(frame.effort.block_modes) {
            let input = forward(&difference(source, stride, &pixels, 4));
            let (mut levels, mut output) = ([0; 16], [0; 16]);
            let (end, bits) = settings.quantize(&input, (*above + *left) as usize, &mut levels, &mut output);
            if end > 0 {
                add_block(&output, &mut pixels, 4);
            }
            let error = sse::<4>(source, stride, &pixels, 4);
            let bits = bits + mode_costs[mode as usize];
            let cost = frame.lambda.cost(error, bits);
            if cost < best_cost {
                best_cost = cost;
                best = (Part { error, bits, empty_error: 0 }, pixels);
                trial.modes.b_modes[i] = mode;
                trial.levels.blocks[i] = levels;
                trial.levels.ends[i] = end;
            }
        }
        *above = (trial.levels.ends[i] > 0) as u8;
        *left = *above;
        part.error += best.0.error;
        part.bits += best.0.bits;
        if frame.lambda.cost(part.error, part.bits) >= limit {
            return None;
        }
        let target = plane.from(position.column * 16 + i % 4 * 4, i / 4 * 4);
        for (row, pixels) in target.data.chunks_mut(target.stride).zip(best.1.chunks_exact(4)) {
            row[..4].copy_from_slice(pixels);
        }
    }
    let (pixels, stride) = from(plane, position.column * 16, 0);
    for (row, pixels) in trial.picture.planes[0].data.chunks_exact_mut(16).zip(pixels.chunks(stride)) {
        row.copy_from_slice(&pixels[..16]);
    }
    part.empty_error = part.error;
    Some(part)
}
