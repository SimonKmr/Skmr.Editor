//! Writes the headers of a frame, sections 6.2 and 6.3 of the specification.

use super::cost::{bit_cost, BIT};
use super::sink::Sink;
use crate::adapt::Counts;
use crate::header::{Format, Header, SWITCHABLE};
use crate::prob_tables::INV_MAP;
use crate::probs::{changed, Probs, ReferenceMode, TxMode};
use crate::trees;
use std::sync::LazyLock;

/// The uncompressed header consists of plain bits.
#[derive(Default)]
struct BitWriter {
    data: Vec<u8>,
    count: usize,
}

impl BitWriter {
    fn bit(&mut self, value: bool) {
        if self.count % 8 == 0 {
            self.data.push(0);
        }
        *self.data.last_mut().unwrap() |= (value as u8) << (7 - self.count % 8);
        self.count += 1;
    }

    fn bits(&mut self, value: u32, count: u32) {
        (0..count).rev().for_each(|i| self.bit(value >> i & 1 == 1));
    }
}

fn start(format: &Format) -> BitWriter {
    let mut w = BitWriter::default();
    w.bits(2, 2);
    // Profile 0 or 2, the lower bit first
    w.bit(false);
    w.bit(format.bit_depth > 8);
    w
}

/// A frame that only shows another one again
pub fn show_existing(format: &Format, index: usize) -> Vec<u8> {
    let mut w = start(format);
    w.bit(true);
    w.bits(index as u32, 3);
    w.data
}

/// Segmentation, error resilience and other sizes than the one of the references are not supported.
pub fn uncompressed(h: &Header, format: &Format) -> Vec<u8> {
    let mut w = start(format);
    w.bit(false);
    w.bit(!h.is_key);
    w.bit(h.is_shown);
    w.bit(false);
    if h.is_key {
        w.bits(0x498342, 24);
        if format.bit_depth > 8 {
            w.bit(false);
        }
        w.bits(color_space(format), 3);
        w.bit(format.color.is_full_range);
        w.bits(h.width as u32 - 1, 16);
        w.bits(h.height as u32 - 1, 16);
        w.bit(false);
    } else {
        if !h.is_shown {
            w.bit(false);
        }
        w.bits(0, 2);
        w.bits(h.refresh as u32, 8);
        for i in 0..3 {
            w.bits(h.references[i] as u32, 3);
            w.bit(h.sign_bias[i + 1]);
        }
        // The size is that of the first reference.
        w.bit(true);
        w.bit(false);
        w.bit(h.has_eighths);
        w.bit(h.filter == SWITCHABLE);
        if h.filter != SWITCHABLE {
            w.bits([1, 0, 2, 3][h.filter as usize], 2);
        }
    }
    w.bit(h.stores_context);
    w.bit(!h.adapts);
    w.bits(h.context as u32, 2);
    w.bits(h.filter_level as u32, 6);
    w.bits(h.sharpness as u32, 3);
    // The changes of the loop filter are the usual ones.
    w.bits(0b10, 2);
    w.bits(h.quantizer as u32, 8);
    w.bits(0, 3);
    w.bit(false);
    let (min, max) = tile_limits(h.width);
    (min..h.tile_cols_log2).for_each(|_| w.bit(true));
    if h.tile_cols_log2 < max {
        w.bit(false);
    }
    w.bit(false);
    w.bits(h.compressed_size as u32, 16);
    w.data
}

fn color_space(format: &Format) -> u32 {
    match format.color.matrix {
        5 => 1,
        1 => 2,
        6 => 3,
        7 => 4,
        9 => 5,
        _ => 0,
    }
}

/// Smallest and largest logarithm of the number of tile columns
pub fn tile_limits(width: usize) -> (u32, u32) {
    let cols = width.div_ceil(64);
    let min = (0..).find(|&min| 64 << min >= cols).unwrap_or(0);
    let max = (1..).find(|&max| cols >> max < 4).unwrap_or(1) - 1;
    (min, max)
}

/// Probability that a probability stays the same
const UPDATE: u8 = 252;

/// By the old and the new probability, what has to be written: the opposite of `changed`
static CHANGES: LazyLock<Vec<[u8; 256]>> = LazyLock::new(|| {
    let mut all = vec![[0; 256]; 256];
    for (old, changes) in all.iter_mut().enumerate().skip(1) {
        for change in 0..INV_MAP.len() - 1 {
            changes[changed(old as u8, change) as usize] = change as u8;
        }
    }
    all
});

fn write_change(w: &mut impl Sink, change: u32) {
    match change {
        0..16 => w.literal(change, 5),
        16..32 => w.literal(0b10 << 4 | (change - 16), 6),
        32..64 => w.literal(0b110 << 5 | (change - 32), 8),
        64..129 => w.literal(0b111 << 7 | (change - 64), 10),
        // The lowest bit is behind the 7 others.
        _ => w.literal(0b111 << 8 | (change + 1), 11),
    }
}

