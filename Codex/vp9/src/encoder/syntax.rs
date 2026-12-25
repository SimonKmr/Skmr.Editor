//! Writes the modes of blocks, the opposite of `mode`.

use super::sink::{self, Sink};
use crate::adapt::MvCounts;
use crate::block::*;
use crate::contexts;
use crate::header::SWITCHABLE;
use crate::mvpred::is_small;
use crate::prob_tables::{KEY_PARTITION, KEY_UV_MODE, KEY_Y_MODE};
use crate::probs::{MvProbs, Probs, ReferenceMode, TxMode};
use crate::tile::FrameContext;

/// A block that is decided
#[derive(Clone, Default)]
pub struct Leaf {
    pub row: usize,
    pub col: usize,
    pub block: ModeInfo,
    /// Selects the probabilities of the inter modes.
    pub mode_context: u8,
    /// Inter modes of the parts of a block smaller than 8x8
    pub part_modes: [u8; 4],
    /// Prediction for new vectors
    pub best: [Mv; 2],
}

/// The blocks above and on the left
#[derive(Clone, Copy)]
pub struct Around<'a> {
    pub above: Option<&'a ModeInfo>,
    pub left: Option<&'a ModeInfo>,
}

#[derive(Clone, Copy)]
pub struct Syntax<'a> {
    pub frame: &'a FrameContext<'a>,
    pub probs: &'a Probs,
}

