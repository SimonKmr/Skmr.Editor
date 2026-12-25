//! Writes the header of a frame, and decides which probabilities it changes.

use crate::coeff_tables::COEFF_UPDATE_PROBS;
use crate::header::{FilterDeltas, Probs};
use crate::tables::{MvProbs, MV_UPDATE_PROBS};

use super::bits::BoolWriter;
use super::cost::bit_cost;
use super::syntax::{Count, Counter, ModeProbs};

pub struct HeaderSettings {
    pub quantizer: u8,
    pub filter_level: u8,
    /// How many partitions with coefficients there are, as power of two
    pub partition_bits: u32,
    /// The frame replaces golden, whose old picture becomes altref.
    pub is_golden: bool,
    /// Only for keyframes, other frames use the ones of the keyframe
    pub filter_deltas: FilterDeltas,
}

/// The best probability of a 0
pub fn best_prob([zeros, ones]: Count) -> u8 {
    let total = (zeros as u64 + ones as u64).max(1);
    ((zeros as u64 * 256 + total / 2) / total).clamp(1, 255) as u8
}

fn size(count: Count, prob: u8) -> u64 {
    count[0] as u64 * bit_cost(prob, false) as u64 + count[1] as u64 * bit_cost(prob, true) as u64
}

/// Whether changing a probability with `bits` makes the frame smaller, `update` is the probability that it stays.
fn is_worth(count: Count, old: u8, new: u8, update: u8, bits: u32) -> bool {
    let change = bits * 256 + bit_cost(update, true) - bit_cost(update, false);
    size(count, new) + (change as u64) < size(count, old)
}

/// The same for several probabilities which can only be changed together
fn are_worth(counts: &[Count], old: &[u8], new: &[u8]) -> bool {
    let sum = |probs: &[u8]| counts.iter().zip(probs).map(|(&count, &prob)| size(count, prob)).sum::<u64>();
    sum(new) + old.len() as u64 * 8 * 256 < sum(old)
}

/// The probabilities for a frame, starting from the ones of the frame before
pub fn choose_probs(old: &Probs, counter: &Counter, is_keyframe: bool) -> Probs {
    let mut probs = old.clone();
    let all = probs.coeffs.as_flattened_mut().as_flattened_mut().as_flattened_mut().iter_mut();
    let counts = counter.coeffs.as_flattened().as_flattened().as_flattened();
    let updates = COEFF_UPDATE_PROBS.as_flattened().as_flattened().as_flattened();
    for ((prob, &count), &update) in all.zip(counts).zip(updates) {
        let new = best_prob(count);
        if is_worth(count, *prob, new, update, 8) {
            *prob = new;
        }
    }
    if is_keyframe {
        return probs;
    }
    let y_mode = counter.y_mode.map(best_prob);
    if are_worth(&counter.y_mode, &probs.y_mode, &y_mode) {
        probs.y_mode = y_mode;
    }
    let uv_mode = counter.uv_mode.map(best_prob);
    if are_worth(&counter.uv_mode, &probs.uv_mode, &uv_mode) {
        probs.uv_mode = uv_mode;
    }
    let all = probs.mv.as_flattened_mut().iter_mut();
    for ((prob, &count), &update) in all.zip(counter.mv.as_flattened()).zip(MV_UPDATE_PROBS.as_flattened()) {
        // Only 7 bits are stored
        let new = (best_prob(count) & !1).max(1);
        if is_worth(count, *prob, new, update, 7) {
            *prob = new;
        }
    }
    probs
}

pub fn write_header(settings: &HeaderSettings, modes: &ModeProbs, old: &Probs, new: &Probs) -> BoolWriter {
    let mut writer = BoolWriter::new();
    let is_keyframe = modes.is_keyframe;
    if is_keyframe {
        // Color space, and that the decoder has to clamp pixels
        writer.literal(0, 2);
    }
    // No segments
    writer.flag(false);
    // The normal loop filter, without sharpness
    writer.flag(false);
    writer.literal(settings.filter_level as u32, 6);
    writer.literal(0, 3);
    writer.flag(true);
    writer.flag(is_keyframe);
    if is_keyframe {
        for &delta in settings.filter_deltas.by_reference.iter().chain(&settings.filter_deltas.by_mode) {
            writer.optional_signed(delta, 6);
        }
    }
    writer.literal(settings.partition_bits, 2);
    writer.literal(settings.quantizer as u32, 7);
    for _ in 0..5 {
        writer.optional_signed(0, 4);
    }
    if !is_keyframe {
        writer.flag(settings.is_golden);
        writer.flag(false);
        if !settings.is_golden {
            writer.literal(0, 2);
        }
        writer.literal(if settings.is_golden { 2 } else { 0 }, 2);
        // Directions of the vectors
        writer.literal(0, 2);
    }
    // The probabilities stay valid, and the frame becomes the last one
    writer.flag(true);
    if !is_keyframe {
        writer.flag(true);
    }

    let coeffs = |probs: &Probs| probs.coeffs;
    let (old_coeffs, new_coeffs) = (coeffs(old), coeffs(new));
    let pairs = old_coeffs.as_flattened().as_flattened().as_flattened().iter().zip(new_coeffs.as_flattened().as_flattened().as_flattened());
    for ((old, new), &update) in pairs.zip(COEFF_UPDATE_PROBS.as_flattened().as_flattened().as_flattened()) {
        writer.write(update, old != new);
        if old != new {
            writer.literal(*new as u32, 8);
        }
    }
    writer.flag(true);
    writer.literal(modes.skip as u32, 8);
    if !is_keyframe {
        for prob in [modes.inter, modes.last, modes.golden] {
            writer.literal(prob as u32, 8);
        }
        write_mode_probs(&mut writer, &old.y_mode, &new.y_mode);
        write_mode_probs(&mut writer, &old.uv_mode, &new.uv_mode);
        write_mv_probs(&mut writer, &old.mv, &new.mv);
    }
    writer
}

fn write_mode_probs(writer: &mut BoolWriter, old: &[u8], new: &[u8]) {
    writer.flag(old != new);
    if old != new {
        new.iter().for_each(|&prob| writer.literal(prob as u32, 8));
    }
}

fn write_mv_probs(writer: &mut BoolWriter, old: &MvProbs, new: &MvProbs) {
    for ((old, new), &update) in old.as_flattened().iter().zip(new.as_flattened()).zip(MV_UPDATE_PROBS.as_flattened()) {
        writer.write(update, old != new);
        if old != new {
            writer.literal(*new as u32 >> 1, 7);
        }
    }
}
