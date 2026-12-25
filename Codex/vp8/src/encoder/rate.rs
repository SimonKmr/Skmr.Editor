//! Chooses the quantizer of every frame.

use crate::tables::AC_QUANT;

use super::frame::Kind;
use super::{Rate, Settings, Speed};

/// Keyframes and golden frames are used longer than others, so that errors in them cost more.
fn boost(kind: Kind) -> f64 {
    match kind {
        Kind::Key => 0.6,
        Kind::Golden => 0.6,
        Kind::Normal => 1.0,
    }
}

/// After how many seconds a frame that was too large should be compensated
const WINDOW: f64 = 3.0;
/// How many times more bits than an average frame a keyframe should get
const KEY_SHARE: f64 = 10.0;

/// The size of a frame is about its complexity divided by the step between two coefficients.
pub struct RateControl {
    rate: Rate,
    /// Bits per frame
    target: f64,
    frame_rate: f64,
    key_complexity: f64,
    /// Average of the other frames, without their boost
    complexity: f64,
    /// Whether a second try would take too much time
    is_realtime: bool,
    /// Whether the values above are only guessed
    is_unknown: bool,
    /// Bits that were used too much
    debt: f64,
    /// Step of the last frame that was not a keyframe, without its boost
    last_step: Option<f64>,
}

impl RateControl {
    pub fn new(settings: &Settings) -> Self {
        let frame_rate = if settings.frame_rate > 0.0 { settings.frame_rate.min(1000.0) } else { 30.0 };
        let target = match settings.rate {
            Rate::Average(bits) => (bits as f64 / frame_rate).max(1.0),
            Rate::Quality(_) => 1.0,
        };
        RateControl {
            rate: settings.rate,
            target,
            frame_rate,
            key_complexity: 1.0,
            complexity: 1.0,
            is_realtime: settings.speed == Speed::Realtime,
            is_unknown: true,
            debt: 0.0,
            last_step: None,
        }
    }

    pub fn set_size(&mut self, pixels: usize) {
        self.key_complexity = pixels as f64 * 15.0;
        self.complexity = pixels as f64 * 1.5;
        self.is_unknown = true;
        self.last_step = None;
    }

    /// The distance between two values of a coefficient
    fn step(&self, kind: Kind) -> f64 {
        match (self.rate, kind) {
            (Rate::Quality(quantizer), _) => AC_QUANT[quantizer.min(127) as usize] as f64 * boost(kind),
            (Rate::Average(_), Kind::Key) => {
                let correction = (1.0 - self.debt / (self.target * self.frame_rate * WINDOW)).clamp(0.5, 1.5);
                let step = self.key_complexity / (self.target * KEY_SHARE * correction);
                // A keyframe that is much better or worse than the frames before is not useful
                self.last_step.map_or(step, |last| step.clamp(last * 0.4, last))
            }
            (Rate::Average(_), _) => {
                let correction = (1.0 - self.debt / (self.target * self.frame_rate * WINDOW)).clamp(0.3, 2.0);
                let step = self.complexity / (self.target * correction);
                self.last_step.map_or(step, |last| step.clamp(last * 0.75, last * 1.33)) * boost(kind)
            }
        }
    }

    pub fn quantizer(&self, kind: Kind) -> u8 {
        nearest_quantizer(self.step(kind))
    }

    /// Adds a finished frame. Returns whether it has to be coded again because its size is far from what was expected,
    /// which is only possible for the first keyframe.
    pub fn add(&mut self, kind: Kind, quantizer: u8, size: usize) -> bool {
        if let Rate::Quality(_) = self.rate {
            return false;
        }
        let bits = size as f64 * 8.0;
        let step = AC_QUANT[quantizer as usize] as f64;
        if kind == Kind::Key {
            self.key_complexity = bits * step;
            if std::mem::take(&mut self.is_unknown) {
                // The size of noise is nearly the same in all frames. It is better to start too small, because the following
                // frames repair that, but one that is much too large would also take too long.
                self.complexity = self.key_complexity / if self.is_realtime { 2.0 } else { 10.0 };
                let expected = self.target * KEY_SHARE;
                let limit = if self.is_realtime { 4.0 } else { 1.5 };
                if !(expected / limit..expected * limit).contains(&bits) && nearest_quantizer(self.step(kind)) != quantizer {
                    return true;
                }
            }
        } else {
            let weight = if self.last_step.is_none() { 0.5 } else { 0.1 };
            self.complexity += (bits * step - self.complexity) * weight;
            self.last_step = Some((step / boost(kind)).max(1.0));
        }
        // One extreme frame must not change the quality for minutes
        let limit = self.target * self.frame_rate * WINDOW;
        self.debt = (self.debt + bits - self.target).clamp(-limit, limit * 2.0);
        false
    }
}

fn nearest_quantizer(step: f64) -> u8 {
    let next = AC_QUANT.partition_point(|&factor| (factor as f64) < step).min(127);
    let is_before_nearer = next > 0 && step - (AC_QUANT[next - 1] as f64) < AC_QUANT[next] as f64 - step;
    (next - is_before_nearer as usize) as u8
}
