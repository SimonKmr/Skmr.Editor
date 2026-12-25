//! Prediction from other pictures.

use crate::direct::time_scale;
use crate::interpolate::{average, chroma, copy, luma, weight, weight_two, Block, Factors, LINE};
use crate::lists::RefId;
use crate::macroblock::SliceDecoder;
use crate::picture::{Mv, Reference, ROW};
use crate::slice::Structure;
use crate::work::*;

/// Largest block with the samples around it that the filters need
const SOURCE: usize = 21 * 21;

pub struct Buffers {
    source: [u16; SOURCE],
    /// Prediction from the second list
    second: Block,
}

impl Default for Buffers {
    fn default() -> Self {
        Buffers { source: [0; SOURCE], second: [0; 16 * LINE] }
    }
}

/// A block of a component in samples
#[derive(Clone, Copy)]
struct Area {
    component: usize,
    x: isize,
    y: isize,
    w: usize,
    h: usize,
}

/// Calls a function with the width as constant, which makes it a lot faster.
macro_rules! with_width {
    ($w:expr, $function:ident, $($arg:expr),*) => {
        match $w {
            16 => $function::<16>($($arg),*),
            8 => $function::<8>($($arg),*),
            4 => $function::<4>($($arg),*),
            _ => $function::<2>($($arg),*),
        }
    };
}

impl SliceDecoder<'_> {
    /// Predicts the whole macroblock, in parts that are as large as possible.
    pub fn predict_inter(&mut self) {
        if self.mb.is(WHOLE) {
            return self.predict_block(0, 16, 16);
        }
        let motion = &self.motion;
        let is_same = |a: usize, b: usize| {
            let quarter = |block: usize| block / 8 * 2 + block % 4 / 2;
            (0..2).all(|list| {
                motion.mv[list][a] == motion.mv[list][b]
                    && motion.index[list][quarter(a)] == motion.index[list][quarter(b)]
                    && motion.picture[list][quarter(a)] == motion.picture[list][quarter(b)]
            })
        };
        if self.mb.is(QUARTERS) {
            let (is_wide, is_high) = (is_same(0, 2) && is_same(8, 10), is_same(0, 8) && is_same(2, 10));
            return match (is_wide, is_high) {
                (true, _) => [0, 8].into_iter().for_each(|block| self.predict_block(block, 16, 8)),
                (_, true) => [0, 2].into_iter().for_each(|block| self.predict_block(block, 8, 16)),
                _ => [0, 2, 8, 10].into_iter().for_each(|block| self.predict_block(block, 8, 8)),
            };
        }
        let shapes = [0, 2, 8, 10].map(|block| {
            let is_wide = is_same(block, block + 1) && is_same(block + 4, block + 5);
            (block, is_wide, is_same(block, block + 4) && is_same(block + 1, block + 5))
        });
        for (block, is_wide, is_high) in shapes {
            let (w, h) = (if is_wide { 8 } else { 4 }, if is_high { 8 } else { 4 });
            for y in (0..8).step_by(h) {
                for x in (0..8).step_by(w) {
                    self.predict_block(block + y + x / 4, w, h);
                }
            }
        }
    }

    /// Predicts a block of `w` * `h` samples.
    fn predict_block(&mut self, block: usize, w: usize, h: usize) {
        let quarter = block / 8 * 2 + block % 4 / 2;
        let (x, y) = (block % 4 * 4, block / 4 * 4);
        let index = [0, 1].map(|list| self.motion.index[list][quarter]);
        let pictures = [0, 1].map(|list| self.motion.picture[list][quarter]);
        let vectors = [0, 1].map(|list| self.motion.mv[list][block]);
        let job = self.job;
        let missing = job.references.len() - 1;
        for list in 0..2 {
            if index[list] >= 0 {
                let used = pictures[list].index().min(missing);
                self.work.used |= 1 << used;
                self.work.is_missing |= used == missing;
            }
        }
        let weights = self.weights(index, pictures);
        // In a macroblock with one field the lines are counted in the field.
        let line = if self.is_mbaff && self.is_field_mb { self.y / 2 * 16 } else { self.y * 16 };
        let max = (1u16 << self.sps.bit_depth) - 1;
        for component in 0..self.components {
            let is_luma = component == 0 || self.is_444;
            let (sx, sy) = self.sps.shift(component);
            let area = Area { component, x: ((self.x * 16 + x) >> sx) as isize, y: ((line + y) >> sy) as isize, w: w >> sx, h: h >> sy };
            let (start, step) = self.place(component);
            let pos = start + (y >> sy) * step + (x >> sx);
            let mut is_second = false;
            let Buffers { source, second } = &mut *self.buffers;
            for list in 0..2 {
                if index[list] < 0 {
                    continue;
                }
                let picture = pictures[list];
                let reference = &job.references[picture.index().min(missing)];
                let mut mv = vectors[list];
                if sy == 1 && !is_luma && self.is_field_scan {
                    // Color samples of both fields are not in the middle of the brightness.
                    let own = if self.is_mbaff { self.y & 1 } else { self.header.structure.parity() };
                    mv.y = mv.y.wrapping_add(2 * (own as i16 - picture.structure().parity() as i16));
                }
                let out = if is_second { (&mut second[..], LINE) } else { (&mut self.work.planes[component][pos..], step) };
                if is_luma {
                    predict_luma(reference, picture.structure(), area, mv, source, out, max);
                } else {
                    predict_chroma(reference, picture.structure(), area, mv, (sx, sy), source, out);
                }
                is_second = true;
            }
            let out = &mut self.work.planes[component][pos..];
            let is_both = index[0] >= 0 && index[1] >= 0;
            match (is_both, weights[component]) {
                (true, None) => with_width!(area.w, average, out, step, second, LINE, area.h),
                (true, Some(by)) => with_width!(area.w, weight_two, out, step, second, area.h, by, max),
                (false, Some(by)) => with_width!(area.w, weight, out, step, area.h, by, max),
                (false, None) => {}
            }
        }
    }

    /// Weights for every component, None for the normal average
    fn weights(&self, index: [i8; 2], pictures: [RefId; 2]) -> [Option<Factors>; 3] {
        let is_both = index[0] >= 0 && index[1] >= 0;
        if let Some(weights) = &self.header.weights {
            let shift = (self.is_mbaff && self.is_field_mb) as usize;
            return std::array::from_fn(|component| {
                let denom = weights.log2_denom[component.min(1)];
                let get = |list: usize| weights.entries[list].get(index[list] as usize >> shift).map(|entry| entry[component]);
                let by = if is_both {
                    let (a, b) = (get(0)?, get(1)?);
                    Factors { factors: [a.factor, b.factor], offset: (a.offset + b.offset + 1) >> 1, shift: denom + 1 }
                } else {
                    let one = get((index[0] < 0) as usize)?;
                    Factors { factors: [one.factor, 0], offset: one.offset, shift: denom }
                };
                let is_normal = by.offset == 0 && by.factors[0] == 1 << denom && (!is_both || by.factors[1] == 1 << denom);
                Some(by).filter(|_| !is_normal)
            });
        }
        if !is_both || self.slice.params.pps.weighted_b != 2 {
            return [None; 3];
        }
        // The weights follow from the distance in time.
        let [first, second] = pictures.map(|picture| self.reference(picture));
        if first.is_long_term || second.is_long_term {
            return [None; 3];
        }
        let poc = [first.poc(pictures[0].structure()), second.poc(pictures[1].structure())];
        let factor = time_scale(self.current_poc(), poc[0], poc[1]).map_or(32, |scale| scale >> 2);
        if factor == 32 || !(-64..=128).contains(&factor) {
            return [None; 3];
        }
        [Some(Factors { factors: [64 - factor, factor], offset: 0, shift: 6 }); 3]
    }
}

