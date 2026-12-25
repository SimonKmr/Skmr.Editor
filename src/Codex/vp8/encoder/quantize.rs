//! Rounds coefficients so that the sum of errors and bits becomes small.

use crate::tokens::{BlockFactors, ZIGZAG};

use super::cost::{PositionCosts, MAX_LEVEL};

/// How many bits an error is worth. Costs are errors of pixels squared, times 2^14.
#[derive(Clone, Copy, Default)]
pub struct Lambda {
    /// For squared errors, per 256th of a bit
    squared: u64,
    /// For sums of absolute differences, times 256
    absolute: u64,
}

impl Lambda {
    /// `factor` is the one of the AC coefficients of Y.
    pub fn new(factor: i32, strength: f64) -> Lambda {
        // Coefficients have twice the size of an error
        let step = factor as f64 / 2.0;
        let lambda = strength * step * step;
        Lambda { squared: (lambda * 64.0).round().max(1.0) as u64, absolute: (lambda.sqrt() * 256.0).round() as u64 }
    }

    #[inline(always)]
    pub fn cost(self, error: u32, bits: u32) -> u64 {
        ((error as u64) << 14) + bits as u64 * self.squared
    }

    /// The cost for `metrics::satd` and `metrics::sad`, in another unit
    #[inline(always)]
    pub fn rough_cost(self, difference: u32, bits: u32) -> u64 {
        ((difference as u64) << 8) + ((bits as u64 * self.absolute) >> 8)
    }
}

/// What a block needs besides its coefficients
pub struct BlockSettings<'a> {
    pub factors: BlockFactors,
    pub costs: &'a [[PositionCosts; 3]; 17],
    /// 1 if DC is stored somewhere else
    pub first: usize,
    /// By how many bits squared errors of coefficients are larger than the ones of pixels
    pub scale: u32,
    pub lambda: Lambda,
    /// For rounding without trying combinations
    pub quick: Option<&'a QuickFactors>,
}

/// Rounds towards zero, because small coefficients need more bits than they are worth. DC and then the others
#[derive(Clone, Copy)]
pub struct QuickFactors {
    factors: [i16; 2],
    /// 65536 divided by the factors
    inverse: [u16; 2],
    /// Added before the division
    rounding: [u16; 2],
}

/// Values of several blocks and what the decoder gets, in the order of `Blocks`
pub struct Rounded<const N: usize> {
    pub levels: [[i16; N]; 16],
    pub output: [[i16; N]; 16],
    /// Not 0 for the blocks which have any coefficient
    pub any: [i16; N],
}

impl QuickFactors {
    pub fn new(factors: BlockFactors, rounding: f64) -> Self {
        let factors = [factors.dc, factors.ac];
        QuickFactors {
            factors: factors.map(|factor| factor as i16),
            inverse: factors.map(|factor| (65535 / factor + 1) as u16),
            rounding: factors.map(|factor| (factor as f64 * rounding) as u16),
        }
    }

    /// Rounds N blocks at the same time.
    #[inline]
    pub fn round<const N: usize>(&self, input: &[[i16; N]; 16], first: usize) -> Rounded<N> {
        let mut result = Rounded { levels: [[0; N]; 16], output: [[0; N]; 16], any: [0; N] };
        for (i, input) in input.iter().enumerate().skip(first) {
            let kind = (i > 0) as usize;
            let (factor, inverse, rounding) = (self.factors[kind], self.inverse[kind], self.rounding[kind]);
            for (lane, &value) in input.iter().enumerate() {
                let sum = value.unsigned_abs().saturating_add(rounding);
                let size = (((sum as u32 * inverse as u32) >> 16) as i16).min(MAX_LEVEL as i16);
                let sign = value >> 15;
                let level = (size ^ sign) - sign;
                result.levels[i][lane] = level;
                result.output[i][lane] = level.wrapping_mul(factor);
                result.any[lane] |= level;
            }
        }
        result
    }
}

