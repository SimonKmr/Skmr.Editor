//! Writes the coefficients, and calculates how many bits they need.

use super::cost::{bit_cost, BIT};
use super::sink::{Cost, Sink};
use crate::adapt::CoefCounts;
use crate::probs::CoefProbs;
use crate::residual::{CATEGORY_6, LARGE_VALUES};
use crate::scan::ScanStep;

/// By band and context
type BlockProbs = [[[u8; 3]; 6]; 6];

/// Selects the probabilities of the coefficients that follow.
#[inline(always)]
pub fn context_of(level: u32) -> u8 {
    match level {
        0..=2 => level as u8,
        3 | 4 => 3,
        5..=10 => 4,
        _ => 5,
    }
}

/// Values from 2
fn write_large(w: &mut impl Sink, prob: u8, value: u32, bit_depth: u8) {
    let probs = &LARGE_VALUES[prob as usize];
    let extra = |w: &mut _, offset: u32, probs: &[u8]| {
        for (i, &prob) in probs.iter().rev().enumerate().rev() {
            Sink::bit(w, offset >> i & 1 == 1, prob);
        }
    };
    w.bit(value > 4, probs[0]);
    if value <= 4 {
        w.bit(value > 2, probs[1]);
        if value > 2 {
            w.bit(value > 3, probs[2]);
        }
        return;
    }
    w.bit(value > 10, probs[3]);
    if value <= 10 {
        w.bit(value > 6, probs[4]);
        return if value <= 6 { extra(w, value - 5, &[159]) } else { extra(w, value - 7, &[165, 145]) };
    }
    w.bit(value > 34, probs[5]);
    if value <= 34 {
        w.bit(value > 18, probs[6]);
        if value <= 18 {
            return extra(w, value - 11, &[173, 148, 140]);
        }
        return extra(w, value - 19, &[176, 155, 140, 135]);
    }
    w.bit(value > 66, probs[7]);
    if value <= 66 {
        return extra(w, value - 35, &[180, 157, 141, 134, 130]);
    }
    extra(w, value - 67, &CATEGORY_6[(12 - bit_depth) as usize..]);
}

/// Writes the levels until the last one that is not zero. `contexts` is only memory for this function.
#[allow(clippy::too_many_arguments)]
pub fn write_coefs<S: Sink>(
    w: &mut S,
    probs: &BlockProbs,
    counts: impl Fn(&mut crate::adapt::Counts) -> &mut CoefCounts,
    steps: &[ScanStep],
    levels: &[i32],
    mut context: usize,
    contexts: &mut [u8; 1024],
    bit_depth: u8,
) {
    let mut has_zero_before = false;
    for (i, step) in steps.iter().enumerate() {
        let band = step.band as usize;
        if i > 0 {
            let [a, b] = step.neighbors.map(|position| contexts[position as usize & 1023]);
            context = (1 + a as usize + b as usize) >> 1;
        }
        let probs = &probs[band][context];
        let has_more = i < levels.len();
        if !has_zero_before {
            w.bit(has_more, probs[0]);
            w.count(|c| counts(c).has_more[band][context][has_more as usize] += 1);
        }
        if !has_more {
            return;
        }
        let level = levels[i].unsigned_abs();
        w.count(|c| counts(c).token[band][context][level.min(2) as usize] += 1);
        contexts[step.position as usize & 1023] = context_of(level);
        has_zero_before = level == 0;
        w.bit(level > 0, probs[1]);
        if level > 0 {
            w.bit(level > 1, probs[2]);
            if level > 1 {
                write_large(w, probs[2], level, bit_depth);
            }
            w.bit(levels[i] < 0, 128);
        }
    }
}

/// From this value on the size is calculated and not looked up.
const LOOKUP: usize = 67;

/// Sizes of the next coefficient in a certain context
#[derive(Clone, Copy, Default)]
pub struct TokenCosts {
    /// If there is no other coefficient, or at least one
    pub has_more: [u32; 2],
    /// Zero, one, two, three, four, and the categories from 5, 7, 11, 19, 35 and 67
    tokens: [u32; 11],
}

/// By size of the transform, color, inter prediction, band and context
pub struct CoefCosts {
    tokens: Box<[[[[[TokenCosts; 6]; 6]; 2]; 2]; 4]>,
    bit_depth: u8,
}