type Out<'a> = (&'a mut [u16], usize);

fn predict_luma(reference: &Reference, structure: Structure, area: Area, mv: Mv, buffer: &mut [u16; SOURCE], (out, step): Out, max: u16) {
    let fraction = (mv.x as usize & 3, mv.y as usize & 3);
    let mut source = Area { x: area.x + (mv.x >> 2) as isize, y: area.y + (mv.y >> 2) as isize, ..area };
    if fraction != (0, 0) {
        source = Area { x: source.x - 2, y: source.y - 2, w: area.w + 5, h: area.h + 5, ..source };
    }
    let (source, stride) = fetch(reference, structure, source, buffer);
    match area.w {
        16 => luma::<16>(source, stride, out, step, area.h, fraction, max),
        8 => luma::<8>(source, stride, out, step, area.h, fraction, max),
        _ => luma::<4>(source, stride, out, step, area.h, fraction, max),
    }
}

fn predict_chroma(reference: &Reference, structure: Structure, area: Area, mv: Mv, (sx, sy): (u32, u32), buffer: &mut [u16; SOURCE], (out, step): Out) {
    let split = |value: i16, shift: u32| ((value >> (2 + shift)) as isize, (value as usize) << (1 - shift) & 7);
    let ((move_x, fx), (move_y, fy)) = (split(mv.x, sx), split(mv.y, sy));
    let source = Area { x: area.x + move_x, y: area.y + move_y, w: area.w + 1, h: area.h + 1, ..area };
    let (source, stride) = fetch(reference, structure, source, buffer);
    if (fx, fy) == (0, 0) {
        with_width!(area.w, copy, source, stride, out, step, area.h)
    } else {
        with_width!(area.w, chroma, source, stride, out, step, area.h, (fx, fy))
    }
}

/// Returns the samples of a block and the distance of the lines. Outside of the picture the border is repeated.
fn fetch<'a>(reference: &'a Reference, structure: Structure, area: Area, buffer: &'a mut [u16; SOURCE]) -> (&'a [u16], usize) {
    let picture = &reference.pictures[0];
    let (_, sy) = picture.sps.shift(area.component);
    let width = picture.sps.width_mbs * 16 >> picture.sps.shift(area.component).0;
    let height = picture.sps.height_mbs * 16 >> (sy + structure.is_field() as u32);
    let clamp = |y: isize| y.clamp(0, height as isize - 1) as usize;
    let is_inside_x = area.x >= 0 && area.x as usize + area.w <= width;
    let rows = ROW >> sy;
    // Lines of a frame that was decoded as two fields are not next to each other.
    let is_simple = !reference.is_field_pair || structure.is_field();
    if is_simple && is_inside_x && area.y >= 0 && area.y as usize + area.h <= height {
        let (picture, first) = reference.locate(structure, area.y as usize);
        let (_, last) = reference.locate(structure, area.y as usize + area.h - 1);
        if first / rows == last / rows {
            let plane = &picture.row(first / rows).planes[area.component];
            let is_every_second = structure.is_field() && !reference.is_field_pair;
            return (&plane[first % rows * width + area.x as usize..], width << is_every_second as usize);
        }
    }
    for (i, out) in buffer.chunks_exact_mut(area.w).take(area.h).enumerate() {
        let (picture, y) = reference.locate(structure, clamp(area.y + i as isize));
        let line = picture.line(area.component, y);
        if is_inside_x {
            out.copy_from_slice(&line[area.x as usize..][..area.w]);
        } else {
            for (x, sample) in out.iter_mut().enumerate() {
                *sample = line[(area.x + x as isize).clamp(0, width as isize - 1) as usize];
            }
        }
    }
    (buffer, area.w)
}
