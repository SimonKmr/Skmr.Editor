//! Decodes the macroblocks of a slice.

use crate::bits::Bits;
use crate::cabac::Cabac;
use crate::contexts::Contexts;
use crate::direct::Direct;
use crate::inter::Buffers;
use crate::near::{Near, Pairs, NONE};
use crate::picture::Mv;
use crate::slice::{Header, SliceType, Structure};
use crate::sps::Sps;
use crate::tables::*;
use crate::vectors::Grid;
use crate::work::*;
use codex_common::{Chroma, Error, Result};

pub const DAMAGED: Error = Error::Invalid("a macroblock is damaged");

pub struct SliceDecoder<'a> {
    pub job: &'a Job,
    pub sps: &'a Sps,
    pub slice: &'a Slice,
    pub header: &'a Header,
    pub work: &'a mut Work,
    pub buffers: &'a mut Buffers,
    pub cabac: Cabac<'a>,
    pub bits: Bits<'a>,
    pub is_cabac: bool,
    /// Number of the slice plus 1
    number: u32,
    pub width: usize,
    /// Shift of width and height of the color
    pub shift: (u32, u32),
    pub components: usize,
    /// The color is coded like luma.
    pub is_444: bool,
    pub has_chroma: bool,

    /// Index of the current macroblock, its column and line
    pub index: usize,
    pub x: usize,
    pub y: usize,
    /// The frame consists of pairs of macroblocks that can contain fields.
    pub is_mbaff: bool,
    /// The current pair contains fields.
    pub is_field_mb: bool,
    /// Coefficients are in the order for fields.
    pub is_field_scan: bool,
    pub near: Near,
    pub mb: Mb,
    pub motion: Motion,
    pub grid: Box<Grid>,
    pub direct: Direct,
    pub qp: i32,
    /// The macroblock before changed the quantizer.
    pub has_qp_delta: bool,
    pub is_lossless: bool,
    /// Coefficients that are transformed on their own
    pub dc: [[i32; 16]; 3],
}

/// Decodes a slice, and gives the finished lines to the picture.
pub fn decode(job: &Job, number: usize, work: &mut Work, buffers: &mut Buffers) -> Result<()> {
    let slice = &job.slices[number];
    let (header, params) = (&slice.header, &slice.params);
    let sps = &*params.sps;
    let is_mbaff = job.picture.has_mbaff;
    let mut bits = Bits::new(&slice.data);
    bits.skip(slice.start);
    let is_cabac = params.pps.is_cabac;
    if is_cabac {
        bits.align();
    }
    let cabac = Cabac::new(slice.data.get(bits.byte_pos()..).unwrap_or(&[]), Contexts::new(header.cabac_table, header.qp));
    let mut decoder = SliceDecoder {
        job,
        sps,
        slice,
        header,
        cabac,
        bits,
        is_cabac,
        number: number as u32 + 1,
        width: sps.width_mbs,
        shift: sps.shift(1),
        components: sps.components(),
        is_444: sps.chroma == Chroma::Yuv444,
        has_chroma: matches!(sps.chroma, Chroma::Yuv420 | Chroma::Yuv422),
        index: 0,
        x: 0,
        y: 0,
        is_mbaff,
        is_field_mb: false,
        is_field_scan: header.structure.is_field(),
        near: Near::EMPTY,
        mb: Mb::EMPTY,
        motion: Motion::NONE,
        grid: Box::default(),
        direct: Direct::new(job, slice),
        qp: header.qp,
        has_qp_delta: false,
        is_lossless: false,
        dc: [[0; 16]; 3],
        work,
        buffers,
    };
    let result = if is_cabac { decoder.cabac_slice() } else { decoder.cavlc_slice() };
    if result.is_err() {
        decoder.work.coefficients.0 = [[0; 256]; 3];
    }
    result
}

