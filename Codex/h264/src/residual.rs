//! Coefficients of a macroblock, and how they become samples together with the intra prediction.

use crate::cabac_syntax::*;
use crate::intra::{self, Around, Target};
use crate::macroblock::{SliceDecoder, DAMAGED};
use crate::near::{Pairs, NONE};
use crate::tables::*;
use crate::transform::{self, Sum};
use crate::work::*;
use codex_common::Result;

impl SliceDecoder<'_> {
    /// Reads all coefficients, already multiplied by their factors. `has_delta` says whether the quantizer can change.
    pub fn residual(&mut self, has_delta: bool) -> Result<()> {
        if !has_delta {
            self.has_qp_delta = false;
            return Ok(());
        }
        let delta = if self.is_cabac { self.cabac_qp_delta() } else { self.bits.se() };
        self.has_qp_delta = delta != 0;
        let offset = 6 * (self.sps.bit_depth as i32 - 8);
        if !(-26 - offset / 2..=25 + offset / 2).contains(&delta) {
            return Err(DAMAGED);
        }
        self.qp = (self.qp + delta + offset + 52 + offset).rem_euclid(52 + offset) - offset;
        self.is_lossless = self.sps.is_lossless_possible && self.qp + offset == 0;

        for component in 0..if self.is_444 { 3 } else { 1 } {
            self.luma_residual(component)?;
        }
        if self.has_chroma && self.mb.cbp >> 4 != 0 {
            self.chroma_residual()?;
        }
        Ok(())
    }

    /// Quantizer with the offset of the bit depth
    fn quantizer(&self, component: usize) -> usize {
        let qp = if component == 0 { self.qp } else { self.slice.params.chroma_qp(component, self.qp) };
        (qp + 6 * (self.sps.bit_depth as i32 - 8)) as usize
    }

    fn luma_residual(&mut self, component: usize) -> Result<()> {
        let factors = &self.slice.params.factors;
        let qp = self.quantizer(component);
        let is_inter = !self.mb.is(INTRA) as usize;
        let four = Scale { factors: &factors.four[component + 3 * is_inter][qp], shift: 4 };
        let four = Some(four).filter(|_| !self.is_lossless);
        let scan = if self.is_field_scan { &FIELD_4X4 } else { &ZIGZAG_4X4 };
        let (mut kind, mut scan) = (LUMA_4X4, &scan[..]);
        if self.mb.is(INTRA_16X16) {
            let count = if self.is_cabac {
                let is_coded = |mb: usize| if mb == NONE { true } else { self.work.mbs[mb].dc >> component & 1 != 0 };
                let flags = [is_coded(self.near.left[0].0), is_coded(self.near.top)];
                self.cabac_block(LUMA_DC, component, Some(flags), scan, None, 0)
            } else {
                let expected = self.expected_count(component, 0, false);
                self.cavlc_block(LUMA_DC, component, expected, scan, None, 0)?
            };
            self.mb.dc |= ((count > 0) as u8) << component;
            (kind, scan) = (LUMA_AC, &scan[1..]);
        }
        for quarter in 0..4 {
            if self.mb.cbp >> quarter & 1 == 0 {
                continue;
            }
            let first = quarter * 4;
            if self.mb.is(TRANSFORM_8X8) {
                let eight = Scale { factors: &factors.eight[component * 2 + is_inter][qp], shift: 6 };
                let eight = Some(eight).filter(|_| !self.is_lossless);
                let mut total = 0;
                if self.is_cabac {
                    let flags = if self.is_444 { Some(self.near_large_flags(component, BLOCKS[first])) } else { None };
                    let scan = if self.is_field_scan { &FIELD_8X8 } else { &ZIGZAG_8X8 };
                    total = self.cabac_block(LUMA_8X8, component, flags, scan, eight, quarter * 64);
                    for &block in &BLOCKS[first..first + 4] {
                        self.mb.counts[component][block] = total as u8;
                    }
                } else {
                    let scans = if self.is_field_scan { &FIELD_SPLIT } else { &ZIGZAG_SPLIT };
                    for (&block, scan) in BLOCKS[first..first + 4].iter().zip(scans) {
                        let expected = self.expected_count(component, block, false);
                        let count = self.cavlc_block(LUMA_8X8, component, expected, scan, eight, quarter * 64)?;
                        self.mb.counts[component][block] = count as u8;
                        total += count;
                    }
                }
                // Only luma counts for the deblocking, also in the other components of 4:4:4
                if total > 0 && component == 0 {
                    self.mb.coded |= 0x33 << BLOCKS[first];
                }
                continue;
            }
            for &block in &BLOCKS[first..first + 4] {
                let count = if self.is_cabac {
                    let flags = self.near_flags(component, block, kind);
                    self.cabac_block(kind, component, Some(flags), scan, four, block * 16)
                } else {
                    let expected = self.expected_count(component, block, false);
                    self.cavlc_block(kind, component, expected, scan, four, block * 16)?
                };
                self.mb.counts[component][block] = count as u8;
                self.mb.coded |= ((count > 0 && component == 0) as u16) << block;
            }
        }
        Ok(())
    }

    /// Whether the 8x8 blocks to the left and above have coefficients, but only if they are transformed as a whole
    fn near_large_flags(&self, component: usize, block: usize) -> [bool; 2] {
        let mut flags = self.near_flags(component, block, LUMA_8X8);
        let is_small = |mb: usize| mb != NONE && !self.work.mbs[mb].is(TRANSFORM_8X8 | PCM);
        if block % 4 == 0 && is_small(self.near.left[block / 4].0) {
            flags[0] = false;
        }
        if block < 4 && is_small(self.near.top) {
            flags[1] = false;
        }
        flags
    }

    fn chroma_residual(&mut self) -> Result<()> {
        let is_422 = self.shift.1 == 0;
        let dc_scan: &[u8] = if is_422 { &CHROMA_DC_422 } else { &CHROMA_DC_420 };
        for component in 1..3 {
            let count = if self.is_cabac {
                let is_coded = |mb: usize| if mb == NONE { self.mb.is(INTRA) } else { self.work.mbs[mb].dc >> component & 1 != 0 };
                let flags = [is_coded(self.near.left[0].0), is_coded(self.near.top)];
                self.cabac_block(CHROMA_DC, component, Some(flags), dc_scan, None, 0)
            } else {
                self.cavlc_block(CHROMA_DC, component, 0, dc_scan, None, 0)?
            };
            self.mb.dc |= ((count > 0) as u8) << component;
        }
        if self.mb.cbp >> 4 != 2 {
            return Ok(());
        }
        let params = &*self.slice.params;
        let is_inter = !self.mb.is(INTRA) as usize;
        let scan = if self.is_field_scan { &FIELD_4X4[1..] } else { &ZIGZAG_4X4[1..] };
        for component in 1..3 {
            let qp = self.quantizer(component);
            let scale = Scale { factors: &params.factors.four[component + 3 * is_inter][qp], shift: 4 };
            let scale = Some(scale).filter(|_| !self.is_lossless);
            for i in 0..if is_422 { 8 } else { 4 } {
                let block = i / 2 * 4 + i % 2;
                let count = if self.is_cabac {
                    let flags = self.near_flags(component, block, CHROMA_AC);
                    self.cabac_block(CHROMA_AC, component, Some(flags), scan, scale, block * 16)
                } else {
                    let expected = self.expected_count(component, block, true);
                    self.cavlc_block(CHROMA_AC, component, expected, scan, scale, block * 16)?
                };
                self.mb.counts[component][block] = count as u8;
            }
        }
        Ok(())
    }

    fn gray(&self) -> u16 {
        1 << (self.sps.bit_depth - 1)
    }

    fn max(&self) -> i32 {
        (1 << self.sps.bit_depth) - 1
    }

    fn is_usable(&self, mb: usize) -> bool {
        mb != NONE && (!self.slice.params.pps.is_intra_constrained || self.work.mbs[mb].is(INTRA))
    }

    /// Whether the samples to the left can be used for the intra prediction, for every 4 lines
    fn usable_left(&self) -> [bool; 4] {
        let near = &self.near;
        if self.is_mbaff && !self.is_field_mb && near.left[0].0 != NONE && self.work.mbs[near.left[0].0].is(FIELD) {
            // The lines alternate between both macroblocks.
            let pairs = Pairs::new(&self.work.mbs, self.width, self.index, self.mb.slice);
            return [self.is_usable(pairs.left) && self.is_usable(pairs.left + self.width); 4];
        }
        near.left.map(|(mb, _)| self.is_usable(mb))
    }

    /// Intra prediction of 4x4 or 8x8 blocks, and their differences
    pub fn reconstruct_nxn(&mut self) -> Result<()> {
        let left = self.usable_left();
        let (top, top_right, top_left) = (self.is_usable(self.near.top), self.is_usable(self.near.top_right), self.is_usable(self.near.top_left.0));
        let (gray, max) = (self.gray(), self.max());
        let is_large = self.mb.is(TRANSFORM_8X8);
        for component in 0..if self.is_444 { 3 } else { 1 } {
            let (start, step) = self.place(component);
            for i in (0..16).step_by(if is_large { 4 } else { 1 }) {
                let block = BLOCKS[i];
                let (x, y) = (block % 4, block / 4);
                let size = if is_large { 2 } else { 1 };
                let has_top_right = match (x + size, y) {
                    (4, 0) => top_right,
                    (_, 0) => top,
                    (4, _) => false,
                    // Blocks that come later
                    _ if is_large => true,
                    _ => !matches!(i, 3 | 7 | 11 | 13 | 15 | 5),
                };
                let around = Around {
                    left: x > 0 || left[y] && left[y + size - 1],
                    top: y > 0 || top,
                    top_left: match (x, y) {
                        (0, 0) => top_left,
                        (0, _) => left[y - 1],
                        (_, 0) => top,
                        _ => true,
                    },
                    top_right: has_top_right,
                };
                let pos = start + y * 4 * step + x * 4;
                let mode = self.mb.modes[block];
                let mut target = Target { plane: &mut self.work.planes[component], pos, step, gray };
                let is_fine = if is_large { intra::predict_8x8(&mut target, mode, around) } else { intra::predict_4x4(&mut target, mode, around) };
                if !is_fine {
                    return Err(DAMAGED);
                }
                let count = self.mb.counts[component][block] as u32;
                if self.is_lossless {
                    let sum = match mode {
                        intra::VERTICAL => Sum::Vertical,
                        intra::HORIZONTAL => Sum::Horizontal,
                        _ => Sum::No,
                    };
                    let out = &mut self.work.planes[component][pos..];
                    let coefficients = &mut self.work.coefficients.0[component];
                    if is_large {
                        transform::add_lossless(out, step, &mut coefficients[i * 16..], 8, sum, max);
                    } else {
                        transform::add_lossless(out, step, &mut coefficients[block * 16..], 4, sum, max);
                    }
                } else if is_large {
                    self.add_large(component, i / 4, pos, step, max);
                } else if count > 0 {
                    self.add_small(component, block, pos, step, max, count);
                }
            }
        }
        self.reconstruct_chroma()
    }

    pub fn reconstruct_16x16(&mut self, mode: u8) -> Result<()> {
        let around = self.usable();
        let (gray, max) = (self.gray(), self.max());
        for component in 0..if self.is_444 { 3 } else { 1 } {
            let (pos, step) = self.place(component);
            let mut target = Target { plane: &mut self.work.planes[component], pos, step, gray };
            if !intra::predict_16x16(&mut target, mode, around) {
                return Err(DAMAGED);
            }
            let has_dc = self.mb.dc >> component & 1 != 0;
            if has_dc {
                if !self.is_lossless {
                    let factor = self.slice.params.factors.four[component][self.quantizer(component)][0];
                    transform::luma_dc(&mut self.dc[component], factor);
                }
                for block in 0..16 {
                    self.work.coefficients.0[component][block * 16] = self.dc[component][block];
                }
                self.dc[component] = [0; 16];
            }
            if self.is_lossless {
                self.lossless_whole(component, pos, step, 4, 4, mode == intra::VERTICAL, mode == intra::HORIZONTAL, max);
            } else if has_dc || self.mb.cbp & 15 != 0 {
                for block in 0..16 {
                    self.add_any(component, block, pos + block / 4 * 4 * step + block % 4 * 4, step, max);
                }
            }
        }
        self.reconstruct_chroma()
    }

    fn usable(&self) -> Around {
        Around {
            left: self.usable_left() == [true; 4],
            top: self.is_usable(self.near.top),
            top_left: self.is_usable(self.near.top_left.0),
            top_right: false,
        }
    }

    fn reconstruct_chroma(&mut self) -> Result<()> {
        if !self.has_chroma {
            return Ok(());
        }
        let around = self.usable();
        let left = self.usable_left();
        let gray = self.gray();
        let is_422 = self.shift.1 == 0;
        for component in 1..3 {
            let (pos, step) = self.place(component);
            let mut target = Target { plane: &mut self.work.planes[component], pos, step, gray };
            let mode = self.mb.chroma_mode;
            let is_fine = if is_422 {
                intra::predict_chroma::<16>(&mut target, mode, around, left)
            } else {
                intra::predict_chroma::<8>(&mut target, mode, around, [left[0], left[2], false, false])
            };
            if !is_fine {
                return Err(DAMAGED);
            }
        }
        self.add_chroma();
        Ok(())
    }

    /// Adds the differences of inter prediction.
    pub fn add_residual(&mut self) {
        let max = self.max();
        if self.mb.cbp & 15 != 0 {
            for component in 0..if self.is_444 { 3 } else { 1 } {
                let (start, step) = self.place(component);
                let is_large = self.mb.is(TRANSFORM_8X8);
                for i in (0..16).step_by(if is_large { 4 } else { 1 }) {
                    let block = BLOCKS[i];
                    let pos = start + block / 4 * 4 * step + block % 4 * 4;
                    if self.is_lossless {
                        let (offset, size) = if is_large { (i * 16, 8) } else { (block * 16, 4) };
                        let coefficients = &mut self.work.coefficients.0[component][offset..];
                        transform::add_lossless(&mut self.work.planes[component][pos..], step, coefficients, size, Sum::No, max);
                    } else if is_large {
                        self.add_large(component, i / 4, pos, step, max);
                    } else {
                        let count = self.mb.counts[component][block] as u32;
                        if count > 0 {
                            self.add_small(component, block, pos, step, max, count);
                        }
                    }
                }
            }
        }
        if self.has_chroma {
            self.add_chroma();
        }
    }

    fn add_chroma(&mut self) {
        if self.mb.cbp >> 4 == 0 {
            return;
        }
        let max = self.max();
        let is_422 = self.shift.1 == 0;
        let is_inter = !self.mb.is(INTRA) as usize;
        for component in 1..3 {
            let (start, step) = self.place(component);
            let has_dc = self.mb.dc >> component & 1 != 0;
            if has_dc {
                let dc: &mut [i32; 8] = (&mut self.dc[component][..8]).try_into().unwrap();
                if !self.is_lossless {
                    let factors = &self.slice.params.factors.four[component + 3 * is_inter];
                    let offset = 6 * (self.sps.bit_depth as i32 - 8);
                    let qp = (self.slice.params.chroma_qp(component, self.qp) + offset) as usize;
                    if !is_422 {
                        transform::chroma_dc_420(dc, factors[qp][0]);
                    } else if let Some(factors) = factors.get(qp + 3) {
                        transform::chroma_dc_422(dc, factors[0]);
                    } else {
                        // The table ends here, but 6 steps are the same as twice the factor.
                        transform::chroma_dc_422(dc, factors[qp - 3][0] * 2);
                    }
                }
                for i in 0..8 {
                    self.work.coefficients.0[component][(i / 2 * 4 + i % 2) * 16] = dc[i];
                    dc[i] = 0;
                }
            }
            let rows = if is_422 { 4 } else { 2 };
            if self.is_lossless {
                let is_intra = is_inter == 0;
                let mode = self.mb.chroma_mode;
                self.lossless_whole(component, start, step, 2, rows, is_intra && mode == 2, is_intra && mode == 1, max);
            } else if has_dc || self.mb.cbp >> 4 == 2 {
                for i in 0..rows * 2 {
                    self.add_any(component, i / 2 * 4 + i % 2, start + i / 2 * 4 * step + i % 2 * 4, step, max);
                }
            }
        }
    }

    /// Lossless blocks of which the differences are added up over the whole macroblock
    #[allow(clippy::too_many_arguments)]
    fn lossless_whole(&mut self, component: usize, pos: usize, step: usize, columns: usize, rows: usize, is_vertical: bool, is_horizontal: bool, max: i32) {
        let coefficients = &mut self.work.coefficients.0[component];
        let at = |x: usize, y: usize| (y / 4 * 4 + x / 4) * 16 + y % 4 * 4 + x % 4;
        for y in 0..rows * 4 {
            for x in 0..columns * 4 {
                let before = if is_vertical && y > 0 {
                    coefficients[at(x, y - 1)]
                } else if is_horizontal && x > 0 {
                    coefficients[at(x - 1, y)]
                } else {
                    0
                };
                let value = coefficients[at(x, y)].wrapping_add(before);
                coefficients[at(x, y)] = value;
                let out = &mut self.work.planes[component][pos + y * step + x];
                *out = (*out as i32).wrapping_add(value).clamp(0, max) as u16;
            }
        }
        coefficients.fill(0);
    }

    #[inline]
    fn add_small(&mut self, component: usize, block: usize, pos: usize, step: usize, max: i32, count: u32) {
        let coefficients = &mut self.work.coefficients.0[component][block * 16..][..16];
        let out = &mut self.work.planes[component][pos..];
        if count == 1 && coefficients[0] != 0 {
            transform::add_dc::<4>(out, step, coefficients, max);
        } else {
            transform::add_4x4(out, step, coefficients, max);
        }
    }

    /// Adds a block with a DC coefficient that was transformed separately.
    #[inline]
    fn add_any(&mut self, component: usize, block: usize, pos: usize, step: usize, max: i32) {
        let coefficients = &mut self.work.coefficients.0[component][block * 16..][..16];
        let out = &mut self.work.planes[component][pos..];
        if self.mb.counts[component][block] > 0 {
            transform::add_4x4(out, step, coefficients, max);
        } else if coefficients[0] != 0 {
            transform::add_dc::<4>(out, step, coefficients, max);
        }
    }

    #[inline]
    fn add_large(&mut self, component: usize, quarter: usize, pos: usize, step: usize, max: i32) {
        let counts = &self.mb.counts[component];
        let count: u32 = BLOCKS[quarter * 4..quarter * 4 + 4].iter().map(|&block| counts[block] as u32).sum();
        if count == 0 {
            return;
        }
        let is_single = count == if self.is_cabac { 4 } else { 1 };
        let coefficients = &mut self.work.coefficients.0[component][quarter * 64..][..64];
        let out = &mut self.work.planes[component][pos..];
        if is_single && coefficients[0] != 0 {
            transform::add_dc::<8>(out, step, coefficients, max);
        } else {
            transform::add_8x8(out, step, coefficients, max);
        }
    }
}
