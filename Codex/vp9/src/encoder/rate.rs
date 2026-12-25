//! Selects the quantizer, for a constant quality or for an average number of bits per second.

use super::scene::Difficulty;
use super::{Rate, Settings};
use crate::tables::AC_QUANT;

/// What a frame is used for: a keyframe, or how often the group was divided until this frame. The last kind are those
/// from which no others are predicted.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Kind(usize);

const KINDS: usize = 6;

impl Kind {
    pub const KEY: Kind = Kind(0);
    pub const LAST: Kind = Kind(KINDS - 1);

    pub fn level(level: usize) -> Self {
        Kind(1 + level.min(KINDS - 3))
    }
}

/// Steps of the quantizer relative to the one for the last kind
const STEPS: [f64; KINDS] = [0.4, 0.4, 0.6, 0.75, 0.9, 1.0];

/// Bits for each sample with the step `USUAL_STEP`, on average for a few videos
const SIZES: [f64; KINDS] = [1.0, 0.4, 0.15, 0.1, 0.07, 0.05];
const USUAL_STEP: f64 = 60.0;

/// Parts of the frames in a normal group
const SHARES: [f64; KINDS] = [0.0, 0.0625, 0.0625, 0.125, 0.25, 0.5];

/// In how many frames a difference from the average is corrected. Less if there are many short scenes.
const HORIZON: std::ops::RangeInclusive<f64> = 20.0..=120.0;

/// Frames that are still to be coded
#[derive(Clone, Copy)]
struct Planned {
    kind: Kind,
    weight: f64,
    count: f64,
}

pub struct RateControl {
    /// Without it the step is constant.
    budget: Option<f64>,
    samples: f64,
    keyframe_interval: f64,
    since_key: f64,
    /// Expected distance between keyframes, in the limits of [`HORIZON`]
    horizon: f64,
    /// Difference between the bits that should have been used and those that were
    saved: f64,
    /// Bits for each sample, updated after each frame
    sizes: [f64; KINDS],
    /// Logarithms of the last step and size
    last: [Option<(f64, f64)>; KINDS],
    /// The size is proportional to the step to the power of minus this number.
    power: f64,
    /// Bits for the rest of the group
    target: f64,
    planned: Vec<Planned>,
    /// For the last kind of frames
    step: f64,
    table: &'static [i32; 256],
    /// Of the steps, compared to 8 bits
    scale: f64,
}

impl RateControl {
    pub fn new(settings: &Settings, samples: usize, bit_depth: u8) -> Self {
        let table = &AC_QUANT[(bit_depth as usize - 8) / 2];
        let scale = (1 << (bit_depth - 8)) as f64;
        let (budget, step) = match settings.rate {
            Rate::Average(bits) => (Some((bits as f64 / settings.frame_rate.max(0.1)).max(1.0)), USUAL_STEP),
            Rate::Quality(index) => (None, table[index.max(1) as usize] as f64 / scale),
        };
        RateControl {
            budget,
            samples: samples as f64,
            keyframe_interval: settings.keyframe_interval as f64,
            since_key: 0.0,
            horizon: *HORIZON.end(),
            saved: 0.0,
            sizes: SIZES,
            last: [None; KINDS],
            power: 1.5,
            target: 0.0,
            planned: Vec::new(),
            step,
            table,
            scale,
        }
    }

    fn weight(kind: Kind, difficulty: &Difficulty) -> f64 {
        (if kind == Kind::KEY { difficulty.detail / 60.0 + 0.01 } else { (difficulty.inter + 2.0) / 25.0 }) as f64
    }

    /// Bits for some frames, if the step is `step` for the last kind of frames
    fn size(&self, planned: &Planned, step: f64) -> f64 {
        let step = step * STEPS[planned.kind.0];
        let size = self.sizes[planned.kind.0] * planned.weight * (step / USUAL_STEP).powf(-self.power);
        // An empty frame has some bits too.
        size.min(8.0) * self.samples * planned.count + 100.0 * planned.count
    }

    /// Finds the step with which the planned frames have the wanted size.
    fn solve(&self, target: f64) -> f64 {
        let (mut min, mut max) = (4.0f64, self.table[255] as f64 / self.scale / STEPS[0]);
        for _ in 0..20 {
            let middle = (min * max).sqrt();
            let size: f64 = self.planned.iter().map(|planned| self.size(planned, middle)).sum();
            if size > target {
                min = middle;
            } else {
                max = middle;
            }
        }
        max
    }

