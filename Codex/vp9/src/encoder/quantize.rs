//! Decides about the levels of the coefficients: larger ones have less error, but need more bits.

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

/// Stores the rounded levels and returns the squared sum of the coefficients.
#[inline(always)]
fn round_any(coefs: &[i32], levels: &mut [i32], factor: f32) -> f32 {
    let mut sums = [0.0; 8];
    for (coefs, levels) in coefs.as_chunks::<8>().0.iter().zip(levels.as_chunks_mut::<8>().0) {
        for i in 0..8 {
            let value = coefs[i].abs() as f32;
            sums[i] += value * value;
            levels[i] = (value * factor + 0.5) as i32;
        }
    }
    sums.iter().sum()
}

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2")]
fn round_avx2(coefs: &[i32], levels: &mut [i32], factor: f32) -> f32 {
    round_any(coefs, levels, factor)
}

fn round(coefs: &[i32], levels: &mut [i32], factor: f32) -> f32 {
    #[cfg(target_arch = "x86_64")]
    if is_x86_feature_detected!("avx2") {
        // SAFETY: the processor has AVX2.
        return unsafe { round_avx2(coefs, levels, factor) };
    }
    round_any(coefs, levels, factor)
}

impl Quantizer<'_> {
    /// The value that the decoder gets for a level
    #[inline(always)]
    pub fn value(&self, level: i32, is_first: bool) -> i32 {
        (level * self.quantizers[!is_first as usize]) >> self.is_largest as u32
    }

    /// Adds the number of levels and the levels to `to`. `context` belongs to the first coefficient.
    pub fn run(&self, coefs: &[i32; 1024], context: usize, to: &mut Vec<i32>, scratch: &mut Scratch) -> Rd {
        let Scratch { levels, contexts } = scratch;
        let steps = self.steps;
        let scale = if self.is_largest { 2.0 } else { 1.0 };
        let error_scale = scale * scale;
        let factors = self.quantizers.map(|quantizer| scale / quantizer as f32);
        let all = round(&coefs[..steps.len()], levels, factors[1]);
        levels[0] = (coefs[0].abs() as f32 * factors[0] + 0.5) as i32;

        let start = to.len();
        to.push(0);
        let first = &self.costs.tokens[0][context];
        let mut best_rate = first.has_more[0];
        let mut best_change = 0.0;
        let mut best_cost = best_rate as f32 * self.lambda;
        let position = |i: usize| steps[i].position as usize & 1023;
        let Some(last) = (0..steps.len()).rev().find(|&i| levels[position(i)] != 0) else {
            return Rd { rate: best_rate, error: all * error_scale };
        };

        // `change` is the difference to the error without any coefficients.
        let (mut rate, mut change) = (0, 0.0);
        let mut costs = first;
        let mut has_zero_before = false;
        let mut count = 0;
        for i in 0..=last {
            let position = position(i);
            let mut level = levels[position];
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
