//! Syntax elements in slices with arithmetic coding, chapter 9.3.

use crate::cabac::Engine;
use crate::contexts::*;
use crate::macroblock::SliceDecoder;
use crate::near::NONE;
use crate::work::*;

/// Context of a coefficient for every position in an 8x8 block, for frames and fields
#[rustfmt::skip]
static SIGNIFICANT_8X8: [[u8; 63]; 2] = [
    [
        0, 1, 2, 3, 4, 5, 5, 4, 4, 3, 3, 4, 4, 4, 5, 5, 4, 4, 4, 4, 3, 3, 6, 7, 7, 7, 8, 9, 10, 9, 8, 7,
        7, 6, 11, 12, 13, 11, 6, 7, 8, 9, 14, 10, 9, 8, 6, 11, 12, 13, 11, 6, 9, 14, 10, 9, 11, 12, 13, 11, 14, 10, 12,
    ],
    [
        0, 1, 1, 2, 2, 3, 3, 4, 5, 6, 7, 7, 7, 8, 4, 5, 6, 9, 10, 10, 8, 11, 12, 11, 9, 9, 10, 10, 8, 11, 12, 11,
        9, 9, 10, 10, 8, 11, 12, 11, 9, 9, 10, 10, 8, 13, 13, 9, 9, 10, 10, 8, 13, 13, 9, 9, 10, 10, 14, 14, 14, 14, 14,
    ],
];
#[rustfmt::skip]
static LAST_8X8: [u8; 63] = [
    0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2,
    3, 3, 3, 3, 3, 3, 3, 3, 4, 4, 4, 4, 4, 4, 4, 4, 5, 5, 5, 5, 6, 6, 6, 6, 7, 7, 7, 7, 8, 8, 8,
];

/// Kinds of blocks, positions in `COEFFICIENTS`
pub const LUMA_DC: usize = 0;
pub const LUMA_AC: usize = 1;
pub const LUMA_4X4: usize = 2;
pub const CHROMA_DC: usize = 3;
pub const CHROMA_AC: usize = 4;
pub const LUMA_8X8: usize = 5;

