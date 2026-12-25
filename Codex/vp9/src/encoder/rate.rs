//! Selects the quantizer, for a constant quality or for an average number of bits per second.

use super::scene::Difficulty;
use super::{Rate, Settings};
use crate::tables::AC_QUANT;

/// The size of a frame is about proportional to the step of the quantizer to the power of minus this number.
const POWER: f64 = 1.2;

/// Steps relative to the one for the frames from which no others are predicted: keyframes, the last frame of a group,
/// and those between them, by the number of divisions of the group
const KEY_STEP: f64 = 0.5;
const STEPS: [f64; 5] = [0.6, 0.75, 0.85, 0.95, 1.0];

pub struct RateControl {
    rate: Rate,
    /// Bits for each frame on average
    budget: f64,
    samples: f64,
    /// Difference between the bits that should have been used and those that were
    saved: f64,
    /// How many bits keyframes and others need, compared to the estimate
    factors: [f64; 2],
    /// Step of the quantizer for the current group
    step: f64,
    depth: usize,
}

impl RateControl {
    pub fn new(settings: &Settings, samples: usize, bit_depth: u8) -> Self {
        let budget = match settings.rate {
            Rate::Average(bits) => bits as f64 / settings.frame_rate.max(0.1),
            _ => 0.0,
        };
        let depth = (bit_depth as usize - 8) / 2;
        let step = match settings.rate {
            Rate::Quality(index) => AC_QUANT[depth][index.max(1) as usize] as f64,
            _ => 0.0,
        };
        RateControl { rate: settings.rate, budget, samples: samples as f64, saved: 0.0, factors: [1.0; 2], step, depth }
    }

    fn estimate(&self, difficulty: &Difficulty, is_key: bool) -> f64 {
        let difference = if is_key { difficulty.intra } else { difficulty.inter };
        self.samples * (difference as f64 + 2.0) * if is_key { 1.0 } else { 0.2 }
    }

    /// Selects the step for the next frames, the first one can be a keyframe.
    pub fn start_group(&mut self, frames: &[Difficulty], is_key: bool) {
        if !matches!(self.rate, Rate::Average(_)) {
            return;
        }
        let sizes = |(i, frame): (usize, &Difficulty)| {
            let is_key = is_key && i == 0;
            self.estimate(frame, is_key) * self.factors[!is_key as usize]
        };
        let size: f64 = frames.iter().enumerate().map(sizes).sum();
        // A difference is corrected within two seconds. A keyframe gets the bits of many frames.
        let count = frames.len() as f64;
        let share = if is_key { count.max(8.0) } else { count };
        let target = (self.budget * share + self.saved * (share / 60.0).min(1.0)).max(self.budget * share * 0.2);
        let scale = (1 << (2 * self.depth)) as f64;
        let step = (size / target).powf(1.0 / POWER) * scale;
        let table = &AC_QUANT[self.depth];
        let mut step = step.clamp(table[1] as f64, table[255] as f64);
        if self.step > 0.0 && !is_key {
            step = step.clamp(self.step / 1.6, self.step * 1.6);
        }
        self.step = step;
    }

    /// `level` is the number of divisions of the group, or nothing for a keyframe.
    pub fn quantizer(&self, level: Option<usize>, is_last_level: bool) -> i32 {
        let factor = match level {
            None => KEY_STEP,
            Some(_) if is_last_level => 1.0,
            Some(level) => STEPS[level.min(4)],
        };
        let wanted = self.step * factor;
        let table = &AC_QUANT[self.depth];
        table.partition_point(|&step| (step as f64) < wanted).clamp(1, 255) as i32
    }

    /// Learns from the size of a group, or of a keyframe.
    pub fn end_group(&mut self, frames: &[Difficulty], is_key: bool, bytes: usize) {
        let bits = bytes as f64 * 8.0;
        self.saved += self.budget * frames.len() as f64 - bits;
        let scale = (1 << (2 * self.depth)) as f64;
        let size: f64 = frames.iter().map(|frame| self.estimate(frame, is_key)).sum();
        let factor = &mut self.factors[!is_key as usize];
        let new = bits * (self.step / scale).powf(POWER) / size;
        *factor = (*factor * new).sqrt();
    }
}
