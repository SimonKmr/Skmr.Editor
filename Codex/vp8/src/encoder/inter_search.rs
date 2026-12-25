//! Finds the best prediction of a macroblock from another picture.

use crate::modes::{MacroblockModes, Motion, Mv};
use crate::picture::Picture;
use crate::tables::SPLITS;

use super::cost::{bit_cost, Cost};
use super::macroblock::{finish, Candidate, Coder, FrameSettings, Position};
use super::motion_search::{limits, Target, SIX_TAP};
use super::syntax::{write_motion, write_part, write_split_kind};

/// A vector for the whole macroblock that could be good
#[derive(Clone, Copy)]
pub struct Choice {
    pub cost: u64,
    pub reference: usize,
    pub mv: Mv,
}

impl Choice {
    pub fn min(self, other: Choice) -> Choice {
        if other.cost < self.cost { other } else { self }
    }
}

pub struct InterSearch {
    trial: Candidate,
}

impl InterSearch {
    pub fn new() -> Self {
        InterSearch { trial: Candidate::new() }
    }

    /// Replaces `result` if there is something cheaper. `before` are vectors for the same place from the last frame.
    /// Returns the rough cost of the best prediction.
    pub fn search(
        &mut self,
        frame: &FrameSettings,
        position: &Position,
        coder: &mut Coder,
        result: &mut Candidate,
        before: &[Mv],
    ) -> u64 {
        // With the most likely vector often nothing remains, then a search would be a waste of time
        if let Some(likely) = likely(frame, position) {
            self.attempt(frame, position, coder, result, likely.reference, modes_of(frame, likely));
            if result.modes.is_skipped && result.cost <= frame.good_enough {
                return likely.cost;
            }
        }
        let options = whole(frame, position, before);
        let Some(best) = options.first().copied() else { return u64::MAX };
        let limit = best.cost + best.cost / 4;
        for option in options.iter().take(frame.effort.inter_modes).filter(|option| option.cost <= limit) {
            self.attempt(frame, position, coder, result, option.reference, modes_of(frame, *option));
        }
        if frame.effort.has_parts && !result.modes.is_skipped {
            if let Some((cost, modes)) = split(frame, position, best) {
                if cost < limit {
                    self.attempt(frame, position, coder, result, best.reference, modes);
                }
            }
        }
        best.cost
    }

    pub fn attempt(
        &mut self,
        frame: &FrameSettings,
        position: &Position,
        coder: &mut Coder,
        result: &mut Candidate,
        reference: usize,
        modes: MacroblockModes,
    ) {
        let trial = &mut self.trial;
        trial.modes = modes;
        if !trial.modes.has_y2() {
            trial.levels.blocks[24] = [0; 16];
            trial.levels.ends[24] = 0;
        }
        let target = trial.picture.macroblock(0, 0);
        SIX_TAP.predict(&trial.modes, frame.references[reference].1, target, position.column, position.row);
        let luma = coder.luma(frame, position, trial);
        let chroma = coder.chroma(frame, position, trial);
        finish(frame, position, trial, luma, chroma);
        if trial.cost < result.cost {
            std::mem::swap(trial, result);
        }
    }
}

pub fn modes_of(frame: &FrameSettings, choice: Choice) -> MacroblockModes {
    let mut modes = MacroblockModes::new(0);
    modes.reference = frame.references[choice.reference].0;
    modes.motion = if choice.mv == Mv::ZERO { Motion::Zero } else { Motion::Whole };
    modes.mvs = [choice.mv; 16];
    modes
}

pub fn target<'a, const N: usize>(
    frame: &'a FrameSettings,
    (column, row): (usize, usize),
    reference: &'a Picture,
    best: Mv,
    squares: &'a [(usize, usize)],
) -> Target<'a, N> {
    let source = &frame.source.planes[0];
    Target {
        source,
        reference: &reference.planes[0],
        x: column * 16,
        y: row * 16,
        squares,
        best,
        limits: limits(column, row, source.width / 16, source.height / 16),
        mvs: &frame.mvs,
        lambda: frame.lambda,
    }
}

/// Bits which tell the reference frame
pub fn reference_bits(frame: &FrameSettings, reference: u8) -> u32 {
    let probs = &frame.mode_probs;
    let mut bits = bit_cost(probs.inter, true) + bit_cost(probs.last, reference > 1);
    if reference > 1 {
        bits += bit_cost(probs.golden, reference > 2);
    }
    bits
}

/// The best of the predicted vectors for the last frame
fn likely(frame: &FrameSettings, position: &Position) -> Option<Choice> {
    let &(number, reference) = frame.references.first()?;
    let near = position.surroundings.candidates(position.column, position.row, number, &[false; 4]);
    let target = target::<16>(frame, (position.column, position.row), reference, near.best, &[(0, 0)]);
    let cost = |mv| {
        let bits = reference_bits(frame, number) + Cost::of(frame.probs, |cost| write_motion(cost, &near, mv));
        Choice { cost: frame.lambda.rough_cost(target.satd(mv), bits), reference: 0, mv }
    };
    let other = if near.nearest == Mv::ZERO { near.near } else { near.nearest };
    let zero = cost(Mv::ZERO);
    if other == Mv::ZERO { Some(zero) } else { Some(cost(other)).filter(|other| other.cost < zero.cost).or(Some(zero)) }
}