impl SliceDecoder<'_> {
    /// Skipped macroblocks to the left and above lead to a larger context.
    pub fn cabac_skip(&mut self) -> bool {
        let is_coded = |mb: usize| mb != NONE && !self.work.mbs[mb].is(SKIP);
        let context = is_coded(self.near.left[0].0) as usize + is_coded(self.near.top) as usize;
        self.cabac.bin(if self.slice.is_b() { SKIP_B } else { SKIP_P } + context)
    }

    /// The numbers of the pairs to the left and above
    pub fn cabac_field(&mut self, left: usize, top: usize) -> bool {
        let is_field = |mb: usize| mb != NONE && self.work.mbs[mb].is(FIELD);
        let context = is_field(left) as usize + is_field(top) as usize;
        self.cabac.bin(FIELD_FLAG + context)
    }

    /// Type of an intra macroblock like in an I slice. The first contexts are different in other slices.
    fn cabac_intra_type(&mut self, base: usize, is_i: bool) -> u32 {
        let base = if is_i {
            let is_other = |mb: usize| mb != NONE && !self.work.mbs[mb].is(INTRA_NXN);
            let context = is_other(self.near.left[0].0) as usize + is_other(self.near.top) as usize;
            if !self.cabac.bin(base + context) {
                return 0;
            }
            base + 2
        } else {
            if !self.cabac.bin(base) {
                return 0;
            }
            base
        };
        if self.cabac.terminate() {
            return 25;
        }
        let i = is_i as usize;
        let mut value = 1;
        value += 12 * self.cabac.bin(base + 1) as u32;
        if self.cabac.bin(base + 2) {
            value += 4 + 4 * self.cabac.bin(base + 2 + i) as u32;
        }
        value += 2 * self.cabac.bin(base + 3 + i) as u32;
        value + self.cabac.bin(base + 3 + 2 * i) as u32
    }

    /// Number of the type as in the tables of the specification
    pub fn cabac_type(&mut self) -> u32 {
        use crate::slice::SliceType::*;
        match self.slice.header.kind {
            I => self.cabac_intra_type(MB_TYPE_I, true),
            P => {
                let mut bin = |context: usize| self.cabac.bin(MB_TYPE_P + context);
                if bin(0) {
                    return 5 + self.cabac_intra_type(INTRA_IN_P, false);
                }
                match (bin(1), 0) {
                    (false, _) => 3 * bin(2) as u32,
                    (true, _) => 2 - bin(3) as u32,
                }
            }
            B => {
                let is_other = |mb: usize| mb != NONE && !self.work.mbs[mb].is(DIRECT);
                let context = is_other(self.near.left[0].0) as usize + is_other(self.near.top) as usize;
                let mut bin = |context: usize| self.cabac.bin(MB_TYPE_B + context) as u32;
                if bin(context) == 0 {
                    return 0;
                }
                if bin(3) == 0 {
                    return 1 + bin(5);
                }
                let mut value = bin(4) << 3;
                value |= bin(5) << 2;
                value |= bin(5) << 1;
                value |= bin(5);
                match value {
                    0..=7 => value + 3,
                    13 => 23 + self.cabac_intra_type(INTRA_IN_B, false),
                    14 => 11,
                    15 => 22,
                    _ => (value << 1 | bin(5)) - 4,
                }
            }
        }
    }

    pub fn cabac_sub_type(&mut self) -> u32 {
        if !self.slice.is_b() {
            let mut bin = |context: usize| self.cabac.bin(SUB_TYPE_P + context);
            return if bin(0) {
                0
            } else if !bin(1) {
                1
            } else if bin(2) {
                2
            } else {
                3
            };
        }
        let mut bin = |context: usize| self.cabac.bin(SUB_TYPE_B + context) as u32;
        if bin(0) == 0 {
            return 0;
        }
        if bin(1) == 0 {
            return 1 + bin(3);
        }
        let mut value = 3;
        if bin(2) == 1 {
            if bin(3) == 1 {
                return 11 + bin(3);
            }
            value += 4;
        }
        value += 2 * bin(3);
        value + bin(3)
    }

    pub fn cabac_transform_8x8(&mut self) -> bool {
        let is_large = |mb: usize| mb != NONE && self.work.mbs[mb].is(TRANSFORM_8X8);
        let context = is_large(self.near.left[0].0) as usize + is_large(self.near.top) as usize;
        self.cabac.bin(LARGE_TRANSFORM + context)
    }

    /// None if the mode is the expected one, otherwise a number that does not count that one
    pub fn cabac_intra_mode(&mut self) -> Option<u8> {
        if self.cabac.bin(PREV_MODE) {
            return None;
        }
        Some((0..3).map(|i| (self.cabac.bin(REM_MODE) as u8) << i).sum())
    }

    pub fn cabac_chroma_mode(&mut self) -> u8 {
        let is_other = |mb: usize| mb != NONE && self.work.mbs[mb].chroma_mode != 0;
        let context = is_other(self.near.left[0].0) as usize + is_other(self.near.top) as usize;
        if !self.cabac.bin(CHROMA_MODE + context) {
            0
        } else if !self.cabac.bin(CHROMA_MODE + 3) {
            1
        } else {
            2 + self.cabac.bin(CHROMA_MODE + 3) as u8
        }
    }

    /// Reference picture of an 8x8 block
    pub fn cabac_ref_index(&mut self, list: usize, quarter: usize) -> u32 {
        let (x, y) = (quarter & 1, quarter >> 1);
        let mbs = &self.work.mbs;
        let is_field = self.is_field_mb;
        let is_far = |mb: usize, quarter: usize| {
            // In a frame the numbers for two fields count like one.
            mb != NONE && mbs[mb].refs[list][quarter] as i32 > (self.is_mbaff && !is_field && mbs[mb].is(FIELD)) as i32
        };
        let left = if x > 0 {
            self.mb.refs[list][quarter - 1] > 0
        } else {
            let (mb, line) = self.near.left[y * 2];
            is_far(mb, (line >> 3) * 2 + 1)
        };
        let top = if y > 0 { self.mb.refs[list][quarter - 2] > 0 } else { is_far(self.near.top, 2 + x) };
        let mut context = left as usize + 2 * top as usize;
        let mut index = 0;
        while self.cabac.bin(REF_INDEX + context) {
            index += 1;
            context = (context >> 2) + 4;
            if index >= 32 {
                break;
            }
        }
        index
    }

    /// Difference of a motion vector. `block` is the first one of 4x4 samples in the partition.
    pub fn cabac_mvd(&mut self, list: usize, block: usize) -> [i32; 2] {
        let (x, y) = (block % 4, block / 4);
        let left = if x > 0 {
            self.mb.mvd[list][block - 1].map(|value| value as u32)
        } else {
            let (mb, line) = self.near.left[y];
            self.near_mvd(list, mb, line / 4 * 4 + 3)
        };
        let top = if y > 0 { self.mb.mvd[list][block - 4].map(|value| value as u32) } else { self.near_mvd(list, self.near.top, 12 + x) };
        [0, 1].map(|i| {
            let sum = left[i] + top[i];
            let base = MVD[i];
            let context = (sum >= 3) as usize + (sum > 32) as usize;
            if !self.cabac.bin(base + context) {
                return 0;
            }
            let mut value = 1;
            let mut context = 3;
            while value < 9 && self.cabac.bin(base + context) {
                value += 1;
                context = (context + 1).min(6);
            }
            if value == 9 {
                value += self.cabac.engine.exp_golomb(3);
            }
            if self.cabac.bypass() { -value } else { value }
        })
    }

    fn near_mvd(&self, list: usize, mb: usize, block: usize) -> [u32; 2] {
        if mb == NONE {
            return [0; 2];
        }
        let mb = &self.work.mbs[mb];
        let [x, mut y] = mb.mvd[list][block].map(|value| value as u32);
        if self.is_mbaff {
            match (self.is_field_mb, mb.is(FIELD)) {
                (true, false) => y /= 2,
                (false, true) => y *= 2,
                _ => {}
            }
        }
        [x, y]
    }

    /// Which blocks have coefficients, like in `Mb::cbp`
    pub fn cabac_cbp(&mut self, has_chroma: bool) -> u8 {
        let mbs = &self.work.mbs;
        let near_cbp = |mb: usize| if mb == NONE { 15 } else { mbs[mb].cbp };
        let mut cbp = 0u8;
        for quarter in 0..4 {
            let (x, y) = (quarter & 1, quarter >> 1);
            let left = if x > 0 {
                cbp >> (quarter - 1)
            } else {
                let (mb, line) = self.near.left[y * 2];
                near_cbp(mb) >> ((line >> 3) * 2 + 1)
            };
            let top = if y > 0 { cbp >> (quarter - 2) } else { near_cbp(self.near.top) >> (2 + x) };
            let context = (left & 1 == 0) as usize + 2 * (top & 1 == 0) as usize;
            cbp |= (self.cabac.bin(CBP_LUMA + context) as u8) << quarter;
        }
        if has_chroma {
            let chroma = [self.near.left[0].0, self.near.top].map(|mb| near_cbp(mb) >> 4);
            let context = (chroma[0] > 0) as usize + 2 * (chroma[1] > 0) as usize;
            if self.cabac.bin(CBP_CHROMA + context) {
                let context = 4 + (chroma[0] == 2) as usize + 2 * (chroma[1] == 2) as usize;
                cbp |= 16 << self.cabac.bin(CBP_CHROMA + context) as u8;
            }
        }
        cbp
    }

    pub fn cabac_qp_delta(&mut self) -> i32 {
        if !self.cabac.bin(QP_DELTA + self.has_qp_delta as usize) {
            return 0;
        }
        let mut value = 1;
        let mut context = 2;
        while self.cabac.bin(QP_DELTA + context) {
            context = 3;
            value += 1;
            if value > 200 {
                break;
            }
        }
        if value & 1 != 0 { (value + 1) / 2 } else { -value / 2 }
    }

    /// Reads the coefficients of a block to the positions of `scan`, and returns how many there are. `flags` says whether the blocks
    /// to the left and above have some, None if every block of this kind has coefficients. If there are factors the
    /// coefficients are multiplied by them.
    #[inline]
    pub fn cabac_block(&mut self, kind: usize, component: usize, flags: Option<[bool; 2]>, scan: &[u8], scale: Option<Scale>, out: usize) -> u32 {
        let copy = if self.is_444 { component } else { 0 };
        let contexts = &mut self.cabac.contexts.0[copy];
        let table = &COEFFICIENTS[kind];
        if let Some([left, top]) = flags {
            if !self.cabac.engine.bin(&mut contexts[table.coded + left as usize + 2 * top as usize]) {
                return 0;
            }
        }
        let is_field = self.is_field_scan as usize;
        // Registers are faster than the memory
        let mut engine = self.cabac.engine;
        let out: &mut [i32] = if kind == CHROMA_DC || kind == LUMA_DC { &mut self.dc[component] } else { &mut self.work.coefficients.0[component][out..] };
        let count = read_block(&mut engine, contexts, kind, is_field, scan, scale, out);
        self.cabac.engine = engine;
        count
    }
}

