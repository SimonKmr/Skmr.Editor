//! Decides about the levels of the coefficients: larger ones have less error, but need more bits.

use super::cost::BIT;
use super::tokens::{context_of, BlockCosts};
use crate::scan::ScanStep;

pub struct Quantizer<'a> {
    pub steps: &'a [ScanStep],
    /// For the first coefficient and for all others
    pub quantizers: [i32; 2],
    /// Blocks of 32x32 have half of the scale.
    pub is_largest: bool,
    pub costs: BlockCosts<'a>,
    /// Error that is as bad as 1/512 bit
    pub lambda: f32,
    pub bit_depth: u8,
}

/// Rate in 1/512 bit and error, 64 times as large as the squared error of the samples
#[derive(Clone, Copy, Default, Debug)]
pub struct Rd {
    pub rate: u32,
    pub error: f32,
}

impl Rd {
    pub fn cost(&self, lambda: f32) -> f32 {
        self.error + self.rate as f32 * lambda
    }

    pub fn add(&mut self, other: Rd) {
        self.rate += other.rate;
        self.error += other.error;
    }
}

/// Memory for [`Quantizer::run`]
pub struct Scratch {
    levels: [i32; 1024],
    contexts: [u8; 1024],
}

impl Default for Scratch {
    fn default() -> Self {
        Scratch { levels: [0; 1024], contexts: [0; 1024] }
    }
}

/// Part of a step from which on a coefficient is rounded up, before the exact decision
const ROUND: f32 = 0.42;

/// Stores the rounded levels and returns the squared sum of the coefficients, and if there are other levels than 0.
#[inline(always)]
fn round_any(coefs: &[i32], levels: &mut [i32], factor: f32) -> (f32, bool) {
    let mut sums = [0.0; 8];
    let mut bits = [0; 8];
    for (coefs, levels) in coefs.as_chunks::<8>().0.iter().zip(levels.as_chunks_mut::<8>().0) {
        for i in 0..8 {
            let value = coefs[i].abs() as f32;
            sums[i] += value * value;
            // SAFETY: the values are far below the limits of the type. A checked conversion is much slower.
            levels[i] = unsafe { (value * factor + ROUND).to_int_unchecked() };
            bits[i] |= levels[i];
        }
    }
    (sums.iter().sum(), bits != [0; 8])
}

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2")]
fn round_avx2(coefs: &[i32], levels: &mut [i32], factor: f32) -> (f32, bool) {
    round_any(coefs, levels, factor)
}

fn round(coefs: &[i32], levels: &mut [i32], factor: f32) -> (f32, bool) {
    #[cfg(target_arch = "x86_64")]
    if is_x86_feature_detected!("avx2") {
        // SAFETY: the processor has AVX2.
        return unsafe { round_avx2(coefs, levels, factor) };
    }
    round_any(coefs, levels, factor)
}

/// What the size of a block depends on: how many levels are not 0, the sum of their logarithms, and a constant number
/// of bits. By the size of the transform, found with a linear regression over real blocks.
const SIZES: [[f32; 3]; 4] = [[0.8, 2.6, 0.9], [1.0, 2.5, 0.5], [1.4, 2.2, 0.5], [2.2, 1.7, 1.0]];

/// Returns the number of levels that are not 0, the sum of their logarithms and the squared error, relative to the
/// quantizer. `factor` is 1 / quantizer.
#[inline(always)]
fn measure_any(coefs: &[i32], factor: f32) -> [f32; 3] {
    let mut sums = [[0.0; 8]; 2];
    let mut counts = [0; 8];
    for coefs in coefs.as_chunks::<8>().0 {
        for i in 0..8 {
            let value = coefs[i].abs() as f32 * factor;
            // SAFETY: the values are far below the limits of the type. A checked conversion is much slower.
            let level: i32 = unsafe { (value + 0.35).to_int_unchecked() };
            let rounded = level as f32;
            let error = value - rounded;
            counts[i] += (level > 0) as i32;
            // The exponent of a number is its logarithm, and between two powers of two this is nearly linear.
            sums[0][i] += ((rounded + 1.0).to_bits() as i32 - (127 << 23)) as f32;
            sums[1][i] += error * error;
        }
    }
    let sum = |values: &[f32; 8]| values.iter().sum::<f32>();
    [counts.iter().sum::<i32>() as f32, sum(&sums[0]) / (1 << 23) as f32, sum(&sums[1])]
}

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2")]
fn measure_avx2(coefs: &[i32], factor: f32) -> [f32; 3] {
    measure_any(coefs, factor)
}

fn measure(coefs: &[i32], factor: f32) -> [f32; 3] {
    #[cfg(target_arch = "x86_64")]
    if is_x86_feature_detected!("avx2") {
        // SAFETY: the processor has AVX2.
        return unsafe { measure_avx2(coefs, factor) };
    }
    measure_any(coefs, factor)
}