impl<'a> SliceDecoder<'a> {
    fn cabac_slice(&mut self) -> Result<()> {
        let is_i = self.header.kind == SliceType::I;
        // What was already read about the lower macroblock of a pair: whether it is skipped
        let mut lower_skip = None;
        for address in self.header.first_mb.. {
            self.locate(address)?;
            let is_upper = self.is_mbaff && address % 2 == 0;
            if is_upper {
                self.guess_field();
            }
            let is_skipped = match lower_skip.take() {
                Some(is_skipped) => is_skipped,
                None if is_i => false,
                None => self.cabac_skip(),
            };
            if is_skipped && is_upper {
                lower_skip = Some(self.look_ahead(address)?);
            } else if is_upper {
                self.read_field();
            }
            if is_skipped {
                self.skipped()?;
            } else {
                self.coded()?;
            }
            if self.cabac.is_exhausted() {
                return Err(Error::Invalid("the data ends too early"));
            }
            if !is_upper && self.cabac.terminate() {
                return Ok(());
            }
        }
        Ok(())
    }

    /// If the upper macroblock of a pair is skipped, only the lower one says whether they contain fields. Returns whether that one is
    /// skipped too.
    fn look_ahead(&mut self, address: usize) -> Result<bool> {
        let upper = self.index;
        let field = if self.is_field_mb { FIELD } else { 0 };
        self.work.mbs[upper] = Mb { slice: self.number, flags: SKIP | DIRECT | field, ..Mb::EMPTY };
        self.locate(address + 1)?;
        let is_skipped = self.cabac_skip();
        if !is_skipped {
            self.read_field();
        }
        self.work.mbs[upper].slice = 0;
        self.locate(address)?;
        Ok(is_skipped)
    }

    fn cavlc_slice(&mut self) -> Result<()> {
        let is_i = self.header.kind == SliceType::I;
        let mut run = None;
        // The type of the pair was already read with the upper macroblock.
        let mut is_field_known = false;
        for address in self.header.first_mb.. {
            self.locate(address)?;
            let is_upper = self.is_mbaff && address % 2 == 0;
            if is_upper {
                self.guess_field();
            }
            if !is_i && run.is_none() {
                run = Some(self.bits.ue());
            }
            if let Some(count @ 1..) = run {
                run = Some(count - 1);
                if is_upper && count == 1 && self.bits.has_more() {
                    self.read_field();
                    is_field_known = true;
                }
                self.skipped()?;
            } else {
                run = None;
                if is_upper || (self.is_mbaff && self.is_upper_skipped() && !is_field_known) {
                    self.read_field();
                }
                is_field_known = false;
                self.coded()?;
            }
            self.bits.check()?;
            if run.is_none_or(|count| count == 0) && !self.bits.has_more() {
                return Ok(());
            }
        }
        Ok(())
    }

    fn is_upper_skipped(&self) -> bool {
        self.work.mbs[self.index - self.width].is(SKIP)
    }

    /// Moves to a macroblock.
    fn locate(&mut self, address: usize) -> Result<()> {
        let width = self.width;
        self.index = if self.is_mbaff { address / 2 / width * 2 * width + address / 2 % width + address % 2 * width } else { address };
        if self.work.mbs.get(self.index).is_none_or(|mb| mb.slice != 0) {
            return Err(Error::Invalid("a slice contains too many macroblocks"));
        }
        self.x = self.index % width;
        self.y = self.index / width;
        self.look_around();
        Ok(())
    }

    fn guess_field(&mut self) {
        let is_field = Pairs::new(&self.work.mbs, self.width, self.index, self.number).guess_field();
        self.set_field(is_field);
    }

    fn set_field(&mut self, is_field: bool) {
        self.is_field_mb = is_field;
        self.is_field_scan = is_field;
        self.look_around();
    }

    fn look_around(&mut self) {
        self.near = if self.is_mbaff {
            Near::in_pairs(&self.work.mbs, self.width, self.index, self.number, self.is_field_mb)
        } else {
            Near::new(&self.work.mbs, self.width, self.index, self.number)
        };
    }

    /// Reads whether a pair of macroblocks contains fields.
    fn read_field(&mut self) {
        let is_field = if self.is_cabac {
            let pairs = Pairs::new(&self.work.mbs, self.width, self.index, self.number);
            let (left, top) = (pairs.left, pairs.top);
            self.cabac_field(left, top)
        } else {
            self.bits.flag()
        };
        self.set_field(is_field);
    }

    fn start(&mut self, flags: u16) {
        let field = if self.is_mbaff && self.is_field_mb { FIELD } else { 0 };
        self.mb = Mb { slice: self.number, flags: flags | field, ..Mb::EMPTY };
    }