impl Syntax<'_> {
    pub fn partition(&self, w: &mut impl Sink, context: usize, has_rows: bool, has_cols: bool, partition: usize) {
        let probs = if self.frame.header.is_intra { &KEY_PARTITION[context] } else { &self.probs.partition[context] };
        match (has_rows, has_cols) {
            (true, true) => w.tree(&sink::PARTITION, probs, partition),
            (false, true) => w.bit(partition == PARTITION_SPLIT, probs[1]),
            (true, false) => w.bit(partition == PARTITION_SPLIT, probs[2]),
            (false, false) => {}
        }
        w.count(|c| c.partition[context][partition] += 1);
    }

    /// Everything of a block except the coefficients
    pub fn block(&self, w: &mut impl Sink, leaf: &Leaf, around: Around) {
        let block = &leaf.block;
        self.skip(w, block.is_skipped, around);
        if self.frame.header.is_intra {
            self.tx(w, block, around);
            self.key_modes(w, block, around);
            return;
        }
        self.is_inter(w, block.is_inter(), around);
        if !block.is_skipped || !block.is_inter() {
            self.tx(w, block, around);
        }
        if block.is_inter() {
            self.references(w, block, around);
            self.inter_modes(w, leaf, around);
        } else {
            self.intra_modes(w, block);
        }
    }

    pub fn skip(&self, w: &mut impl Sink, is_skipped: bool, around: Around) {
        let context = [around.above, around.left].iter().flatten().filter(|block| block.is_skipped).count();
        w.bit(is_skipped, self.probs.skip[context]);
        w.count(|c| c.skip[context][is_skipped as usize] += 1);
    }

    pub fn tx(&self, w: &mut impl Sink, block: &ModeInfo, around: Around) {
        let size = block.size as usize;
        if self.frame.tx_mode != TxMode::Select || size < BLOCK_8X8 {
            return;
        }
        let max = MAX_TX[size];
        let context = contexts::tx(around.above, around.left, max);
        let tx = block.tx as usize;
        match max {
            1 => {
                w.tree(&sink::TX_8, &self.probs.tx_8[context], tx);
                w.count(|c| c.tx_8[context][tx] += 1);
            }
            2 => {
                w.tree(&sink::TX_16, &self.probs.tx_16[context], tx);
                w.count(|c| c.tx_16[context][tx] += 1);
            }
            _ => {
                w.tree(&sink::TX_32, &self.probs.tx_32[context], tx);
                w.count(|c| c.tx_32[context][tx] += 1);
            }
        }
    }

    fn key_modes(&self, w: &mut impl Sink, block: &ModeInfo, around: Around) {
        for part in parts(block.size as usize) {
            self.key_mode(w, block, part, around);
        }
        self.uv_mode(w, block);
    }

    fn key_mode(&self, w: &mut impl Sink, block: &ModeInfo, part: usize, around: Around) {
        let modes = &block.sub_modes;
        let outside = |block: Option<&ModeInfo>, part: usize| block.map_or(DC, |block| block.sub_modes[part]);
        let above = if part >= 2 { modes[part - 2] } else { outside(around.above, part + 2) };
        let left = if part & 1 == 1 { modes[part - 1] } else { outside(around.left, part + 1) };
        w.tree(&sink::INTRA_MODE, &KEY_Y_MODE[above as usize][left as usize], modes[part] as usize);
    }

    /// The mode of one part of a block, in all kinds of frames
    pub fn y_mode(&self, w: &mut impl Sink, block: &ModeInfo, part: usize, around: Around) {
        if self.frame.header.is_intra {
            return self.key_mode(w, block, part, around);
        }
        let context = (block.size as usize / 3).min(3);
        let mode = block.sub_modes[part] as usize;
        w.tree(&sink::INTRA_MODE, &self.probs.y_mode[context], mode);
        w.count(|c| c.y_mode[context][mode] += 1);
    }

    pub fn uv_mode(&self, w: &mut impl Sink, block: &ModeInfo) {
        let (mode, uv_mode) = (block.mode as usize, block.uv_mode as usize);
        let probs = if self.frame.header.is_intra { &KEY_UV_MODE[mode] } else { &self.probs.uv_mode[mode] };
        w.tree(&sink::INTRA_MODE, probs, uv_mode);
        w.count(|c| c.uv_mode[mode][uv_mode] += 1);
    }

    fn intra_modes(&self, w: &mut impl Sink, block: &ModeInfo) {
        for part in parts(block.size as usize) {
            self.y_mode(w, block, part, Around { above: None, left: None });
        }
        self.uv_mode(w, block);
    }

    pub fn is_inter(&self, w: &mut impl Sink, is_inter: bool, around: Around) {
        let context = contexts::is_inter(around.above, around.left);
        w.bit(is_inter, self.probs.is_inter[context]);
        w.count(|c| c.is_inter[context][is_inter as usize] += 1);
    }

    pub fn references(&self, w: &mut impl Sink, block: &ModeInfo, around: Around) {
        let Around { above, left } = around;
        let references = &self.frame.compound;
        let is_compound = block.is_compound();
        if self.frame.reference_mode == ReferenceMode::Select {
            let context = contexts::is_compound(above, left, references.fixed);
            w.bit(is_compound, self.probs.is_compound[context]);
            w.count(|c| c.is_compound[context][is_compound as usize] += 1);
        }
        if is_compound {
            let variable_index = 1 - self.frame.header.sign_bias[references.fixed as usize] as usize;
            let context = contexts::compound_reference(above, left, references, variable_index);
            let choice = block.references[variable_index] == references.variable[1];
            w.bit(choice, self.probs.compound_reference[context]);
            w.count(|c| c.compound_reference[context][choice as usize] += 1);
            return;
        }
        let context = contexts::is_last(above, left);
        let is_other = block.references[0] > 1;
        w.bit(is_other, self.probs.single_reference[context][0]);
        w.count(|c| c.single_reference[context][0][is_other as usize] += 1);
        if is_other {
            let context = contexts::is_golden(above, left);
            let is_alternative = block.references[0] == 3;
            w.bit(is_alternative, self.probs.single_reference[context][1]);
            w.count(|c| c.single_reference[context][1][is_alternative as usize] += 1);
        }
    }

    pub fn inter_mode(&self, w: &mut impl Sink, context: usize, mode: u8) {
        let mode = (mode - NEAREST) as usize;
        w.tree(&sink::INTER_MODE, &self.probs.inter_mode[context], mode);
        w.count(|c| c.inter_mode[context][mode] += 1);
    }

    pub fn filter(&self, w: &mut impl Sink, filter: u8, around: Around) {
        if self.frame.header.filter == SWITCHABLE {
            let context = contexts::filter(around.above, around.left);
            w.tree(&sink::FILTER, &self.probs.filter[context], filter as usize);
            w.count(|c| c.filter[context][filter as usize] += 1);
        }
    }

    fn inter_modes(&self, w: &mut impl Sink, leaf: &Leaf, around: Around) {
        let block = &leaf.block;
        let context = leaf.mode_context as usize;
        let count = 1 + block.is_compound() as usize;
        let is_small = (block.size as usize) < BLOCK_8X8;
        if !is_small {
            self.inter_mode(w, context, block.mode);
        }
        self.filter(w, block.filter, around);
        for part in parts(block.size as usize) {
            let mut mode = block.mode;
            if is_small {
                mode = leaf.part_modes[part];
                self.inter_mode(w, context, mode);
            }
            if mode == NEW {
                for i in 0..count {
                    self.mv(w, block.mvs[i][part], leaf.best[i]);
                }
            }
        }
    }

    pub fn mv(&self, w: &mut impl Sink, mv: Mv, best: Mv) {
        let has_eighths = self.frame.header.has_eighths && is_small(best);
        let (row, col) = (mv.row as i32 - best.row as i32, mv.col as i32 - best.col as i32);
        let joint = (row != 0) as usize * 2 + (col != 0) as usize;
        w.tree(&sink::MV_JOINT, &self.probs.mv_joint, joint);
        w.count(|c| c.mv_joint[joint] += 1);
        for (i, value) in [row, col].into_iter().enumerate() {
            if value != 0 {
                mv_part(w, &self.probs.mv[i], |c| &mut c[i], value, has_eighths);
            }
        }
    }
}