impl BlockSettings<'_> {
    /// Finds the best values with all combinations of the two nearest ones and zero.
    ///
    /// `levels` are in the order of the scan, `output` is what the decoder gets. Both must be 0 before.
    /// Returns the position after the last value and the number of bits.
    pub fn quantize(&self, input: &[i16; 16], context: usize, levels: &mut [i16; 16], output: &mut [i16; 16]) -> (u8, u32) {
        if let Some(factors) = self.quick {
            let rounded = factors.round::<1>(&input.map(|value| [value]), self.first);
            let (found, restored) = (rounded.levels.map(|value| value[0]), rounded.output.map(|value| value[0]));
            return self.choose(input, &found, &restored, context, levels, output);
        }
        let first = self.first;
        let factor = |i: usize| if i == 0 { self.factors.dc } else { self.factors.ac };
        let mut nearest = [0i32; 16];
        let mut last = None;
        for i in first..16 {
            let size = (input[ZIGZAG[i] as usize] as i32).abs();
            nearest[i] = (size + factor(i) / 2) / factor(i);
            if nearest[i] > 0 {
                last = Some(i);
            }
        }
        let empty_bits = self.costs[first][context].end as u32;
        let Some(last) = last else { return (0, empty_bits) };

        // For every context of the next position the cheapest way to get there. Costs are relative to an empty block.
        const NEVER: i64 = i64::MAX / 2;
        let lambda = self.lambda.squared as i64;
        let mut ways = [NEVER; 3];
        ways[context] = 0;
        let mut steps = [[(0u8, 0i16); 3]; 16];
        let mut best = (empty_bits as i64 * lambda, None);
        for i in first..=last {
            let size = (input[ZIGZAG[i] as usize] as i32).abs() as i64;
            let high = nearest[i].min(MAX_LEVEL);
            // Large values never become zero
            let choices = [high, (high - 1).max(0), 0];
            let choices = match high {
                0 => &choices[..1],
                2 => &choices[..],
                _ => &choices[..2],
            };
            let mut next = [NEVER; 3];
            for (context, &way) in ways.iter().enumerate() {
                if way == NEVER {
                    continue;
                }
                let costs = &self.costs[i][context];
                let more = if context > 0 || i == first { costs.more as i64 } else { 0 };
                for &level in choices {
                    let value = (level * factor(i)) as i64;
                    let error = value * value - 2 * value * size;
                    let cost = way + (more + costs.level(level) as i64) * lambda + ((error << 14) >> self.scale);
                    let to = level.min(2) as usize;
                    if cost < next[to] {
                        next[to] = cost;
                        steps[i][to] = (context as u8, level as i16);
                    }
                }
            }
            ways = next;
            for context in [1, 2] {
                let cost = ways[context] + self.costs[i + 1][context].end as i64 * lambda;
                if cost < best.0 {
                    best = (cost, Some((i, context)));
                }
            }
        }

        let Some((last, mut context)) = best.1 else { return (0, empty_bits) };
        let mut bits = self.costs[last + 1][context].end as u32;
        for i in (first..=last).rev() {
            let (before, level) = steps[i][context];
            context = before as usize;
            let costs = &self.costs[i][context];
            bits += costs.level(level as i32) + if context > 0 || i == first { costs.more as u32 } else { 0 };
            let position = ZIGZAG[i] as usize;
            let level = if input[position] < 0 { -level } else { level };
            levels[i] = level;
            output[position] = (level as i32 * factor(i)) as i16;
        }
        (last as u8 + 1, bits)
    }

    /// The same as `quantize` with values that are already rounded, `found` and `restored` are not in the order of the scan.
    /// If the block is better without all of them, it gets none.
    pub fn choose(
        &self,
        input: &[i16; 16],
        found: &[i16; 16],
        restored: &[i16; 16],
        mut context: usize,
        levels: &mut [i16; 16],
        output: &mut [i16; 16],
    ) -> (u8, u32) {
        let empty_bits = self.costs[self.first][context].end as u32;
        let mut remaining = found.iter().map(|&level| (level != 0) as u32).sum::<u32>();
        if remaining == 0 {
            return (0, empty_bits);
        }
        let mut bits = 0;
        let mut end = self.first;
        let mut is_after_zero = false;
        while remaining > 0 {
            let level = found[ZIGZAG[end] as usize];
            let size = level.unsigned_abs();
            let costs = &self.costs[end][context];
            bits += costs.level(size as i32) + if is_after_zero { 0 } else { costs.more as u32 };
            context = size.min(2) as usize;
            is_after_zero = level == 0;
            remaining -= !is_after_zero as u32;
            levels[end] = level;
            end += 1;
        }
        bits += self.costs[end][context].end as u32;
        let gain: i32 = input.iter().zip(restored).map(|(&a, &b)| b as i32 * (2 * a as i32 - b as i32)).sum();
        if self.lambda.cost((gain >> self.scale).max(0) as u32, empty_bits) <= self.lambda.cost(0, bits) {
            *levels = [0; 16];
            return (0, empty_bits);
        }
        *output = *restored;
        (end as u8, bits)
    }
}