/// Different vectors for the whole macroblock from all reference frames, the best one first
fn whole(frame: &FrameSettings, position: &Position, before: &[Mv]) -> Vec<Choice> {
    let mut options: Vec<Choice> = Vec::with_capacity(12);
    let mut found = Mv::ZERO;
    for (index, &(number, reference)) in frame.references.iter().enumerate() {
        let near = position.surroundings.candidates(position.column, position.row, number, &[false; 4]);
        let target = target::<16>(frame, (position.column, position.row), reference, near.best, &[(0, 0)]);
        let known = [Mv::ZERO, near.nearest, near.near];
        let reference_bits = reference_bits(frame, number);
        let mut add = |mv: Mv| {
            if options.iter().any(|option| option.reference == index && option.mv == mv) {
                return;
            }
            let bits = reference_bits + Cost::of(frame.probs, |cost| write_motion(cost, &near, mv));
            options.push(Choice { cost: frame.lambda.rough_cost(target.satd(mv), bits), reference: index, mv });
        };
        known.into_iter().for_each(&mut add);
        let starts = known.into_iter().chain([near.best, found]).chain(before.iter().copied());
        if let Some((mv, _)) = target.search(starts, if index == 0 { frame.effort.search_step } else { frame.effort.other_search_step }) {
            add(mv);
            found = mv;
        }
    }
    options.sort_by_key(|option| option.cost);
    options
}

/// Different vectors for parts of the macroblock, with their rough cost
fn split(frame: &FrameSettings, position: &Position, whole: Choice) -> Option<(u64, MacroblockModes)> {
    const QUARTERS: [(usize, usize); 4] = [(0, 0), (8, 0), (0, 8), (8, 8)];
    let (number, reference) = frame.references[whole.reference];
    let near = position.surroundings.candidates(position.column, position.row, number, &[false; 4]);
    let base = near.probs.iter().map(|&prob| bit_cost(prob, true)).sum::<u32>() + reference_bits(frame, number);
    let step = 2;
    let found = QUARTERS.map(|square| {
        let squares = [square];
        let target = target::<8>(frame, (position.column, position.row), reference, near.best, &squares);
        target.search([whole.mv, near.nearest, near.near, near.best], step).map_or(whole.mv, |found| found.0)
    });
    if found.iter().all(|&mv| mv == whole.mv) {
        return None;
    }

    let mut best: Option<(u64, MacroblockModes)> = None;
    for kind in [2, 0, 1, 3] {
        // Single blocks are only worth it if quarters are already better than the whole
        if kind == 3 && best.as_ref().is_none_or(|best| best.0 >= whole.cost) {
            break;
        }
        let parts = &SPLITS[kind];
        let mut modes = MacroblockModes::new(0);
        modes.reference = number;
        modes.motion = Motion::Split;
        modes.split = kind as u8;
        let bits = base + Cost::of(frame.probs, |cost| write_split_kind(cost, kind as u8));
        let mut cost = frame.lambda.rough_cost(0, bits);
        for part in 0..=parts[15] {
            let first = parts.iter().position(|&p| p == part).unwrap_or(0);
            let (left, above, probs) = position.surroundings.part_mvs(position.column, &modes.mvs, first);
            let quarter = |i: usize| i / 8 * 2 + i % 4 / 2;
            // The first and the last quarter which belong to the part
            let last = parts.iter().rposition(|&p| p == part).unwrap_or(0);
            let starts = [found[quarter(first)], found[quarter(last)]];
            let known = [left, above, Mv::ZERO];
            let bits = |mv| Cost::of(frame.probs, |cost| write_part(cost, left, above, probs, near.best, mv));
            let choose = |difference: &dyn Fn(Mv) -> u32, new: &[Mv]| {
                let candidates = known.iter().chain(new);
                candidates.map(|&mv| (frame.lambda.rough_cost(difference(mv), bits(mv)), mv)).min_by_key(|choice| choice.0)
            };
            let choice = if kind == 3 {
                let squares = [(first % 4 * 4, first / 4 * 4)];
                let target = target::<4>(frame, (position.column, position.row), reference, near.best, &squares);
                let new = target.search(starts, 1).map_or(starts[0], |found| found.0);
                choose(&|mv| target.satd(mv), &[new])
            } else {
                let squares: Vec<_> =
                    QUARTERS.into_iter().filter(|&(x, y)| parts[y / 4 * 4 + x / 4] == part).collect();
                let target = target::<8>(frame, (position.column, position.row), reference, near.best, &squares);
                choose(&|mv| target.satd(mv), &starts)
            };
            let (part_cost, mv) = choice.expect("there are always the known vectors");
            cost += part_cost;
            for (target, _) in modes.mvs.iter_mut().zip(parts).filter(|(_, &p)| p == part) {
                *target = mv;
            }
        }
        if best.as_ref().is_none_or(|best| cost < best.0) {
            best = Some((cost, modes));
        }
    }
    best
}