/// Largest difference of a vector to its prediction, plus one
pub const MV_END: usize = 1 << 14;

/// `value` must not be zero, and even without `has_eighths`.
pub fn mv_part(
    w: &mut impl Sink,
    probs: &MvProbs,
    counts: impl Fn(&mut [MvCounts; 2]) -> &mut MvCounts,
    value: i32,
    has_eighths: bool,
) {
    let count = |w: &mut _, change: &dyn Fn(&mut MvCounts)| Sink::count(w, |c| change(counts(&mut c.mv)));
    let is_negative = value < 0;
    w.bit(is_negative, probs.sign);
    count(w, &|c| c.sign[is_negative as usize] += 1);
    let size = value.unsigned_abs() as usize - 1;
    debug_assert!(size < MV_END && (has_eighths || size & 1 == 1));
    let class = if size < 16 { 0 } else { size.ilog2() as usize - 3 };
    w.tree(&sink::MV_CLASS, &probs.class, class);
    count(w, &|c| c.class[class] += 1);
    let offset = if class == 0 { size } else { size - (2 << (class + 2)) };
    let (whole, fraction, eighth) = (offset >> 3, offset >> 1 & 3, offset & 1);
    if class == 0 {
        w.bit(whole == 1, probs.class0_bit);
        w.tree(&sink::MV_FRACTION, &probs.class0_fraction[whole], fraction);
        if has_eighths {
            w.bit(eighth == 1, probs.class0_eighth);
        }
        count(w, &|c| {
            c.class0_bit[whole] += 1;
            c.class0_fraction[whole][fraction] += 1;
            c.class0_eighth[eighth] += 1;
        });
    } else {
        for i in 0..class {
            w.bit(whole >> i & 1 == 1, probs.bits[i]);
        }
        w.tree(&sink::MV_FRACTION, &probs.fraction, fraction);
        if has_eighths {
            w.bit(eighth == 1, probs.eighth);
        }
        count(w, &|c| {
            for i in 0..class {
                c.bits[i][whole >> i & 1] += 1;
            }
            c.fraction[fraction] += 1;
            c.eighth[eighth] += 1;
        });
    }
}

/// The parts of a block that have their own mode
pub fn parts(size: usize) -> impl Iterator<Item = usize> {
    let list: &[usize] = match size {
        0 => &[0, 1, 2, 3],
        1 => &[0, 1],
        2 => &[0, 2],
        _ => &[0],
    };
    list.iter().copied()
}