    fn finish(&mut self) {
        self.mb.qp = self.qp as i8;
        if self.mb.is(PCM) {
            // The deblocking takes the smallest one. For more than 8 bits that is what other decoders and encoders do too.
            self.mb.qp = -6 * (self.sps.bit_depth as i8 - 8);
        }
        self.work.mbs[self.index] = self.mb.clone();
        self.work.motion[self.index] = self.motion;
        self.work.finish_mb(self.job, self.index);
    }

    fn skipped(&mut self) -> Result<()> {
        self.has_qp_delta = false;
        self.motion = Motion::NONE;
        if self.slice.is_b() {
            self.start(SKIP | DIRECT);
            self.load_grid();
            self.predict_direct(15)?;
        } else {
            self.start(SKIP | WHOLE);
            self.load_grid();
            self.predict_skipped();
        }
        self.predict_inter();
        self.finish();
        Ok(())
    }

    fn coded(&mut self) -> Result<()> {
        let kind = if self.is_cabac { self.cabac_type() } else { self.bits.ue() };
        match (self.header.kind, kind) {
            (SliceType::I, kind) => self.intra(kind),
            (SliceType::P, 5..) => self.intra(kind - 5),
            (SliceType::B, 23..) => self.intra(kind - 23),
            _ => self.inter(kind),
        }?;
        self.finish();
        Ok(())
    }

    fn intra(&mut self, kind: u32) -> Result<()> {
        self.motion = Motion::NONE;
        match kind {
            0 => {
                self.start(INTRA | INTRA_NXN);
                if self.slice.params.pps.has_transform_8x8 && self.read_large_transform() {
                    self.mb.flags |= TRANSFORM_8X8;
                }
                self.read_intra_modes();
                self.read_chroma_mode()?;
                self.mb.cbp = self.read_cbp()?;
                self.residual(self.mb.cbp > 0)?;
                self.reconstruct_nxn()
            }
            1..=24 => {
                self.start(INTRA | INTRA_16X16);
                let kind = kind as u8 - 1;
                self.read_chroma_mode()?;
                self.mb.cbp = if kind >= 12 { 15 } else { 0 } | (kind / 4 % 3) << 4;
                self.residual(true)?;
                self.reconstruct_16x16(kind % 4)
            }
            25 => self.pcm(),
            _ => Err(DAMAGED),
        }
    }

    /// Samples without any compression
    fn pcm(&mut self) -> Result<()> {
        self.start(INTRA | PCM);
        self.mb.cbp = 0x2f;
        self.mb.dc = 7;
        self.mb.coded = 0xffff;
        self.mb.counts = [[16; 16]; 3];
        self.has_qp_delta = false;
        let (data, begin) = if self.is_cabac {
            (self.cabac.data(), self.cabac.next_byte())
        } else {
            self.bits.align();
            (&self.slice.data[..], self.bits.byte_pos())
        };
        let mut samples = Bits::new(data.get(begin..).ok_or(DAMAGED)?);
        let depth = self.sps.bit_depth;
        for i in 0..self.components {
            let (sx, sy) = self.sps.shift(i);
            let (pos, step) = self.place(i);
            for y in 0..16 >> sy {
                for out in &mut self.work.planes[i][pos + y * step..][..16 >> sx] {
                    *out = samples.bits(depth) as u16;
                }
            }
        }
        samples.check()?;
        let end = begin + samples.byte_pos();
        if self.is_cabac {
            self.cabac.start(end);
        } else {
            self.bits.skip(((end - begin) * 8) as u32);
        }
        Ok(())
    }

    /// Position of the first sample in the plane, and the distance of the lines
    pub fn place(&self, component: usize) -> (usize, usize) {
        let (sx, sy) = self.sps.shift(component);
        let stride = self.work.stride[component];
        let x = (self.x * 16) >> sx;
        if self.is_field_mb {
            let top = ((self.y & !1) * 16) >> sy;
            ((top + (self.y & 1)) * stride + x, 2 * stride)
        } else {
            (((self.y * 16) >> sy) * stride + x, stride)
        }
    }

    fn read_large_transform(&mut self) -> bool {
        if self.is_cabac { self.cabac_transform_8x8() } else { self.bits.flag() }
    }

    fn read_cbp(&mut self) -> Result<u8> {
        if self.is_cabac { Ok(self.cabac_cbp(self.has_chroma)) } else { self.cavlc_cbp(self.has_chroma) }
    }