fn change_bits(change: u32) -> u32 {
    match change {
        0..16 => 5,
        16..32 => 6,
        32..64 => 8,
        64..129 => 10,
        _ => 11,
    }
}

/// Finds the best new probability, if a change makes the frame smaller. `bits` is the size of a new value.
fn best_change(old: u8, counts: [u32; 2], bits: impl Fn(u8) -> Option<u32>) -> Option<(u8, u32)> {
    let sum = counts[0] as u64 + counts[1] as u64;
    if sum == 0 {
        return None;
    }
    let ideal = ((counts[0] as u64 * 256 + sum / 2) / sum).clamp(1, 255) as u8;
    let size = |prob: u8| {
        counts[0] as u64 * bit_cost(false, prob) as u64 + counts[1] as u64 * bit_cost(true, prob) as u64
    };
    let before = size(old);
    let update = bit_cost(true, UPDATE) - bit_cost(false, UPDATE);
    if size(ideal) + (update + 5 * BIT) as u64 >= before {
        return None;
    }
    let range = if ideal < old { ideal..=old - 1 } else { old + 1..=ideal };
    let sizes = range.filter_map(|new| Some((size(new) + (update + bits(new)? * BIT) as u64, new)));
    sizes.min().filter(|&(size, _)| size < before).map(|(size, new)| (new, (before - size) as u32))
}

/// Writes changes of `probs` which make the frame smaller, and applies them.
struct Changes<'a, S> {
    w: &'a mut S,
}

impl<S: Sink> Changes<'_, S> {
    fn change(&mut self, prob: &mut u8, counts: [u32; 2]) {
        let changes = &CHANGES[*prob as usize];
        let best = best_change(*prob, counts, |new| Some(change_bits(changes[new as usize] as u32)));
        self.w.bit(best.is_some(), UPDATE);
        if let Some((new, _)) = best {
            write_change(self.w, changes[new as usize] as u32);
            *prob = new;
        }
    }

    fn bits(&mut self, probs: &mut [u8], counts: &[[u32; 2]]) {
        probs.iter_mut().zip(counts).for_each(|(prob, &counts)| self.change(prob, counts));
    }

    fn trees<const N: usize, const V: usize>(&mut self, tree: &[i8], probs: &mut [[u8; N]], counts: &[[u32; V]]) {
        for (probs, counts) in probs.iter_mut().zip(counts) {
            self.bits(probs, &branches::<N>(tree, counts));
        }
    }

    /// Vectors have other changes: always 7 bits.
    fn replace(&mut self, probs: &mut [u8], counts: &[[u32; 2]]) {
        for (prob, &counts) in probs.iter_mut().zip(counts) {
            let best = best_change(*prob, counts, |new| (new & 1 == 1).then_some(7));
            self.w.bit(best.is_some(), UPDATE);
            if let Some((new, _)) = best {
                self.w.literal(new as u32 >> 1, 7);
                *prob = new;
            }
        }
    }

    fn coefs(&mut self, by_size: &mut [[[[[u8; 3]; 6]; 6]; 2]; 2], counts: &[[crate::adapt::CoefCounts; 2]; 2]) {
        for (probs, counts) in by_size.as_flattened_mut().iter_mut().zip(counts.as_flattened()) {
            for (band, probs) in probs.iter_mut().enumerate() {
                for (context, probs) in probs.iter_mut().enumerate().take(if band == 0 { 3 } else { 6 }) {
                    let [zero, one, more] = counts.token[band][context];
                    self.bits(probs, &[counts.has_more[band][context], [zero, one + more], [one, more]]);
                }
            }
        }
    }
}

/// How often each node of a tree goes in both directions
fn branches<const N: usize>(tree: &[i8], counts: &[u32]) -> [[u32; 2]; N] {
    fn sum(tree: &[i8], node: usize, counts: &[u32], all: &mut [[u32; 2]]) -> u32 {
        for side in 0..2 {
            all[node / 2][side] = match tree[node + side] {
                leaf @ ..=0 => counts[-leaf as usize],
                next => sum(tree, next as usize, counts, all),
            };
        }
        all[node / 2][0] + all[node / 2][1]
    }
    let mut all = [[0; 2]; N];
    sum(tree, 0, counts, &mut all);
    all
}

/// Only finds out if there is a change.
#[derive(Default)]
struct HasChange(bool);

impl Sink for HasChange {
    fn bit(&mut self, value: bool, prob: u8) {
        self.0 |= value && prob == UPDATE;
    }
}

