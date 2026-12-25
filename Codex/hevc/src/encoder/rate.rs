//! Chooses the QP of every picture.

use super::{Rate, Settings};

/// How much of the difference in complexity is compensated with more bits. With 1 every picture would get the same QP.
const COMPRESSION: f64 = 0.6;
/// Seconds after which a wrong size is compensated
const WINDOW: f64 = 2.0;

pub struct RateControl {
    rate: Rate,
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
    last_step: Option<f64>,
}

fn step(qp: f64) -> f64 {
    2f64.powf((qp - 4.0) / 6.0)
}

fn qp(step: f64) -> f64 {
    step.log2() * 6.0 + 4.0
}

impl RateControl {
    pub fn new(settings: &Settings) -> Self {
        let frame_rate = settings.frame_rate();
        let target = if let Rate::Average(bits) = settings.rate { (bits as f64 / frame_rate).max(1.0) } else { 1.0 };
        RateControl { rate: settings.rate, target, frame_rate, complexity: 0.0, used: 0.0, wanted: 0.0, total: 0.0, total_wanted: 0.0, last_step: None }
    }

    fn weight(&self) -> f64 {
        self.complexity.max(1.0).powf(1.0 - COMPRESSION)
    }

    /// QP for the next group of pictures. The complexities are the average of its pictures and the one of the first picture.
    pub fn next(&mut self, complexity: f64, pixels: usize) -> f64 {
        let Rate::Average(_) = self.rate else {
            let Rate::Quality(quality) = self.rate else { return 30.0 };
            return quality.min(51) as f64;
        };
        self.complexity = if self.last_step.is_none() { complexity } else { 0.5 * self.complexity + 0.5 * complexity };
        if self.last_step.is_none() {
            // A guess that is soon replaced by real values: bits for a certain step
            let bits = 2.0 * (complexity * pixels as f64).sqrt() * 0.15;
            self.used = bits * step(30.0) / self.weight();
            self.wanted = self.target;
        }
        let mut next = self.weight() * self.used / self.wanted;
        let buffer = self.target * self.frame_rate * WINDOW * (self.total_wanted / self.target / self.frame_rate).sqrt().max(1.0);
        next *= (1.0 + (self.total - self.total_wanted) / buffer).clamp(0.5, 2.0);
        if let Some(last) = self.last_step {
            next = next.clamp(last * 0.63, last * 1.6);
        }
        next = next.clamp(step(8.0), step(51.0));
        self.last_step = Some(next);
        qp(next)
    }

    /// Has to be called after every picture with the QP that was used for it. `share` is how large it normally is, compared to others.
    pub fn add(&mut self, bits: f64, qp: f64) {
        const FADE: f64 = 0.99;
        self.used = self.used * FADE + bits * step(qp) / self.weight();
        self.wanted = self.wanted * FADE + self.target;
        self.total += bits;
        self.total_wanted += self.target;
    }
}