    fn read_intra_modes(&mut self) {
        let is_large = self.mb.is(TRANSFORM_8X8);
        // Blocks with other kinds of prediction count like the mode DC, if there is no block it is DC in any case.
        let get = |mbs: &[Mb], mb: usize, block: usize| -> i32 {
            match mb {
                NONE => -1,
                _ if self.slice.params.pps.is_intra_constrained && !mbs[mb].is(INTRA) => -1,
                _ => mbs[mb].modes[block] as i32,
            }
        };
        for i in (0..16).step_by(if is_large { 4 } else { 1 }) {
            let block = BLOCKS[i];
            let (x, y) = (block % 4, block / 4);
            let left = if x > 0 {
                self.mb.modes[block - 1] as i32
            } else {
                let (mb, line) = self.near.left[y];
                get(&self.work.mbs, mb, line / 4 * 4 + 3)
            };
            let top = if y > 0 { self.mb.modes[block - 4] as i32 } else { get(&self.work.mbs, self.near.top, 12 + x) };
            let expected = if left < 0 || top < 0 { 2 } else { left.min(top) as u8 };
            let mode = match if self.is_cabac { self.cabac_intra_mode() } else { self.cavlc_intra_mode() } {
                None => expected,
                Some(mode) => mode + (mode >= expected) as u8,
            };
            self.mb.modes[block] = mode;
            if is_large {
                for other in [block + 1, block + 4, block + 5] {
                    self.mb.modes[other] = mode;
                }
            }
        }
    }

    fn read_chroma_mode(&mut self) -> Result<()> {
        if self.has_chroma {
            self.mb.chroma_mode = if self.is_cabac { self.cabac_chroma_mode() } else { self.bits.ue_max(3)? as u8 };
        }
        Ok(())
    }

    /// `kind` is the number of the type for P or B slices.
    fn inter(&mut self, kind: u32) -> Result<()> {
        self.motion = Motion::NONE;
        self.start(0);
        let is_b = self.slice.is_b();
        let is_direct_8x8 = self.sps.is_direct_8x8;
        // Whether a transform of 8x8 is possible
        let mut is_large_possible = true;
        if is_b && kind == 0 {
            self.mb.flags |= DIRECT;
            self.load_grid();
            self.predict_direct(15)?;
            is_large_possible = is_direct_8x8;
        } else {
            self.load_grid();
            let (shape, lists) = match (is_b, kind) {
                (true, 1..=21) => B_TYPES[kind as usize - 1],
                (false, 0..=2) => (kind as u8, [1, 1]),
                _ => (3, [0; 2]),
            };
            if shape == 3 {
                is_large_possible = self.read_quarters(!is_b && kind == 4)?;
            } else {
                self.read_parts(shape, lists)?;
            }
        }
        self.mb.cbp = self.read_cbp()?;
        if self.mb.cbp & 15 != 0 && self.slice.params.pps.has_transform_8x8 && is_large_possible && self.read_large_transform() {
            self.mb.flags |= TRANSFORM_8X8;
        }
        self.residual(self.mb.cbp > 0)?;
        self.predict_inter();
        self.add_residual();
        Ok(())
    }

    fn ref_count(&self, list: usize) -> usize {
        self.header.ref_count[list] << (self.is_mbaff && self.is_field_mb) as usize
    }

    fn read_ref_index(&mut self, list: usize, quarter: usize) -> Result<i8> {
        let count = self.ref_count(list);
        if count <= 1 {
            return Ok(0);
        }
        let index = if self.is_cabac { self.cabac_ref_index(list, quarter) } else { self.cavlc_ref_index(count) };
        if index as usize >= count { Err(DAMAGED) } else { Ok(index as i8) }
    }

    /// Reads the difference of a motion vector, and remembers it for a partition of `w` * `h` blocks.
    fn read_mv(&mut self, list: usize, block: usize, w: usize, h: usize, expected: Mv) -> Mv {
        let [x, y] = if self.is_cabac { self.cabac_mvd(list, block) } else { self.cavlc_mvd() };
        if self.is_cabac {
            let coded = [x, y].map(|value| value.unsigned_abs().min(255) as u8);
            for line in 0..h {
                self.mb.mvd[list][block + line * 4..][..w].fill(coded);
            }
        }
        Mv::new((expected.x as i32).wrapping_add(x), (expected.y as i32).wrapping_add(y))
    }

