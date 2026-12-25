//! Finds a prediction with few attempts, for recording while something happens.

use crate::modes::Mv;

use super::cost::{bit_cost, Cost};
use super::inter_search::{reference_bits, target, Choice};
use super::macroblock::{from, FrameSettings, Position};
use super::rows::{Macroblock, Size};
use super::syntax::write_motion;

/// The best vector after a short search, or without one if there is nothing to find.
pub fn quick_choice(frame: &FrameSettings, position: &Position, before: &[Mv], activity: u64, has_details: bool) -> Choice {
    let (number, reference) = frame.references[0];
    let near = position.surroundings.candidates(position.column, position.row, number, &[false; 4]);
    let target = target::<16>(frame, (position.column, position.row), reference, near.best, &[(0, 0)]);
    let reference_bits = reference_bits(frame, number);
    let choice = |mv| {
        let bits = reference_bits + Cost::of(frame.probs, |cost| write_motion(cost, &near, mv));
        Choice { cost: frame.lambda.rough_cost(target.sad(mv), bits), reference: 0, mv }
    };
    let mut best = choice(Mv::ZERO);
    for mv in [near.nearest, near.near] {
        if mv != Mv::ZERO && mv != best.mv {
            best = best.min(choice(mv));
        }
    }
    if has_details && activity.min(best.cost) > frame.quiet {
        if let Some((mv, cost)) = target.quick_search([best.mv, near.best].into_iter().chain(before.iter().copied())) {
            let kind_bits = near.probs.iter().enumerate().map(|(i, &prob)| bit_cost(prob, i < 3)).sum::<u32>();
            let cost = cost + frame.lambda.rough_cost(0, reference_bits + kind_bits);
            best = best.min(Choice { cost, reference: 0, mv });
        }
    }
    best
}

/// Estimates the novelty of the frame with a part of its macroblocks, so that a new scene is found before everything is coded.
pub fn estimate_novelty(frame: &FrameSettings, size: &Size, before: &[Macroblock]) -> f64 {
    const DISTANCE: usize = 3;
    let (mut best_sum, mut intra_sum) = (0, 0);
    for row in (0..size.rows).step_by(DISTANCE) {
        for column in (row / DISTANCE % DISTANCE..size.columns).step_by(DISTANCE) {
            let activity = frame.lambda.rough_cost(activity(frame, column, row).0, 0);
            let target = target::<16>(frame, (column, row), frame.references[0].1, Mv::ZERO, &[(0, 0)]);
            let mut cost = frame.lambda.rough_cost(target.sad(Mv::ZERO), 0);
            if cost > activity {
                let starts = [Mv::ZERO, before[row * size.columns + column].modes.mvs[0]];
                cost = target.quick_search(starts).map_or(cost, |found| found.1.min(cost));
            }
            best_sum += cost.min(activity);
            intra_sum += activity;
        }
    }
    best_sum as f64 / intra_sum.max(1) as f64
}

/// Sums of the differences to the average of the macroblock and between neighboring pixels. A prediction from the same
/// picture is rarely better than the first one.
pub fn activity(frame: &FrameSettings, column: usize, row: usize) -> (u32, u32) {
    let (source, stride) = from(&frame.source.planes[0], column * 16, row * 16);
    let mut pixels = [0; 256];
    for (to, from) in pixels.chunks_exact_mut(16).zip(source.chunks(stride)) {
        to.copy_from_slice(&from[..16]);
    }
    let average = (pixels.iter().map(|&pixel| pixel as u32).sum::<u32>() + 128) / 256;
    let sum = pixels.iter().map(|pixel| pixel.abs_diff(average as u8) as u32).sum();
    // With the one below, which is easier than the one on the right because all rows have it except the last one
    let roughness = pixels[..240].iter().zip(&pixels[16..]).map(|(a, b)| a.abs_diff(*b) as u32).sum::<u32>();
    (sum, roughness * 16 / 15)
}
