//! Coding of the blocks, the counterpart to `crate::ctu`.

use super::cabac::Sink;
use super::coeffs::{self, order};
use super::headers::{CTB, LOG2_CB, LOG2_CTB, MAX_MERGE};
use super::row::{first_coeff, Cu, Kind, RowData};
use crate::contexts as ctx;
use crate::picture::Mv;
use crate::slice::{Header, SliceType};
use crate::work::Sao;

/// Writes what comes before the transform tree. Returns whether there is a tree.
pub fn prediction(sink: &mut impl Sink, header: &Header, cu: &Cu, skip_context: usize) -> bool {
    if header.kind != SliceType::I {
        sink.bin(ctx::SKIP + skip_context, cu.kind == Kind::Skip);
        if cu.kind == Kind::Skip {
            merge_index(sink, cu.merge.unwrap_or(0));
            return false;
        }
        sink.bin(ctx::PRED_MODE, cu.kind == Kind::Intra);
    }
    if cu.kind == Kind::Intra {
        if cu.log2 as usize == LOG2_CB {
            sink.bin(ctx::PART_MODE, !cu.is_split);
        }
        intra_modes(sink, cu);
        return true;
    }
    sink.bin(ctx::PART_MODE, true);
    sink.bin(ctx::MERGE_FLAG, cu.merge.is_some());
    if let Some(index) = cu.merge {
        // Without coefficients the block would be skipped.
        merge_index(sink, index);
        return true;
    }
    motion(sink, header, cu);
    sink.bin(ctx::ROOT_CBF, cu.has_coeffs());
    cu.has_coeffs()
}

fn merge_index(sink: &mut impl Sink, index: u8) {
    sink.bin(ctx::MERGE_INDEX, index > 0);
    for i in 1..MAX_MERGE as u8 - 1 {
        if index >= i {
            sink.bypass((index > i) as u32, 1);
        }
    }
}

fn intra_modes(sink: &mut impl Sink, cu: &Cu) {
    let codes = &cu.codes[..if cu.is_split { 4 } else { 1 }];
    for &code in codes {
        sink.bin(ctx::PREV_INTRA, code < 3);
    }
    for &code in codes {
        match code {
            0 => sink.bypass(0, 1),
            1 | 2 => sink.bypass(1 + code as u32, 2),
            _ => sink.bypass(code as u32 - 3, 5),
        }
    }
    sink.bin(ctx::CHROMA_MODE, cu.chroma_code < 4);
    if cu.chroma_code < 4 {
        sink.bypass(cu.chroma_code as u32, 2);
    }
}

fn motion(sink: &mut impl Sink, header: &Header, cu: &Cu) {
    let used = [cu.motion.is_used(0), cu.motion.is_used(1)];
    if header.kind == SliceType::B {
        let is_both = used == [true; 2];
        sink.bin(ctx::INTER_DIR + LOG2_CTB - cu.log2 as usize, is_both);
        if !is_both {
            sink.bin(ctx::INTER_DIR + 4, used[1]);
        }
    }
    for list in 0..2 {
        if used[list] {
            reference(sink, cu.motion.index[list] as usize, header.ref_count[list]);
            if !(list == 1 && header.mvd_l1_zero && used[0]) {
                difference(sink, cu.difference[list]);
            }
            sink.bin(ctx::MVP_FLAG, cu.choice[list] != 0);
        }
    }
}

pub fn reference(sink: &mut impl Sink, index: usize, count: usize) {
    for i in 0..count - 1 {
        let is_later = index > i;
        if i < 2 {
            sink.bin(ctx::REF_INDEX + i, is_later);
        } else {
            sink.bypass(is_later as u32, 1);
        }
        if !is_later {
            break;
        }
    }
}

fn difference(sink: &mut impl Sink, mv: Mv) {
    let values = [mv.x as i32, mv.y as i32];
    values.iter().for_each(|&value| sink.bin(ctx::MVD_GREATER0, value != 0));
    values.iter().filter(|&&value| value != 0).for_each(|&value| sink.bin(ctx::MVD_GREATER1, value.abs() > 1));
    for value in values {
        if value == 0 {
            continue;
        }
        if value.abs() > 1 {
            exp_golomb(sink, value.unsigned_abs() - 2, 1);
        }
        sink.bypass((value < 0) as u32, 1);
    }
}

fn exp_golomb(sink: &mut impl Sink, mut value: u32, mut k: u32) {
    while value >= 1 << k {
        sink.bypass(1, 1);
        value -= 1 << k;
        k += 1;
    }
    sink.bypass(0, 1);
    sink.bypass(value, k);
}

fn qp_delta(sink: &mut impl Sink, value: i32) {
    let size = value.unsigned_abs();
    for i in 0..size.min(5) {
        sink.bin(ctx::QP_DELTA + (i > 0) as usize, true);
    }
    if size < 5 {
        sink.bin(ctx::QP_DELTA + (size > 0) as usize, false);
    } else {
        exp_golomb(sink, size - 5, 0);
    }
    if size > 0 {
        sink.bypass((value < 0) as u32, 1);
    }
}

