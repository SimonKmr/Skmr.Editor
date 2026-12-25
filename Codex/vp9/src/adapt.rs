//! Counts how often everything occurs in a frame, and changes the probabilities for the next one (section 8.4).

use crate::header::{Header, SWITCHABLE};
use crate::probs::{Probs, TxMode};
use crate::trees;

/// The dimensions are those of [`Probs`], with one number for each possible value instead of one for each node.
#[derive(Clone, Default)]
pub struct Counts {
    pub tx_8: [[u32; 2]; 2],
    pub tx_16: [[u32; 3]; 2],
    pub tx_32: [[u32; 4]; 2],
    pub coef: [[[CoefCounts; 2]; 2]; 4],
    pub skip: [[u32; 2]; 3],
    pub inter_mode: [[u32; 4]; 7],
    pub filter: [[u32; 3]; 4],
    pub is_inter: [[u32; 2]; 4],
    pub is_compound: [[u32; 2]; 5],
    pub single_reference: [[[u32; 2]; 2]; 5],
    pub compound_reference: [[u32; 2]; 5],
    pub y_mode: [[u32; 10]; 4],
    pub uv_mode: [[u32; 10]; 10],
    pub partition: [[u32; 4]; 16],
    pub mv_joint: [u32; 4],
    pub mv: [MvCounts; 2],
}

#[derive(Clone, Default)]
pub struct CoefCounts {
    /// Zero, one or more
    pub token: [[[u32; 3]; 6]; 6],
    pub has_more: [[[u32; 2]; 6]; 6],
}

#[derive(Clone, Default)]
pub struct MvCounts {
    pub sign: [u32; 2],
    pub class: [u32; 11],
    pub class0_bit: [u32; 2],
    pub bits: [[u32; 2]; 10],
    pub class0_fraction: [[u32; 4]; 2],
    pub fraction: [u32; 4],
    pub class0_eighth: [u32; 2],
    pub eighth: [u32; 2],
}

impl Counts {
    /// Adds the counts of another tile.
    pub fn add(&mut self, other: &Counts) {
        add(self.tx_8.as_flattened_mut(), other.tx_8.as_flattened());
        add(self.tx_16.as_flattened_mut(), other.tx_16.as_flattened());
        add(self.tx_32.as_flattened_mut(), other.tx_32.as_flattened());
        let coefs = self.coef.as_flattened_mut().as_flattened_mut();
        for (to, from) in coefs.iter_mut().zip(other.coef.as_flattened().as_flattened()) {
            add(to.token.as_flattened_mut().as_flattened_mut(), from.token.as_flattened().as_flattened());
            add(to.has_more.as_flattened_mut().as_flattened_mut(), from.has_more.as_flattened().as_flattened());
        }
        add(self.skip.as_flattened_mut(), other.skip.as_flattened());
        add(self.inter_mode.as_flattened_mut(), other.inter_mode.as_flattened());
        add(self.filter.as_flattened_mut(), other.filter.as_flattened());
        add(self.is_inter.as_flattened_mut(), other.is_inter.as_flattened());
        add(self.is_compound.as_flattened_mut(), other.is_compound.as_flattened());
        let singles = other.single_reference.as_flattened().as_flattened();
        add(self.single_reference.as_flattened_mut().as_flattened_mut(), singles);
        add(self.compound_reference.as_flattened_mut(), other.compound_reference.as_flattened());
        add(self.y_mode.as_flattened_mut(), other.y_mode.as_flattened());
        add(self.uv_mode.as_flattened_mut(), other.uv_mode.as_flattened());
        add(self.partition.as_flattened_mut(), other.partition.as_flattened());
        add(&mut self.mv_joint, &other.mv_joint);
        for (to, from) in self.mv.iter_mut().zip(&other.mv) {
            add(&mut to.sign, &from.sign);
            add(&mut to.class, &from.class);
            add(&mut to.class0_bit, &from.class0_bit);
            add(to.bits.as_flattened_mut(), from.bits.as_flattened());
            add(to.class0_fraction.as_flattened_mut(), from.class0_fraction.as_flattened());
            add(&mut to.fraction, &from.fraction);
            add(&mut to.class0_eighth, &from.class0_eighth);
            add(&mut to.eighth, &from.eighth);
        }
    }
}

fn add(to: &mut [u32], from: &[u32]) {
    for (to, from) in to.iter_mut().zip(from) {
        *to += from;
    }
}

/// How fast probabilities follow the counts: the count from which on the change is not faster, and the fastest change
#[derive(Clone, Copy)]
struct Speed {
    max_count: u32,
    max_factor: u32,
}

const NORMAL: Speed = Speed { max_count: 20, max_factor: 128 };

impl Speed {
    fn merge(self, before: u8, counts: [u32; 2]) -> u8 {
        let sum = counts[0] + counts[1];
        if sum == 0 {
            return before;
        }
        let new = ((counts[0] as u64 * 256 + (sum as u64 >> 1)) / sum as u64).clamp(1, 255) as u32;
        let factor = self.max_factor * sum.min(self.max_count) / self.max_count;
        ((before as u32 * (256 - factor) + new * factor + 128) >> 8) as u8
    }

