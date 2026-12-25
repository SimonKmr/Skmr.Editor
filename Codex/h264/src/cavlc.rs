//! Syntax elements in slices without arithmetic coding, chapters 9.1 and 9.2.

use crate::cabac_syntax::{Scale, CHROMA_AC, CHROMA_DC, LUMA_DC};
use crate::macroblock::SliceDecoder;
use crate::near::NONE;
use crate::vlc::{Table, CHROMA_COUNTS, CHROMA_ZEROS_420, CHROMA_ZEROS_422, COUNTS, RUNS, ZEROS};
use crate::work::*;
use codex_common::{Error, Result};

/// `Mb::cbp` for every code, for intra and inter prediction
#[rustfmt::skip]
static CBP: [[u8; 48]; 2] = [
    [
        47, 31, 15, 0, 23, 27, 29, 30, 7, 11, 13, 14, 39, 43, 45, 46, 16, 3, 5, 10, 12, 19, 21, 26,
        28, 35, 37, 42, 44, 1, 2, 4, 8, 17, 18, 20, 24, 6, 9, 22, 25, 32, 33, 34, 36, 40, 38, 41,
    ],
    [
        0, 16, 1, 2, 4, 8, 32, 3, 5, 10, 12, 15, 47, 7, 11, 13, 14, 6, 9, 31, 35, 37, 42, 44,
        33, 34, 36, 40, 39, 43, 45, 46, 17, 18, 20, 24, 19, 21, 26, 28, 23, 27, 29, 30, 22, 25, 38, 41,
    ],
];
/// The same without chroma, or if it is coded like luma
static CBP_GRAY: [[u8; 16]; 2] = [[15, 0, 7, 11, 13, 14, 3, 5, 10, 12, 1, 2, 4, 8, 6, 9], [0, 1, 2, 4, 8, 3, 5, 10, 12, 15, 7, 11, 13, 14, 6, 9]];