    /// One part of 16x16, or two of 16x8 or 8x16
    fn read_parts(&mut self, shape: u8, lists: [u8; 2]) -> Result<()> {
        let (count, w, h) = [(1, 4, 4), (2, 4, 2), (2, 2, 4)][shape as usize];
        self.mb.flags |= QUARTERS | if shape == 0 { WHOLE } else { 0 };
        let first = [0, if shape == 1 { 2 } else { 1 }];
        let mut index = [[-1; 2]; 2];
        for list in 0..2 {
            for part in 0..count {
                if lists[part] >> list & 1 != 0 {
                    let value = self.read_ref_index(list, first[part])?;
                    index[list][part] = value;
                    for quarter in first[part]..4 {
                        // The second part replaces what is too much
                        self.mb.refs[list][quarter] = value;
                    }
                } else if part == 1 {
                    let quarters: &[usize] = if shape == 1 { &[2, 3] } else { &[1, 3] };
                    quarters.iter().for_each(|&quarter| self.mb.refs[list][quarter] = 0);
                }
            }
            if count == 2 && shape == 2 {
                self.mb.refs[list][2] = self.mb.refs[list][0];
            }
        }
        for list in 0..2 {
            for part in 0..count {
                let block = if part == 0 { 0 } else { first[1] / 2 * 8 + first[1] % 2 * 2 };
                let index = index[list][part];
                if index >= 0 {
                    let expected = self.expect_part(list, shape, part, index);
                    let mv = self.read_mv(list, block, w, h, expected);
                    self.set_motion(list, block, w, h, index, mv);
                } else {
                    self.set_unused(list, block, w, h);
                }
            }
        }
        Ok(())
    }

    /// Four blocks of 8x8 with their own types. Returns whether a transform of 8x8 is possible.
    fn read_quarters(&mut self, are_first: bool) -> Result<bool> {
        let is_b = self.slice.is_b();
        let mut kinds = [(0, 0); 4];
        let mut direct = 0;
        let mut is_large_possible = true;
        for (quarter, out) in kinds.iter_mut().enumerate() {
            let kind = if self.is_cabac { self.cabac_sub_type() } else { self.bits.ue() };
            *out = match (is_b, kind) {
                (false, 0..=3) => (kind as u8, 1),
                (true, 0) => {
                    direct |= 1 << quarter;
                    (0, 0)
                }
                (true, 1..=12) => B_SUB_TYPES[kind as usize - 1],
                _ => return Err(DAMAGED),
            };
            is_large_possible &= if out.1 == 0 { self.sps.is_direct_8x8 } else { out.0 == 0 };
        }
        if is_large_possible {
            self.mb.flags |= QUARTERS;
        }
        let mut index = [[-1; 4]; 2];
        for list in 0..2 {
            for quarter in 0..4 {
                if kinds[quarter].1 >> list & 1 != 0 {
                    let value = if are_first { 0 } else { self.read_ref_index(list, quarter)? };
                    index[list][quarter] = value;
                    self.mb.refs[list][quarter] = value;
                }
            }
        }
        if direct != 0 {
            self.predict_direct(direct)?;
        }
        for list in 0..2 {
            for quarter in 0..4 {
                let (shape, lists) = kinds[quarter];
                let block = quarter / 2 * 8 + quarter % 2 * 2;
                if lists == 0 {
                    self.show_direct(list, quarter);
                    continue;
                }
                let index = index[list][quarter];
                if index < 0 {
                    self.set_unused(list, block, 2, 2);
                    continue;
                }
                let (w, h) = [(2, 2), (2, 1), (1, 2), (1, 1)][shape as usize];
                for y in (0..2).step_by(h) {
                    for x in (0..2).step_by(w) {
                        let block = block + y * 4 + x;
                        let expected = self.expect(list, block, w, index);
                        let mv = self.read_mv(list, block, w, h, expected);
                        self.set_motion(list, block, w, h, index, mv);
                    }
                }
            }
        }
        Ok(is_large_possible)
    }

    /// Structure of what the current macroblock predicts from
    pub fn structure(&self) -> Structure {
        if self.is_mbaff && self.is_field_mb { Structure::field(self.y & 1) } else { self.header.structure }
    }
}