/// Token of a level, and the size of the additional bits with the sign
static LEVELS: [(u8, u16); LOOKUP] = {
    const EXTRAS: [&[u8]; 5] =
        [&[159], &[165, 145], &[173, 148, 140], &[176, 155, 140, 135], &[180, 157, 141, 134, 130]];
    let mut all = [(0, 0); LOOKUP];
    let mut level = 1;
    while level < LOOKUP {
        all[level] = match level {
            1..=4 => (level as u8, BIT as u16),
            _ => {
                let starts = [5, 7, 11, 19, 35, LOOKUP];
                let mut category = 0;
                while level >= starts[category + 1] {
                    category += 1;
                }
                let probs = EXTRAS[category];
                let mut cost = BIT;
                let mut i = 0;
                while i < probs.len() {
                    let bit = (level - starts[category]) >> (probs.len() - 1 - i) & 1 == 1;
                    cost += super::cost::bit_cost(bit, probs[i]);
                    i += 1;
                }
                (5 + category as u8, cost as u16)
            }
        };
        level += 1;
    }
    all
};

impl CoefCosts {
    pub fn new(probs: &CoefProbs, bit_depth: u8) -> Self {
        let mut costs = CoefCosts { tokens: Box::default(), bit_depth };
        let all = costs.tokens.as_flattened_mut().as_flattened_mut().as_flattened_mut().as_flattened_mut();
        let probs = probs.as_flattened().as_flattened().as_flattened().as_flattened();
        for (costs, probs) in all.iter_mut().zip(probs) {
            // Not all contexts exist.
            if probs[2] == 0 {
                continue;
            }
            costs.has_more = [false, true].map(|value| bit_cost(value, probs[0]));
            let is_above_one = bit_cost(true, probs[1]) + bit_cost(true, probs[2]);
            costs.tokens[0] = bit_cost(false, probs[1]);
            costs.tokens[1] = bit_cost(true, probs[1]) + bit_cost(false, probs[2]);
            for (token, value) in costs.tokens[2..].iter_mut().zip([2, 3, 4, 5, 7, 11, 19, 35, 67]) {
                let mut cost = Cost::default();
                write_large(&mut cost, probs[2], value, bit_depth);
                let extra = LEVELS.get(value as usize).map_or(category_6(0, bit_depth), |level| level.1 as u32);
                *token = is_above_one + cost.0 + BIT - extra;
            }
        }
        costs
    }

    /// By band and context
    pub fn block(&self, tx: usize, is_color: bool, is_inter: bool) -> BlockCosts<'_> {
        BlockCosts { tokens: &self.tokens[tx][is_color as usize][is_inter as usize], bit_depth: self.bit_depth }
    }
}

fn category_6(offset: u32, bit_depth: u8) -> u32 {
    let probs = &CATEGORY_6[(12 - bit_depth) as usize..];
    let bits = probs.iter().rev().enumerate().map(|(i, &prob)| bit_cost(offset >> i & 1 == 1, prob));
    BIT + bits.sum::<u32>()
}

#[derive(Clone, Copy)]
pub struct BlockCosts<'a> {
    pub tokens: &'a [[TokenCosts; 6]; 6],
    bit_depth: u8,
}

impl BlockCosts<'_> {
    #[inline(always)]
    pub fn level(&self, costs: &TokenCosts, level: u32) -> u32 {
        match LEVELS.get(level as usize) {
            Some(&(token, extra)) => costs.tokens[token as usize % 11] + extra as u32,
            None => costs.tokens[10] + category_6(level - LOOKUP as u32, self.bit_depth),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::boolreader::BoolReader;
    use crate::probs::Probs;
    use crate::scan::{scan, TxType};

    #[test]
    fn costs_are_those_of_the_written_bits() {
        let probs = Probs::default();
        for bit_depth in [8, 10] {
            let costs = CoefCosts::new(&probs.coef, bit_depth);
            let block = costs.block(1, false, true);
            for level in (0..100).chain([500, 3000, 20000]) {
                let mut cost = Cost::default();
                let steps = scan(1, TxType::Dct);
                let levels = [level as i32, 1];
                write_coefs(
                    &mut cost,
                    &probs.coef[1][0][1],
                    |c| &mut c.coef[1][0][1],
                    steps,
                    &levels,
                    0,
                    &mut [0; 1024],
                    bit_depth,
                );
                // The first coefficient is the neighbor of both that follow.
                let next = context_of(level) as usize;
                let expected = block.tokens[0][0].has_more[1]
                    + block.level(&block.tokens[0][0], level)
                    + if level > 0 { block.tokens[1][next].has_more[1] } else { 0 }
                    + block.level(&block.tokens[1][next], 1)
                    + block.tokens[1][next].has_more[0];
                assert_eq!(cost.0, expected, "{level}");
            }
        }
    }

    #[test]
    fn large_values_are_read_again() {
        let mut writer = crate::encoder::boolwriter::BoolWriter::new();
        let values: Vec<u32> = (2..100).chain([1000, 16000]).collect();
        values.iter().for_each(|&value| write_large(&mut writer, 40, value, 8));
        let data = writer.finish();
        let mut reader = BoolReader::new(&data).unwrap();
        for value in values {
            assert_eq!(crate::residual::read_large(&mut reader, 40, 8), value as i32);
        }
    }
}