    /// Before a keyframe. The first frame is the keyframe, the others are those which are already known after it.
    pub fn start_key(&mut self, frames: &[Difficulty]) {
        let Some(budget) = self.budget else { return };
        if self.since_key > 0.0 {
            self.horizon = ((self.horizon + self.since_key) / 2.0).clamp(*HORIZON.start(), *HORIZON.end());
        }
        self.since_key = 1.0;
        let count = self.horizon.min(self.keyframe_interval).max(frames.len() as f64);
        let others = &frames[1..];
        let weights: f64 = others.iter().map(|frame| Self::weight(Kind::LAST, frame)).sum();
        let weight = if others.is_empty() { 0.5 } else { weights / others.len() as f64 };
        self.planned =
            (1..KINDS).map(|i| Planned { kind: Kind(i), weight, count: SHARES[i] * (count - 1.0) }).collect();
        self.planned.push(Planned { kind: Kind::KEY, weight: Self::weight(Kind::KEY, &frames[0]), count: 1.0 });
        self.target = (budget * count + self.saved).max(budget * count * 0.3);
        self.step = self.solve(self.target);
    }

    /// Before other frames, in the order in which they are coded
    pub fn start_group(&mut self, frames: impl Iterator<Item = (Kind, Difficulty)>) {
        let Some(budget) = self.budget else { return };
        self.planned = frames.map(|(kind, d)| Planned { kind, weight: Self::weight(kind, &d), count: 1.0 }).collect();
        // The frames of a group are not coded in their order, so the sum of the differences is more useful.
        let count = self.planned.len() as f64;
        let weight = self.planned.iter().map(|planned| planned.weight).sum::<f64>() / count.max(1.0);
        self.planned.iter_mut().for_each(|planned| planned.weight = weight);
        self.planned.reverse();
        let left = (self.horizon - self.since_key).max(self.horizon / 3.0);
        self.target = (budget + self.saved / left).max(budget * 0.2) * count;
        self.step = self.solve(self.target).clamp(self.step / 2.0, self.step * 2.0);
        self.since_key += count;
    }

    pub fn quantizer(&self, kind: Kind) -> i32 {
        let wanted = self.step * STEPS[kind.0] * self.scale;
        self.table.partition_point(|&step| (step as f64) < wanted).clamp(1, 255) as i32
    }

    /// If the size of a frame is so wrong that it should be coded again, with the quantizer that was found then.
    pub fn is_wrong(&mut self, bytes: usize) -> bool {
        let (Some(_), Some(planned)) = (self.budget, self.planned.last()) else { return false };
        let kind = planned.kind;
        let bits = bytes as f64 * 8.0;
        let before = self.quantizer(kind);
        let estimate = self.size(planned, self.table[before as usize] as f64 / self.scale / STEPS[kind.0]);
        let is_too_small = kind == Kind::KEY && bits < 0.6 * estimate;
        if !is_too_small && (bits < 1.6 * estimate || bits < 0.3 * self.target) {
            return false;
        }
        self.learn(bytes);
        let step = self.solve(self.target);
        // Nearly the same quantizer again is not worth it.
        let ratio = step / self.step;
        self.step = step;
        self.quantizer(kind) != before && !(0.85..1.18).contains(&ratio)
    }

    /// After a frame was coded, with the size of it
    pub fn end_frame(&mut self, bytes: usize) {
        let Some(budget) = self.budget else { return };
        let bits = bytes as f64 * 8.0;
        self.saved += budget - bits;
        self.learn(bytes);
        self.planned.pop();
        if !self.planned.is_empty() {
            self.target -= bits;
            let least = budget * 0.2 * self.planned.len() as f64;
            self.step = self.solve(self.target.max(least)).clamp(self.step / 1.3, self.step * 1.3);
        }
    }

    fn learn(&mut self, bytes: usize) {
        let Some(planned) = self.planned.last().copied() else { return };
        let kind = planned.kind.0;
        let quantizer = self.table[self.quantizer(planned.kind) as usize] as f64 / self.scale;
        let bits = (bytes as f64 * 8.0 - 100.0).max(20.0);
        let ratio = bits / (self.size(&planned, quantizer / STEPS[kind]) - 100.0);
        let (step, size) = (quantizer.ln(), (bits / planned.weight).ln());
        let factor = if let Some((last_step, last_size)) = self.last[kind] {
            if (step - last_step).abs() > 0.15 {
                let power = (last_size - size) / (step - last_step);
                self.power = 0.6 * self.power + 0.4 * power.clamp(0.4, 4.0);
            }
            ratio.powf(0.7)
        } else {
            for i in 1..KINDS {
                if self.last[i].is_none() && i != kind {
                    self.sizes[i] *= ratio.clamp(0.1, 10.0).sqrt();
                }
            }
            ratio
        };
        self.last[kind] = Some((step, size));
        self.sizes[kind] = (self.sizes[kind] * factor).clamp(1e-5, 100.0);
    }
}