/// Writes the transform tree. Without `coeffs` only its flags are written. They begin with the first ones of the block.
pub fn transform_tree(sink: &mut impl Sink, cu: &Cu, levels: Option<[&[i16]; 3]>) {
    let is_intra = cu.kind == Kind::Intra;
    let log2 = cu.log2 as usize;
    // The largest blocks are always divided, and the division of intra blocks follows from the prediction.
    if log2 < LOG2_CTB && !is_intra {
        sink.bin(ctx::SPLIT_TU + 5 - log2, cu.is_split);
    }
    for coded in &cu.coded[1..] {
        sink.bin(ctx::CBF_CHROMA, *coded != 0);
    }
    let has_chroma = cu.coded[1..] != [0; 2];
    let mut delta = cu.qp_delta;
    let count = if cu.is_split { 4 } else { 1 };
    let log2 = log2 - cu.is_split as usize;
    for i in 0..count {
        let mut has_own_chroma = has_chroma;
        if cu.is_split && log2 > 2 {
            has_own_chroma = false;
            for coded in cu.coded[1..].iter().filter(|&&coded| coded != 0) {
                sink.bin(ctx::CBF_CHROMA + 1, coded >> i & 1 != 0);
                has_own_chroma |= coded >> i & 1 != 0;
            }
        }
        let has_luma = cu.coded[0] >> i & 1 != 0;
        if is_intra || cu.is_split || has_own_chroma {
            sink.bin(ctx::CBF_LUMA + !cu.is_split as usize, has_luma);
        }
        if has_luma || has_own_chroma {
            if let Some(delta) = delta.take() {
                qp_delta(sink, delta as i32);
            }
        }
        let Some(levels) = &levels else { continue };
        let size = 1usize << (2 * log2);
        if has_luma {
            let mode = is_intra.then_some(cu.modes[if log2 == 2 { i } else { 0 }]);
            coeffs::write(sink, &levels[0][i * size..], log2, false, order(mode, log2, false));
        }
        let (place, log2) = if cu.has_one_chroma() { (0, cu.log2 as usize - 1) } else { (i, log2 - 1) };
        if cu.has_one_chroma() && i + 1 < count {
            continue;
        }
        for component in 1..3 {
            if cu.coded[component] >> place & 1 != 0 {
                let mode = is_intra.then_some(cu.chroma_mode);
                coeffs::write(sink, &levels[component][place << (2 * log2)..], log2, true, order(mode, log2, true));
            }
        }
    }
}

/// Writes all blocks of a CTU. The size of the picture is relative to the CTU.
pub struct Tree<'a> {
    pub header: &'a Header,
    pub row: &'a RowData,
    pub ctu: usize,
    pub has_above: bool,
    pub end: (usize, usize),
}

impl Tree<'_> {
    pub fn write(&self, sink: &mut impl Sink) {
        self.node(sink, 0, 0, LOG2_CTB);
    }

    fn node(&self, sink: &mut impl Sink, x: usize, y: usize, log2: usize) {
        let size = 1 << log2;
        let ctu = &self.row.ctus[self.ctu];
        let cu = &ctu.cus[(y >> 3) * 8 + (x >> 3)];
        let depth = (LOG2_CTB - log2) as u8;
        let (split_context, skip_context) = self.row.contexts(self.ctu * CTB + x, y, self.has_above, depth);
        let is_inside = x + size <= self.end.0 && y + size <= self.end.1;
        let is_split = !is_inside || (cu.log2 as usize) < log2;
        if is_inside && log2 > LOG2_CB {
            sink.bin(ctx::SPLIT_CU + split_context, is_split);
        }
        if is_split {
            let half = size / 2;
            for (x, y) in [(x, y), (x + half, y), (x, y + half), (x + half, y + half)] {
                if x < self.end.0 && y < self.end.1 {
                    self.node(sink, x, y, log2 - 1);
                }
            }
            return;
        }
        if prediction(sink, self.header, cu, skip_context) {
            let first = first_coeff(x, y);
            let levels = [&ctu.coeffs[0][first..], &ctu.coeffs[1][first / 4..], &ctu.coeffs[2][first / 4..]];
            transform_tree(sink, cu, Some(levels));
        }
    }
}

/// Writes the parameters of the sample adaptive offset. The other ones are those of the CTU to the left and above.
pub fn sao(sink: &mut impl Sink, header: &Header, bit_depth: u32, own: &[Sao; 3], left: Option<&[Sao; 3]>, above: Option<&[Sao; 3]>) {
    for other in [left, above].into_iter().flatten() {
        sink.bin(ctx::SAO_MERGE, own == other);
        if own == other {
            return;
        }
    }
    let max = (1 << (bit_depth.min(10) - 5)) - 1;
    for i in 0..3 {
        if !header.sao[i] {
            continue;
        }
        if i < 2 {
            sink.bin(ctx::SAO_TYPE, own[i] != Sao::Off);
            if own[i] != Sao::Off {
                sink.bypass(matches!(own[i], Sao::Edge { .. }) as u32, 1);
            }
        }
        let (Sao::Band { offsets, .. } | Sao::Edge { offsets, .. }) = own[i] else { continue };
        for offset in offsets {
            let size = offset.unsigned_abs() as u32;
            (0..size).for_each(|_| sink.bypass(1, 1));
            if size < max {
                sink.bypass(0, 1);
            }
        }
        match own[i] {
            Sao::Band { first, .. } => {
                offsets.iter().filter(|&&offset| offset != 0).for_each(|&offset| sink.bypass((offset < 0) as u32, 1));
                sink.bypass(first as u32, 5);
            }
            Sao::Edge { class, .. } if i < 2 => sink.bypass(class as u32, 2),
            _ => {}
        }
    }
}