impl Quantizer<'_> {
    /// Estimates the result of [`Quantizer::run`], but much faster.
    pub fn estimate(&self, coefs: &[i32; 1024]) -> Rd {
        let quantizer = self.quantizers[1] as f32;
        let scale = if self.is_largest { 2.0 } else { 1.0 };
        let [count, logarithms, error] = measure(&coefs[..self.steps.len()], scale / quantizer);
        let [per_level, per_logarithm, constant] = SIZES[self.steps.len().ilog2() as usize / 2 - 2];
        let bits = count * per_level + logarithms * per_logarithm + constant;
        Rd { rate: (bits * BIT as f32) as u32, error: error * 1.1 * quantizer * quantizer }
    }

    /// The value that the decoder gets for a level
    #[inline(always)]
    pub fn value(&self, level: i32, is_first: bool) -> i32 {
        (level * self.quantizers[!is_first as usize]) >> self.is_largest as u32
    }

    /// The largest levels whose values are allowed. A value can be larger than the coefficient, because it is rounded.
    fn max_levels(&self) -> [i32; 2] {
        // The specification allows more for blocks of 4x4 with 10 bits, but FFmpeg calculates them with 16 bits.
        let bits = if self.steps.len() == 16 { 8 } else { self.bit_depth };
        let max = (128 << bits) - 1;
        let scaled = if self.is_largest { 2 * max + 1 } else { max };
        self.quantizers.map(|quantizer| scaled / quantizer)
    }

    /// If an error, in the units of [`Rd`], is so small that all levels are 0
    pub fn is_negligible(&self, error: u64) -> bool {
        let limit = self.quantizers[0].min(self.quantizers[1]) as u64;
        (error * 4) <= limit * limit
    }

    /// Size of a block without any levels
    pub fn empty_size(&self, context: usize) -> u32 {
        self.costs.tokens[0][context].has_more[0]
    }

    /// Adds the number of levels and the levels to `to`. `context` belongs to the first coefficient.
    pub fn run(&self, coefs: &[i32; 1024], context: usize, to: &mut Vec<i32>, scratch: &mut Scratch) -> Rd {
        let Scratch { levels, contexts } = scratch;
        let steps = self.steps;
        let scale = if self.is_largest { 2.0 } else { 1.0 };
        let error_scale = scale * scale;
        let factors = self.quantizers.map(|quantizer| scale / quantizer as f32);
        let (all, has_levels) = round(&coefs[..steps.len()], levels, factors[1]);
        levels[0] = (coefs[0].abs() as f32 * factors[0] + ROUND) as i32;
        let max_levels = self.max_levels();

        let start = to.len();
        to.push(0);
        let first = &self.costs.tokens[0][context];
        let mut best_rate = first.has_more[0];
        let mut best_change = 0.0;
        let mut best_cost = best_rate as f32 * self.lambda;
        let position = |i: usize| steps[i].position as usize & 1023;
        let end = if has_levels { steps.len() } else { 1 };
        let Some(last) = (0..end).rev().find(|&i| levels[position(i)] != 0) else {
            return Rd { rate: best_rate, error: all * error_scale };
        };

        // `change` is the difference to the error without any coefficients.
        let (mut rate, mut change) = (0, 0.0);
        let mut costs = first;
        let mut has_zero_before = false;
        let mut count = 0;
        for i in 0..=last {
            let position = position(i);
            let mut level = levels[position].min(max_levels[(i > 0) as usize]);
            let more = if has_zero_before { 0 } else { costs.has_more[1] };
            let mut level_rate = more + self.costs.level(costs, level as u32);
            if level > 0 {
                let coef = coefs[position].abs() as f32;
                let change_with = |level: i32| {
                    let value = self.value(level, i == 0) as f32;
                    value * (value - 2.0 * coef) * error_scale
                };
                let mut level_change = change_with(level);
                let lower_rate = more + self.costs.level(costs, level as u32 - 1);
                let lower_change = change_with(level - 1);
                if lower_change + lower_rate as f32 * self.lambda < level_change + level_rate as f32 * self.lambda {
                    level -= 1;
                    level_rate = lower_rate;
                    level_change = lower_change;
                }
                change += level_change;
            }
            rate += level_rate;
            to.push(if coefs[position] < 0 { -level } else { level });
            contexts[position] = context_of(level as u32);
            has_zero_before = level == 0;
            let mut end = 0;
            if let Some(next) = steps.get(i + 1) {
                let [a, b] = next.neighbors.map(|position| contexts[position as usize & 1023]);
                costs = &self.costs.tokens[next.band as usize % 6][((1 + a as usize + b as usize) >> 1) % 6];
                end = costs.has_more[0];
            }
            if level > 0 {
                let cost = change + (rate + end) as f32 * self.lambda;
                if cost < best_cost {
                    (best_cost, best_change, best_rate) = (cost, change, rate + end);
                    count = i + 1;
                }
            }
        }
        to.truncate(start + 1 + count);
        to[start] = count as i32;
        Rd { rate: best_rate, error: (all * error_scale + best_change).max(0.0) }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::encoder::tokens::CoefCosts;
    use crate::probs::Probs;
    use crate::scan::{scan, TxType};

    #[test]
    fn values_have_enough_bits() {
        for (tx, bit_depth, max) in [(0, 10, 32767), (2, 8, 32767), (2, 10, 131071), (3, 8, 32767), (3, 10, 131071)] {
            let costs = CoefCosts::new(&Probs::default().coef, bit_depth);
            for quantizer in 4..7000 {
                let quantizer = Quantizer {
                    steps: scan(tx, TxType::Dct),
                    quantizers: [quantizer, quantizer + 1],
                    is_largest: tx == 3,
                    costs: costs.block(tx, false, false),
                    lambda: 0.0,
                    bit_depth,
                };
                let mut coefs = [0; 1024];
                coefs[..2].fill(max - 40);
                let mut levels = Vec::new();
                quantizer.run(&coefs, 0, &mut levels, &mut Scratch::default());
                let first = quantizer.value(levels[1], true);
                assert!(first <= max && first > max - 7100, "{first} for {tx} {bit_depth}");
                assert!(levels[2..].iter().all(|&level| quantizer.value(level, false) <= max));
            }
        }
    }
}
