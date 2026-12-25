//! Decoding of a slice: CTUs, and their division into coding blocks.

use crate::cabac::Cabac;
use crate::contexts::{self as ctx, Contexts};
use crate::inter::Buffers;
use crate::pps::Pps;
use crate::scaling::Scaling;
use crate::slice::{Header, SliceType};
use crate::sps::Sps;
use crate::tables::Z_ORDER;
use crate::transform::Middle;
use crate::work::*;
use codex_common::{Error, Result};

/// What a segment of a slice needs from the segments before
#[derive(Default)]
pub struct Carry {
    /// After the second CTU of a row
    wavefront: Option<Contexts>,
    segment_end: Option<Contexts>,
    qp: i32,
    /// Segment that was the last one, and the CTU after it
    last: Option<(usize, usize)>,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Part {
    Whole,
    /// Two halves, one below the other
    Rows,
    Columns,
    Quarters,
    /// One quarter at the named side
    Up,
    Down,
    Left,
    Right,
}

/// The coding block that is being decoded
#[derive(Clone, Copy)]
pub struct Block {
    pub x: usize,
    pub y: usize,
    pub log2: u32,
    pub is_intra: bool,
    pub is_lossless: bool,
    pub part: Part,
    pub luma_modes: [u8; 4],
    pub chroma_modes: [u8; 4],
}

impl Block {
    /// Which quarter of the block a position belongs to, 0 if it is not divided
    pub fn quarter(&self, x: usize, y: usize) -> usize {
        if self.part != Part::Quarters {
            return 0;
        }
        let shift = self.log2 - 1;
        ((y - self.y) >> shift) * 2 + ((x - self.x) >> shift)
    }
}

pub struct SliceDecoder<'a> {
    pub job: &'a Job,
    pub sps: &'a Sps,
    pub pps: &'a Pps,
    pub header: &'a Header,
    pub segment: &'a Segment,
    pub work: &'a mut Work,
    pub cabac: Cabac<'a>,
    pub scaling: Option<&'a Scaling>,
    /// No picture in the lists comes after the current one
    pub is_low_delay: bool,
    /// Set when the data can not be correct
    pub is_damaged: bool,
    /// Position of the CTU
    ctb_x: usize,
    pub ctb_y: usize,
    /// Which neighbours of the CTU can be used: left, above, above right, above left
    neighbours: [bool; 4],
    /// Whether the left and upper border of the CTU are filtered
    filter_border: [bool; 2],
    pub qp: i32,
    /// QP of the coding block before
    last_qp: i32,
    /// QP for the chroma components, including the offset for the bit depth
    pub chroma_qp: [i32; 2],
    /// Prediction for the current group
    qp_base: i32,
    is_qp_coded: bool,
    /// Always 0 between the blocks
    pub coeffs: Box<[i16; 1024]>,
    pub middle: Box<Middle>,
    pub buffers: Box<Buffers>,
}

/// Decodes a segment into `work`.
pub fn decode(job: &Job, index: usize, work: &mut Work, carry: &mut Carry) -> Result<()> {
    let params = &*job.params;
    let segment = &job.segments[index];
    let header = &*segment.header;
    let is_continued = segment.is_dependent && index > 0 && carry.last == Some((index - 1, segment.address));
    if segment.is_dependent && !is_continued {
        return Err(Error::Invalid("the slice before is missing"));
    }
    let data = segment.data.get(segment.start..).unwrap_or(&[]);
    let fresh = Contexts::new(header.kind, header.cabac_init, header.qp);
    let mut contexts = fresh.clone();
    if is_continued {
        if let Some(saved) = &carry.segment_end {
            contexts = saved.clone();
        }
    }
    let is_low_delay = segment.lists.iter().flatten().all(|&id| job.references[id as usize].picture.poc <= job.picture.poc);
    let (sps, pps) = (&*params.sps, &*params.pps);
    let last_qp = if is_continued { carry.qp } else { header.qp };
    let mut decoder = SliceDecoder {
        job,
        sps,
        pps,
        header,
        segment,
        work,
        cabac: Cabac::new(data, contexts),
        scaling: if sps.scaling.is_some() { pps.scaling.as_ref().or(sps.scaling.as_ref()) } else { None },
        is_low_delay,
        is_damaged: false,
        ctb_x: 0,
        ctb_y: 0,
        neighbours: [false; 4],
        filter_border: [false; 2],
        qp: last_qp,
        last_qp,
        chroma_qp: [0; 2],
        qp_base: 0,
        is_qp_coded: false,
        coeffs: Box::new([0; 1024]),
        middle: Box::new([0; 1024]),
        buffers: Buffers::new(),
    };
    let end = decoder.segment(index, &fresh, carry)?;
    carry.qp = decoder.last_qp;
    carry.segment_end = Some(decoder.cabac.contexts);
    carry.last = Some((index, end));
    Ok(())
}

