//! Chooses the QP of every picture.

use super::{Rate, Settings};

/// How much of the difference in complexity is compensated with more bits. With 1 every picture would get the same QP.
const COMPRESSION: f64 = 0.6;
/// Seconds after which a wrong size is compensated
const WINDOW: f64 = 2.0;
/// Seconds of the video of which a keyframe can use all bits: the first one, and any other
const FIRST_KEYFRAME: f64 = 0.5;
const KEYFRAME: f64 = 0.8;

pub struct RateControl {
    rate: Rate,
    pixels: f64,
    /// Bits per picture
    target: f64,
    frame_rate: f64,
    /// Average complexity of the last pictures
    complexity: f64,
    /// Sum of size times step divided by complexity, and of the bits that were wanted. Old pictures count less.
    used: f64,
    wanted: f64,
    /// All bits, and how many there should be
    total: f64,
    total_wanted: f64,
    /// Of pictures that are not keyframes
    last_step: Option<f64>,
    /// Largest distance between keyframes
    interval: f64,
    /// Complexity and `guess` factor of keyframes
    keyframe: (f64, f64),
    /// Bits per picture that are kept for keyframes
    reserve: f64,
    /// Bits of all keyframes but the first one
    keyframe_bits: f64,
}

fn step(qp: f64) -> f64 {
    2f64.powf((qp - 4.0) / 6.0)
}

fn qp(step: f64) -> f64 {
    step.log2() * 6.0 + 4.0
}

/// Quantizer step with which a picture would have about this size. The factor was measured with a few videos and QP 30. This is only
/// used until the real sizes are known.
fn guess(complexity: f64, bits: f64, factor: f64) -> f64 {
    step(30.0) * (factor * complexity.max(0.01).powf(1.5) / bits).powf(1.0 / 1.3)
}

impl RateControl {
    pub fn new(settings: &Settings, pixels: usize) -> Self {
        let frame_rate = settings.frame_rate();
        let target = if let Rate::Average(bits) = settings.rate { (bits as f64 / frame_rate).max(1.0) } else { 1.0 };
        let pixels = pixels.max(1) as f64;
        RateControl { rate: settings.rate, pixels, target, frame_rate, complexity: 0.0, used: 0.0, wanted: 0.0, total: 0.0, total_wanted: 0.0, last_step: None,
            interval: settings.keyframe_interval.max(1) as f64, keyframe: (0.0, 0.12), reserve: 0.0, keyframe_bits: 0.0 }
    }

    fn weight(&self) -> f64 {
        self.complexity.max(0.001).powf(1.0 - COMPRESSION)
    }

    /// QP for a keyframe. The complexities are for one sample.
    pub fn keyframe(&mut self, complexity: f64) -> f64 {
        if let Rate::Quality(quality) = self.rate {
            return quality.min(51) as f64;
        }
        self.keyframe.0 = complexity;
        let limit = |seconds: f64| {
            // With short distances most of the bits are for the keyframes.
            let pictures = (self.frame_rate * seconds).max(4.0).min((self.interval + 1.0) / 2.0);
            guess(complexity, self.target * pictures / self.pixels, self.keyframe.1)
        };
        let next = match self.last_step {
            Some(last) => last.max(limit(KEYFRAME)),
            None => limit(FIRST_KEYFRAME) * self.correction(),
        };
        qp(next.clamp(step(8.0), step(51.0)))
    }

    /// Larger than 1 if too many bits were used
    fn correction(&self) -> f64 {
        let buffer = self.target * self.frame_rate * WINDOW * (self.total_wanted / self.target / self.frame_rate).sqrt().max(1.0);
        (1.0 + (self.total - self.total_wanted) / buffer).clamp(0.5, 2.0)
    }

    /// QP for the next group of pictures, with the average of its complexities.
    pub fn next(&mut self, complexity: f64) -> f64 {
        if let Rate::Quality(quality) = self.rate {
            return quality.min(51) as f64;
        }
        if self.last_step.is_none() {
            self.complexity = complexity;
            self.wanted = self.target - self.reserve;
            self.used = self.wanted * guess(complexity, self.wanted / self.pixels, 0.015) / self.weight();
        } else {
            self.complexity = 0.5 * self.complexity + 0.5 * complexity;
        }
        let mut next = self.weight() * self.used / self.wanted;
        next *= self.correction();
        if let Some(last) = self.last_step {
            next = next.clamp(last * 0.5, last * 2.0);
        }
        next = next.clamp(step(8.0), step(51.0));
        self.last_step = Some(next);
        qp(next)
    }

    /// Has to be called after every picture with the result of `next`. Keyframes say nothing about the size of other pictures.
    pub fn add(&mut self, bits: f64, qp: f64, is_keyframe: bool) {
        const FADE: f64 = 0.98;
        if is_keyframe {
            let (complexity, factor) = &mut self.keyframe;
            let real = bits / self.pixels * (step(qp) / step(30.0)).powf(1.3) / complexity.max(0.01).powf(1.5);
            *factor = (*factor * real).sqrt();
            // There can be more of them than the interval says.
            let pictures = self.total_wanted / self.target;
            if pictures > 0.0 {
                self.keyframe_bits += bits;
            }
            self.reserve = (bits / self.interval).max(self.keyframe_bits / (pictures + self.frame_rate)).min(0.6 * self.target);
        } else {
            self.used = self.used * FADE + bits * step(qp) / self.weight();
            self.wanted = self.wanted * FADE + self.target - self.reserve;
        }
        self.total += bits;
        self.total_wanted += self.target;
    }
}