/// How coefficients are multiplied: factors by position, and the shift afterwards
#[derive(Clone, Copy)]
pub struct Scale<'a> {
    pub factors: &'a [i32],
    pub shift: u32,
}

impl Scale<'_> {
    #[inline(always)]
    pub fn apply(&self, value: i32, position: usize) -> i32 {
        value.wrapping_mul(self.factors[position]).wrapping_add(1 << self.shift >> 1) >> self.shift
    }
}

#[inline]
fn read_block(engine: &mut Engine, contexts: &mut [u8; TOTAL], kind: usize, is_field: usize, scan: &[u8], scale: Option<Scale>, out: &mut [i32]) -> u32 {
    let table = &COEFFICIENTS[kind];
    let (significant, last) = (table.significant[is_field], table.last[is_field]);
    let mut positions = [0u8; 64];
    let mut count = 0;
    let end = scan.len() - 1;
    let mut i = 0;
    loop {
        if i == end {
            // The last one is there if none was marked as the last before
            positions[count & 63] = scan[i];
            count += 1;
            break;
        }
        let (a, b) = match kind {
            LUMA_8X8 => (SIGNIFICANT_8X8[is_field][i] as usize, LAST_8X8[i] as usize),
            CHROMA_DC => {
                let context = (i / (scan.len() / 4)).min(2);
                (context, context)
            }
            _ => (i, i),
        };
        if engine.bin(&mut contexts[significant + a]) {
            positions[count & 63] = scan[i];
            count += 1;
            if engine.bin(&mut contexts[last + b]) {
                break;
            }
        }
        i += 1;
    }
    let levels: &mut [u8; 10] = (&mut contexts[table.level..table.level + 10]).try_into().unwrap();
    let max_large = if kind == CHROMA_DC { 3 } else { 4 };
    let (mut ones, mut large) = (1, 0);
    for &position in positions[..count.min(64)].iter().rev() {
        let mut value = 1;
        if engine.bin(&mut levels[if large > 0 { 0 } else { ones }]) {
            value = 2;
            let context = 5 + large.min(max_large);
            while value < 15 && engine.bin(&mut levels[context]) {
                value += 1;
            }
            if value == 15 {
                value += engine.exp_golomb(0);
            }
            large += 1;
        } else {
            ones = (ones + 1).min(4);
        }
        let value = if engine.bypass() { -value } else { value };
        let position = position as usize;
        out[position] = match &scale {
            Some(scale) => scale.apply(value, position),
            None => value,
        };
    }
    count as u32
}