/// Writes the compressed header and changes the probabilities.
pub fn compressed(w: &mut impl Sink, h: &Header, tx_mode: TxMode, mode: ReferenceMode, probs: &mut Probs, c: &Counts) {
    match tx_mode {
        TxMode::Largest(3) => w.literal(0b110, 3),
        TxMode::Largest(size) => w.literal(size as u32, 2),
        TxMode::Select => w.literal(0b111, 3),
    }
    if tx_mode == TxMode::Select {
        let mut changes = Changes { w };
        changes.trees(&trees::TX_8, &mut probs.tx_8, &c.tx_8);
        changes.trees(&trees::TX_16, &mut probs.tx_16, &c.tx_16);
        changes.trees(&trees::TX_32, &mut probs.tx_32, &c.tx_32);
    }
    let max_tx = if let TxMode::Largest(size) = tx_mode { size as usize } else { 3 };
    for (by_size, counts) in probs.coef.iter_mut().zip(&c.coef).take(max_tx + 1) {
        let mut has_change = HasChange::default();
        Changes { w: &mut has_change }.coefs(&mut by_size.clone(), counts);
        w.bit(has_change.0, 128);
        if has_change.0 {
            Changes { w }.coefs(by_size, counts);
        }
    }
    let mut changes = Changes { w };
    changes.bits(&mut probs.skip, &c.skip);
    if h.is_intra {
        return;
    }
    changes.trees(&trees::INTER_MODE, &mut probs.inter_mode, &c.inter_mode);
    if h.filter == SWITCHABLE {
        changes.trees(&trees::FILTER, &mut probs.filter, &c.filter);
    }
    changes.bits(&mut probs.is_inter, &c.is_inter);
    if h.sign_bias[2] != h.sign_bias[1] || h.sign_bias[3] != h.sign_bias[1] {
        changes.w.bit(mode != ReferenceMode::Single, 128);
        if mode != ReferenceMode::Single {
            changes.w.bit(mode == ReferenceMode::Select, 128);
        }
    }
    if mode == ReferenceMode::Select {
        changes.bits(&mut probs.is_compound, &c.is_compound);
    }
    if mode != ReferenceMode::Compound {
        changes.bits(probs.single_reference.as_flattened_mut(), c.single_reference.as_flattened());
    }
    if mode != ReferenceMode::Single {
        changes.bits(&mut probs.compound_reference, &c.compound_reference);
    }
    changes.trees(&trees::INTRA_MODE, &mut probs.y_mode, &c.y_mode);
    changes.trees(&trees::PARTITION, &mut probs.partition, &c.partition);

    changes.replace(&mut probs.mv_joint, &branches::<3>(&trees::MV_JOINT, &c.mv_joint));
    for (probs, c) in probs.mv.iter_mut().zip(&c.mv) {
        changes.replace(std::slice::from_mut(&mut probs.sign), &[c.sign]);
        changes.replace(&mut probs.class, &branches::<10>(&trees::MV_CLASS, &c.class));
        changes.replace(std::slice::from_mut(&mut probs.class0_bit), &[c.class0_bit]);
        changes.replace(&mut probs.bits, &c.bits);
    }
    for (probs, c) in probs.mv.iter_mut().zip(&c.mv) {
        for (probs, c) in probs.class0_fraction.iter_mut().zip(&c.class0_fraction) {
            changes.replace(probs, &branches::<3>(&trees::MV_FRACTION, c));
        }
        changes.replace(&mut probs.fraction, &branches::<3>(&trees::MV_FRACTION, &c.fraction));
    }
    if h.has_eighths {
        for (probs, c) in probs.mv.iter_mut().zip(&c.mv) {
            changes.replace(std::slice::from_mut(&mut probs.class0_eighth), &[c.class0_eighth]);
            changes.replace(std::slice::from_mut(&mut probs.eighth), &[c.eighth]);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::boolreader::BoolReader;
    use crate::encoder::boolwriter::BoolWriter;
    use crate::probs::read_change;

    #[test]
    fn all_changes_are_read_again() {
        let mut writer = BoolWriter::new();
        (0..254).for_each(|change| write_change(&mut writer, change));
        let data = writer.finish();
        let mut reader = BoolReader::new(&data).unwrap();
        for change in 0..254 {
            assert_eq!(read_change(&mut reader), change);
        }
        for old in 1..=255 {
            for new in (1..=255).filter(|&new| new != old) {
                assert_eq!(changed(old, CHANGES[old as usize][new as usize] as usize), new, "{old}");
            }
        }
    }

    #[test]
    fn tile_limits_of_usual_sizes() {
        assert_eq!([64, 256, 512, 1920, 3840, 4160].map(tile_limits), [(0, 0), (0, 0), (0, 1), (0, 2), (0, 3), (1, 4)]);
    }
}