    fn merge_tree(self, tree: &[i8], node: usize, probs: &mut [u8], before: &[u8], counts: &[u32]) -> u32 {
        let mut side = |next: i8| match next {
            ..=0 => counts[-next as usize],
            _ => self.merge_tree(tree, next as usize, probs, before, counts),
        };
        let sums = [side(tree[node]), side(tree[node + 1])];
        probs[node >> 1] = self.merge(before[node >> 1], sums);
        sums[0] + sums[1]
    }
}

/// `probs` was used for the frame, `before` is what it was before the compressed header.
pub fn adapt_coefs(probs: &mut Probs, before: &Probs, counts: &Counts, is_intra: bool, is_after_key: bool) {
    let speed = Speed { max_count: 24, max_factor: if !is_intra && is_after_key { 128 } else { 112 } };
    let probs = probs.coef.as_flattened_mut().as_flattened_mut();
    let before = before.coef.as_flattened().as_flattened();
    for ((probs, before), counts) in probs.iter_mut().zip(before).zip(counts.coef.as_flattened().as_flattened()) {
        for band in 0..6 {
            for context in 0..if band == 0 { 3 } else { 6 } {
                let probs = &mut probs[band][context];
                let before = &before[band][context];
                let [zero, one, two] = counts.token[band][context];
                probs[0] = speed.merge(before[0], counts.has_more[band][context]);
                probs[1] = speed.merge(before[1], [zero, one + two]);
                probs[2] = speed.merge(before[2], [one, two]);
            }
        }
    }
}

/// Everything except the coefficients, only for frames with inter prediction
pub fn adapt_others(probs: &mut Probs, before: &Probs, counts: &Counts, h: &Header, tx_mode: TxMode) {
    bits(&mut probs.is_inter, &before.is_inter, &counts.is_inter);
    bits(&mut probs.is_compound, &before.is_compound, &counts.is_compound);
    bits(&mut probs.compound_reference, &before.compound_reference, &counts.compound_reference);
    for i in 0..5 {
        bits(&mut probs.single_reference[i], &before.single_reference[i], &counts.single_reference[i]);
    }
    values(&trees::INTER_MODE, &mut probs.inter_mode, &before.inter_mode, &counts.inter_mode);
    values(&trees::INTRA_MODE, &mut probs.y_mode, &before.y_mode, &counts.y_mode);
    values(&trees::INTRA_MODE, &mut probs.uv_mode, &before.uv_mode, &counts.uv_mode);
    values(&trees::PARTITION, &mut probs.partition, &before.partition, &counts.partition);
    bits(&mut probs.skip, &before.skip, &counts.skip);
    if h.filter == SWITCHABLE {
        values(&trees::FILTER, &mut probs.filter, &before.filter, &counts.filter);
    }
    if tx_mode == TxMode::Select {
        values(&trees::TX_8, &mut probs.tx_8, &before.tx_8, &counts.tx_8);
        values(&trees::TX_16, &mut probs.tx_16, &before.tx_16, &counts.tx_16);
        values(&trees::TX_32, &mut probs.tx_32, &before.tx_32, &counts.tx_32);
    }
    NORMAL.merge_tree(&trees::MV_JOINT, 0, &mut probs.mv_joint, &before.mv_joint, &counts.mv_joint);
    for ((probs, before), counts) in probs.mv.iter_mut().zip(&before.mv).zip(&counts.mv) {
        probs.sign = NORMAL.merge(before.sign, counts.sign);
        NORMAL.merge_tree(&trees::MV_CLASS, 0, &mut probs.class, &before.class, &counts.class);
        probs.class0_bit = NORMAL.merge(before.class0_bit, counts.class0_bit);
        bits(&mut probs.bits, &before.bits, &counts.bits);
        values(&trees::MV_FRACTION, &mut probs.class0_fraction, &before.class0_fraction, &counts.class0_fraction);
        NORMAL.merge_tree(&trees::MV_FRACTION, 0, &mut probs.fraction, &before.fraction, &counts.fraction);
        if h.has_eighths {
            probs.class0_eighth = NORMAL.merge(before.class0_eighth, counts.class0_eighth);
            probs.eighth = NORMAL.merge(before.eighth, counts.eighth);
        }
    }
}

fn bits(probs: &mut [u8], before: &[u8], counts: &[[u32; 2]]) {
    for ((prob, before), counts) in probs.iter_mut().zip(before).zip(counts) {
        *prob = NORMAL.merge(*before, *counts);
    }
}

fn values<const N: usize, const V: usize>(
    tree: &[i8],
    probs: &mut [[u8; N]],
    before: &[[u8; N]],
    counts: &[[u32; V]],
) {
    for ((probs, before), counts) in probs.iter_mut().zip(before).zip(counts) {
        NORMAL.merge_tree(tree, 0, probs, before, counts);
    }
}