impl SliceDecoder<'_> {
    pub fn cavlc_intra_mode(&mut self) -> Option<u8> {
        if self.bits.flag() { None } else { Some(self.bits.bits(3) as u8) }
    }

    pub fn cavlc_ref_index(&mut self, count: usize) -> u32 {
        if count == 2 { 1 - self.bits.bits(1) } else { self.bits.ue() }
    }

    pub fn cavlc_mvd(&mut self) -> [i32; 2] {
        [self.bits.se(), self.bits.se()]
    }

    pub fn cavlc_cbp(&mut self, has_chroma: bool) -> Result<u8> {
        let is_inter = !self.mb.is(INTRA) as usize;
        Ok(if has_chroma { CBP[is_inter][self.bits.ue_max(47)? as usize] } else { CBP_GRAY[is_inter][self.bits.ue_max(15)? as usize] })
    }

    /// Number of coefficients that is expected in a block, from the blocks to the left and above
    pub fn expected_count(&self, component: usize, block: usize, is_chroma: bool) -> usize {
        let (left, top) = self.near_counts(component, block, is_chroma);
        match (left, top) {
            (Some(left), Some(top)) => (left as usize + top as usize + 1) >> 1,
            (Some(count), None) | (None, Some(count)) => count as usize,
            _ => 0,
        }
    }

    /// Number of coefficients in the blocks to the left and above. The blocks have always 4 in a line, also with chroma.
    #[inline]
    pub fn near_counts(&self, component: usize, block: usize, is_chroma: bool) -> (Option<u8>, Option<u8>) {
        let (x, y) = (block % 4, block / 4);
        let (columns, rows, line_shift) = if is_chroma { (2, 4 >> self.shift.1, 2 + self.shift.1) } else { (4, 4, 2) };
        let left = if x > 0 {
            Some(self.mb.counts[component][block - 1])
        } else {
            let (mb, line) = self.near.left[y * 4 / rows];
            if mb == NONE { None } else { Some(self.work.mbs[mb].counts[component][(line >> line_shift) * 4 + columns - 1]) }
        };
        let top = if y > 0 {
            Some(self.mb.counts[component][block - 4])
        } else if self.near.top == NONE {
            None
        } else {
            Some(self.work.mbs[self.near.top].counts[component][(rows - 1) * 4 + x])
        };
        (left, top)
    }

    /// Like `cabac_block`, but `expected` decides which code is used for the number of coefficients.
    pub fn cavlc_block(&mut self, kind: usize, component: usize, expected: usize, scan: &[u8], scale: Option<Scale>, out: usize) -> Result<u32> {
        let bits = &mut self.bits;
        let max = scan.len();
        let is_dc = kind == CHROMA_DC;
        let token = if is_dc {
            CHROMA_COUNTS[(max == 8) as usize].read(bits)?
        } else if expected >= 8 {
            // 6 bits: the number minus 1 and the number of ones, or 3 for no coefficients
            match bits.bits(6) {
                3 => 0,
                code => code + 4,
            }
        } else {
            COUNTS[[0, 0, 1, 1, 2, 2, 2, 2][expected]].read(bits)?
        };
        let (count, ones) = (token as usize >> 2, token as usize & 3);
        if count > max || ones > count {
            return Err(Error::Invalid("too many coefficients"));
        }
        if count == 0 {
            return Ok(0);
        }
        let mut levels = [0; 16];
        for level in &mut levels[..ones] {
            *level = if bits.flag() { -1 } else { 1 };
        }
        let mut size = (count > 10 && ones < 3) as u32;
        for i in ones..count {
            let prefix = bits.peek().leading_zeros();
            if prefix > 25 {
                return Err(Error::Invalid("a coefficient is too large"));
            }
            bits.skip(prefix + 1);
            let suffix_size = match prefix {
                14 if size == 0 => 4,
                0..=14 => size,
                _ => prefix - 3,
            };
            let mut code = (prefix.min(15) << size) + bits.bits(suffix_size);
            if prefix >= 15 && size == 0 {
                code += 15;
            }
            if prefix >= 16 {
                code += (1 << (prefix - 3)) - 4096;
            }
            if i == ones && ones < 3 {
                code += 2;
            }
            let value = (code as i32 + 2) >> 1;
            levels[i] = if code & 1 != 0 { -((code as i32 + 1) >> 1) } else { value };
            if size == 0 {
                size = 1;
            }
            if value.max(-levels[i]) > 3 << (size - 1) && size < 6 {
                size += 1;
            }
        }
        let mut zeros = 0;
        if count < max {
            let tables: &[Table] = match (is_dc, max) {
                (false, _) => &ZEROS,
                (true, 4) => &CHROMA_ZEROS_420,
                _ => &CHROMA_ZEROS_422,
            };
            zeros = tables[count - 1].read(bits)? as usize;
            if count + zeros > max {
                return Err(Error::Invalid("too many coefficients"));
            }
        }
        let out: &mut [i32] = if is_dc || kind == LUMA_DC { &mut self.dc[component] } else { &mut self.work.coefficients.0[component][out..] };
        let mut place = count + zeros;
        for (i, &level) in levels[..count].iter().enumerate() {
            place -= 1;
            let position = scan[place] as usize;
            out[position] = match &scale {
                Some(scale) => scale.apply(level, position),
                None => level,
            };
            if zeros > 0 && i + 1 < count {
                let run = RUNS[zeros.min(7) - 1].read(bits)? as usize;
                if run > zeros {
                    return Err(Error::Invalid("too many coefficients"));
                }
                zeros -= run;
                place -= run;
            }
        }
        Ok(count as u32)
    }

    /// Whether the blocks to the left and above have coefficients, as contexts for the arithmetic coding
    #[inline]
    pub fn near_flags(&self, component: usize, block: usize, kind: usize) -> [bool; 2] {
        let (left, top) = self.near_counts(component, block, kind == CHROMA_AC);
        [left, top].map(|count| count.map_or(self.mb.is(INTRA), |count| count > 0))
    }
}