impl SliceDecoder<'_> {
    /// Returns the position of the CTU after the segment.
    fn segment(&mut self, index: usize, fresh: &Contexts, carry: &mut Carry) -> Result<usize> {
        let params = &*self.job.params;
        let (w, log2) = (self.sps.width_ctb, self.sps.log2_ctb);
        let mut address = self.segment.address;
        let mut is_first = true;
        loop {
            let place = params.places[address];
            let (x, y) = (address % w, address / w);
            if self.work.ctbs[address].segment != 0 {
                return Err(Error::Invalid("a part of the picture exists twice"));
            }
            self.work.ctbs[address] = Ctb { segment: index as u32 + 1, slice: self.header.address as u32, ..Ctb::default() };
            self.enter(x, y, address);
            let is_new_row = self.pps.wavefront && place.is_tile_left;
            if place.is_tile_start || is_new_row {
                if !is_first && !self.next_part() {
                    return Err(Error::Invalid("end of a part of a slice"));
                }
                // The state is only taken from the row above if the CTU above right can be used.
                let saved = if !place.is_tile_start && self.neighbours[2] { carry.wavefront.as_ref() } else { None };
                self.cabac.contexts = saved.unwrap_or(fresh).clone();
                self.last_qp = self.header.qp;
            }
            is_first = false;

            if self.header.sao != [false; 3] {
                self.sao(address, x > 0 && self.neighbours[0], y > 0 && self.neighbours[1]);
            }
            self.quadtree(x << log2, y << log2, log2, 0);
            if self.is_damaged || self.cabac.is_exhausted() {
                return Err(Error::Invalid("the data of a slice is damaged"));
            }
            self.keep_last_line(x, y);
            if self.pps.wavefront && place.is_second {
                carry.wavefront = Some(self.cabac.contexts.clone());
            }
            self.work.finished[y] += 1;
            let is_end = self.cabac.terminate();
            if self.work.finished[y] == w {
                self.work.filter(self.job);
            }
            let next = params.raster.get(place.order as usize + 1);
            match (is_end, next) {
                (true, next) => return Ok(next.map_or(params.raster.len(), |&next| next as usize)),
                (false, Some(&next)) => address = next as usize,
                (false, None) => return Err(Error::Invalid("a slice is too long")),
            }
        }
    }

    /// Goes on with the next tile or row, which begins at a byte.
    fn next_part(&mut self) -> bool {
        let is_end = self.cabac.terminate();
        self.cabac.start(self.cabac.next_byte());
        is_end
    }

    /// Finds out which CTUs around the new one can be used.
    fn enter(&mut self, x: usize, y: usize, address: usize) {
        let params = &*self.job.params;
        let w = self.sps.width_ctb;
        self.ctb_x = x << self.sps.log2_ctb;
        self.ctb_y = y << self.sps.log2_ctb;
        let ctbs = &self.work.ctbs;
        let (slice, tile) = (ctbs[address].slice, params.places[address].tile);
        let is_same = |other: usize| ctbs[other].segment != 0 && ctbs[other].slice == slice && params.places[other].tile == tile;
        self.neighbours = [
            x > 0 && is_same(address - 1),
            y > 0 && is_same(address - w),
            y > 0 && x + 1 < w && is_same(address - w + 1),
            y > 0 && x > 0 && is_same(address - w - 1),
        ];
        let can_filter = |other: usize| {
            (self.header.filter_across || ctbs[other].slice == slice)
                && (self.pps.filter_across_tiles || params.places[other].tile == tile)
        };
        self.filter_border = [x > 0 && can_filter(address - 1), y > 0 && can_filter(address - w)];
    }

    /// Whether the block with a position was already decoded and can be used by the block at `x`, `y`.
    #[inline]
    pub fn is_available(&self, x: usize, y: usize, other_x: isize, other_y: isize) -> bool {
        if other_x < 0 || other_y < 0 || other_x >= self.sps.width as isize || other_y >= self.sps.height as isize {
            return false;
        }
        let size = 1isize << self.sps.log2_ctb;
        let dx = other_x - self.ctb_x as isize;
        let dy = other_y - self.ctb_y as isize;
        if dy < 0 {
            return self.neighbours[if dx < 0 { 3 } else if dx < size { 1 } else { 2 }];
        }
        if dx < 0 {
            return dy < size && self.neighbours[0];
        }
        let order = |x: usize, y: usize| Z_ORDER[(y >> 2) * 16 + (x >> 2)];
        dx < size && dy < size && order(dx as usize, dy as usize) <= order(x - self.ctb_x, y - self.ctb_y)
    }

    fn keep_last_line(&mut self, x: usize, y: usize) {
        let work = &mut *self.work;
        for i in 0..self.sps.components() {
            let (sx, sy) = self.sps.shift[i];
            let (w, h) = self.sps.plane_size(i);
            let left = (x << self.sps.log2_ctb) >> sx;
            let right = (((x + 1) << self.sps.log2_ctb) >> sx).min(w);
            let line = (((y + 1) << self.sps.log2_ctb) >> sy).min(h) - 1;
            work.lines[i][y * w + left..y * w + right].copy_from_slice(&work.planes[i][line * w + left..line * w + right]);
        }
    }

    fn sao(&mut self, address: usize, has_left: bool, has_above: bool) {
        if has_left && self.cabac.bin(ctx::SAO_MERGE) {
            self.work.ctbs[address].sao = self.work.ctbs[address - 1].sao;
            return;
        }
        if has_above && self.cabac.bin(ctx::SAO_MERGE) {
            self.work.ctbs[address].sao = self.work.ctbs[address - self.sps.width_ctb].sao;
            return;
        }
        let max = (1 << (self.sps.bit_depth.min(10) - 5)) - 1;
        let shift = self.sps.bit_depth - self.sps.bit_depth.min(10);
        let (mut kind, mut class) = (0, 0);
        for i in 0..self.sps.components() {
            if !self.header.sao[i] {
                continue;
            }
            if i < 2 {
                kind = if !self.cabac.bin(ctx::SAO_TYPE) { 0 } else { 1 + self.cabac.bypass() as u32 };
            }
            if kind == 0 {
                continue;
            }
            let mut offsets = [0i16; 4];
            for offset in &mut offsets {
                while *offset < max && self.cabac.bypass() {
                    *offset += 1;
                }
            }
            self.work.ctbs[address].sao[i] = if kind == 1 {
                for offset in &mut offsets {
                    if *offset != 0 && self.cabac.bypass() {
                        *offset = -*offset;
                    }
                }
                Sao::Band { first: self.cabac.bypass_bits(5) as u8, offsets: offsets.map(|offset| offset << shift) }
            } else {
                if i < 2 {
                    class = self.cabac.bypass_bits(2) as u8;
                }
                offsets[2] = -offsets[2];
                offsets[3] = -offsets[3];
                Sao::Edge { class, offsets: offsets.map(|offset| offset << shift) }
            };
        }
    }

    fn quadtree(&mut self, x: usize, y: usize, log2: u32, depth: u8) {
        let size = 1 << log2;
        let (w, h) = (self.sps.width, self.sps.height);
        let is_split = if log2 <= self.sps.log2_min_cb {
            false
        } else if x + size <= w && y + size <= h {
            let mut context = ctx::SPLIT_CU;
            for (nx, ny) in [(x as isize - 1, y as isize), (x as isize, y as isize - 1)] {
                if self.is_available(x, y, nx, ny) {
                    let shift = self.sps.log2_min_cb;
                    context += (self.work.depth[(ny as usize >> shift) * self.work.blocks + (nx as usize >> shift)] > depth) as usize;
                }
            }
            self.cabac.bin(context)
        } else {
            true
        };
        if log2 >= self.sps.log2_ctb - self.pps.qp_delta_depth.unwrap_or(0) {
            self.start_qp_group(x, y);
        }
        if !is_split {
            self.coding_block(x, y, log2, depth);
            return;
        }
        let half = size / 2;
        for (dx, dy) in [(0, 0), (half, 0), (0, half), (half, half)] {
            if x + dx < w && y + dy < h && !self.is_damaged {
                self.quadtree(x + dx, y + dy, log2 - 1, depth + 1);
            }
        }
    }

    fn start_qp_group(&mut self, x: usize, y: usize) {
        self.is_qp_coded = false;
        let shift = self.sps.log2_min_cb;
        let index = (y >> shift) * self.work.blocks + (x >> shift);
        let left = if x > self.ctb_x { self.work.qp[index - 1] as i32 } else { self.last_qp };
        let above = if y > self.ctb_y { self.work.qp[index - self.work.blocks] as i32 } else { self.last_qp };
        self.qp_base = (left + above + 1) >> 1;
        self.set_qp(self.qp_base);
    }

    fn set_qp(&mut self, qp: i32) {
        self.qp = qp;
        let offset = 6 * (self.sps.bit_depth as i32 - 8);
        for i in 0..2 {
            let index = (qp + self.pps.chroma_qp[i] + self.header.chroma_qp[i]).clamp(-offset, 57);
            self.chroma_qp[i] = crate::residual::chroma_qp(index, self.sps.chroma) + offset;
        }
    }

    /// Reads the change of QP if the group does not have one yet.
    pub fn qp_delta(&mut self) {
        if self.pps.qp_delta_depth.is_none() || self.is_qp_coded {
            return;
        }
        self.is_qp_coded = true;
        let mut value = 0;
        while value < 5 && self.cabac.bin(ctx::QP_DELTA + (value > 0) as usize) {
            value += 1;
        }
        if value == 5 {
            let mut k = 0;
            while self.cabac.bypass() {
                value += 1 << k;
                k += 1;
                if k > 7 {
                    self.is_damaged = true;
                    return;
                }
            }
            value += self.cabac.bypass_bits(k) as i32;
        }
        if value != 0 && self.cabac.bypass() {
            value = -value;
        }
        let offset = 6 * (self.sps.bit_depth as i32 - 8);
        if value < -(26 + offset / 2) || value > 25 + offset / 2 {
            self.is_damaged = true;
            return;
        }
        self.set_qp((self.qp_base + value + 52 + 2 * offset).rem_euclid(52 + offset) - offset);
    }

    fn coding_block(&mut self, x: usize, y: usize, log2: u32, depth: u8) {
        let is_lossless = self.pps.lossless && self.cabac.bin(ctx::LOSSLESS);
        let mut block = Block { x, y, log2, is_intra: false, is_lossless, part: Part::Whole, luma_modes: [1; 4], chroma_modes: [1; 4] };
        let is_inter_slice = self.header.kind != SliceType::I;
        let is_skipped = is_inter_slice && {
            let mut context = ctx::SKIP;
            for (nx, ny) in [(x as isize - 1, y as isize), (x as isize, y as isize - 1)] {
                if self.is_available(x, y, nx, ny) {
                    let info = self.work.info[(ny as usize >> 2) * self.work.units + (nx as usize >> 2)];
                    context += (info & SKIPPED != 0) as usize;
                }
            }
            self.cabac.bin(context)
        };
        let keep = if is_lossless { KEEP } else { 0 };
        if is_skipped {
            self.start_block(&block, SKIPPED | keep);
            self.inter_block(&block, true);
        } else {
            block.is_intra = !is_inter_slice || self.cabac.bin(ctx::PRED_MODE);
            if !block.is_intra || log2 == self.sps.log2_min_cb {
                block.part = self.part_mode(block.is_intra, log2);
            }
            let mut is_coded = true;
            if block.is_intra {
                if block.part == Part::Whole && self.pcm(&block, keep) {
                    is_coded = false;
                } else {
                    self.start_block(&block, INTRA | keep);
                    self.intra_modes(&mut block);
                }
            } else {
                self.start_block(&block, keep);
                let is_merged = self.inter_block(&block, false);
                is_coded = (block.part == Part::Whole && is_merged) || self.cabac.bin(ctx::ROOT_CBF);
            }
            if is_coded {
                self.transform_tree(&block);
            }
        }
        self.last_qp = self.qp;
        // The last change of QP inside of the block is valid for all of it.
        let shift = log2 - self.sps.log2_min_cb;
        let index = (y >> self.sps.log2_min_cb) * self.work.blocks + (x >> self.sps.log2_min_cb);
        for line in 0..1 << shift {
            let start = index + line * self.work.blocks;
            self.work.qp[start..start + (1 << shift)].fill(self.qp as i8);
            self.work.depth[start..start + (1 << shift)].fill(depth);
        }
    }

    /// Sets the info for the area of a block, and marks its border for the filter.
    fn start_block(&mut self, block: &Block, info: u8) {
        let units = 1 << (block.log2 - 2);
        let index = (block.y >> 2) * self.work.units + (block.x >> 2);
        for line in 0..units {
            let start = index + line * self.work.units;
            self.work.info[start..start + units].fill(info);
        }
        if info & KEEP != 0 {
            let log2 = self.sps.log2_ctb;
            self.work.ctbs[(block.y >> log2) * self.sps.width_ctb + (block.x >> log2)].has_kept = true;
        }
        self.mark_edges(block.x, block.y, units, units, LEFT_TU, TOP_TU);
    }

    /// Marks the left and upper border of a block whose size is given in units of 4x4.
    pub fn mark_edges(&mut self, x: usize, y: usize, w: usize, h: usize, left: u8, top: u8) {
        if self.header.deblocking_off {
            return;
        }
        let units = self.work.units;
        let index = (y >> 2) * units + (x >> 2);
        if x & 7 == 0 && (x != self.ctb_x || self.filter_border[0]) {
            for line in 0..h {
                self.work.info[index + line * units] |= left;
            }
        }
        if y & 7 == 0 && (y != self.ctb_y || self.filter_border[1]) {
            for info in &mut self.work.info[index..index + w] {
                *info |= top;
            }
        }
    }

    fn part_mode(&mut self, is_intra: bool, log2: u32) -> Part {
        if self.cabac.bin(ctx::PART_MODE) {
            return Part::Whole;
        }
        if is_intra {
            return Part::Quarters;
        }
        let is_rows = self.cabac.bin(ctx::PART_MODE + 1);
        let half = if is_rows { Part::Rows } else { Part::Columns };
        if log2 == self.sps.log2_min_cb {
            if is_rows || log2 == 3 || self.cabac.bin(ctx::PART_MODE + 2) {
                return half;
            }
            return Part::Quarters;
        }
        if !self.sps.amp || self.cabac.bin(ctx::PART_MODE + 3) {
            return half;
        }
        match (is_rows, self.cabac.bypass()) {
            (true, false) => Part::Up,
            (true, true) => Part::Down,
            (false, false) => Part::Left,
            (false, true) => Part::Right,
        }
    }

    /// Reads a block with samples that are not compressed, if it is one.
    fn pcm(&mut self, block: &Block, keep: u8) -> bool {
        let Some(pcm) = &self.sps.pcm else { return false };
        if !(pcm.log2_min..=pcm.log2_max).contains(&block.log2) || !self.cabac.terminate() {
            return false;
        }
        self.start_block(block, INTRA | keep | if pcm.is_filter_off { KEEP } else { 0 });
        self.set_intra_mode(block.x, block.y, 1 << (block.log2 - 2), 1);
        let data = self.cabac.data();
        let start = self.cabac.next_byte();
        let mut bits = crate::bits::Bits::new(data.get(start..).unwrap_or(&[]));
        for i in 0..self.sps.components() {
            let (sx, sy) = self.sps.shift[i];
            let depth = pcm.bit_depth[i.min(1)];
            let stride = self.work.stride[i];
            let index = (block.y >> sy) * stride + (block.x >> sx);
            for line in 0..(1 << block.log2) >> sy {
                for sample in &mut self.work.planes[i][index + line * stride..][..(1 << block.log2) >> sx] {
                    let Ok(value) = bits.bits(depth) else {
                        self.is_damaged = true;
                        return true;
                    };
                    *sample = (value << (self.sps.bit_depth - depth)) as u16;
                }
            }
        }
        self.cabac.start(start + bits.byte_pos());
        true
    }

    fn set_intra_mode(&mut self, x: usize, y: usize, units: usize, mode: u8) {
        let index = (y >> 2) * self.work.units + (x >> 2);
        for line in 0..units {
            let start = index + line * self.work.units;
            self.work.intra_mode[start..start + units].fill(mode);
        }
    }

    fn intra_modes(&mut self, block: &mut Block) {
        let count = if block.part == Part::Quarters { 4 } else { 1 };
        let size = (1 << block.log2) >> (count / 4);
        let mut is_predicted = [false; 4];
        for flag in &mut is_predicted[..count] {
            *flag = self.cabac.bin(ctx::PREV_INTRA);
        }
        for i in 0..count {
            let (x, y) = (block.x + (i & 1) * size, block.y + (i >> 1) * size);
            let left = self.neighbour_mode(x, y, x as isize - 1, y as isize);
            let above = if y > self.ctb_y { self.neighbour_mode(x, y, x as isize, y as isize - 1) } else { 1 };
            let mut candidates = if left != above {
                let third = if left != 0 && above != 0 {
                    0
                } else if left != 1 && above != 1 {
                    1
                } else {
                    26
                };
                [left, above, third]
            } else if left < 2 {
                [0, 1, 26]
            } else {
                [left, 2 + (left + 29) % 32, 2 + (left - 2 + 1) % 32]
            };
            let mode = if is_predicted[i] {
                let index = if !self.cabac.bypass() { 0 } else { 1 + self.cabac.bypass() as usize };
                candidates[index]
            } else {
                let mut mode = self.cabac.bypass_bits(5) as u8;
                candidates.sort_unstable();
                for candidate in candidates {
                    mode += (mode >= candidate) as u8;
                }
                mode
            };
            block.luma_modes[i] = mode;
            self.set_intra_mode(x, y, size / 4, mode);
        }
        if self.sps.components() == 1 {
            return;
        }
        let is_444 = self.sps.shift[1] == (0, 0);
        for i in 0..if is_444 { count } else { 1 } {
            let luma = block.luma_modes[i];
            let mode = if !self.cabac.bin(ctx::CHROMA_MODE) {
                luma
            } else {
                let mode = [0, 26, 10, 1][self.cabac.bypass_bits(2) as usize];
                if mode == luma { 34 } else { mode }
            };
            block.chroma_modes[i] = if self.sps.shift[1] == (1, 0) { crate::intra::MODES_422[mode as usize] } else { mode };
        }
    }

    fn neighbour_mode(&self, x: usize, y: usize, nx: isize, ny: isize) -> u8 {
        if !self.is_available(x, y, nx, ny) {
            return 1;
        }
        let index = (ny as usize >> 2) * self.work.units + (nx as usize >> 2);
        if self.work.info[index] & INTRA != 0 { self.work.intra_mode[index] } else { 1 }
    }
}
