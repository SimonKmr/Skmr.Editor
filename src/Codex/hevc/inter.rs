//! Prediction from other pictures.

use crate::ctu::SliceDecoder;
use crate::interpolate::{self as filter, Middle, Shape, LINE};
use crate::picture::{Mv, Picture};
use crate::slice::Weights;
use crate::work::Motion;

/// Largest block with the samples around it that the filters need
const SOURCE: usize = (64 + 7) * (64 + 8);

pub struct Buffers {
    source: [u16; SOURCE],
    middle: Middle,
    /// Prediction from both lists with 14 bits
    parts: [[i16; 64 * LINE]; 2],
}

impl Buffers {
    pub fn new() -> Box<Self> {
        Box::new(Buffers { source: [0; SOURCE], middle: [0; (64 + 7) * LINE], parts: [[0; 64 * LINE]; 2] })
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

impl SliceDecoder<'_> {
    /// Predicts a block, its position is in luma samples.
    pub fn predict(&mut self, x: usize, y: usize, w: usize, h: usize, motion: &Motion) {
        let job = self.job;
        let bit_depth = self.sps.bit_depth;
        for component in 0..self.sps.components() {
            let (sx, sy) = self.sps.shift[component];
            let area = Area { component, x: (x >> sx) as isize, y: (y >> sy) as isize, w: w >> sx, h: h >> sy };
            let mut count = 0;
            let mut lists = [0; 2];
            let stride = self.work.stride[component];
            let out = &mut self.work.planes[component][(y >> sy) * stride + (x >> sx)..];
            for list in 0..2 {
                if motion.is_used(list) {
                    let picture = &*job.references[motion.picture[list] as usize].picture;
                    let Buffers { source, middle, parts } = &mut *self.buffers;
                    interpolate(picture, area, motion.mv[list], (sx, sy), source, middle, &mut parts[count]);
                    lists[count] = list;
                    count += 1;
                }
            }

            let [first, second] = &self.buffers.parts;
            let (w, h) = (area.w, area.h);
            let denom = self.header.weights.as_ref().map_or(0, |table| table.log2_denom[component]);
            let weights = [0, 1].map(|i| match &self.header.weights {
                Some(table) if i < count => {
                    let entry: &Weights = &table.entries[lists[i]][motion.index[lists[i]] as usize];
                    (entry.weight[component], entry.offset[component] << (bit_depth - 8))
                }
                _ => (1 << denom, 0),
            });
            match (count, weights == [(1 << denom, 0); 2]) {
                (2, true) => filter::average(out, stride, first, second, w, h, bit_depth),
                (2, false) => filter::weighted_average(out, stride, first, second, w, h, bit_depth, denom, weights[0], weights[1]),
                (_, true) => filter::store(out, stride, first, w, h, bit_depth),
                (_, false) => filter::weighted(out, stride, first, w, h, bit_depth, denom, weights[0]),
            }
        }
    }
}

/// Reads a moved block with a precision of 14 bits.
fn interpolate(picture: &Picture, area: Area, mv: Mv, (sx, sy): (u32, u32), buffer: &mut [u16; SOURCE], middle: &mut Middle, out: &mut [i16; 64 * LINE]) {
    let bit_depth = picture.sps.bit_depth;
    let is_luma = area.component == 0;
    // Chroma is always filtered in steps of 1/8
    let split = |value: i16, shift: u32| {
        let value = value as isize;
        if is_luma { (value >> 2, value as usize & 3) } else { (value >> (2 + shift), (value << (1 - shift)) as usize & 7) }
    };
    let (move_x, part_x) = split(mv.x, sx);
    let (move_y, part_y) = split(mv.y, sy);
    let (before, taps) = if is_luma { (3, 8) } else { (1, 4) };
    let (left, extra_w) = if part_x != 0 { (before, taps - 1) } else { (0, 0) };
    let (top, extra_h) = if part_y != 0 { (before, taps - 1) } else { (0, 0) };
    let source = Area {
        x: area.x + move_x - left,
        y: area.y + move_y - top,
        w: area.w + extra_w,
        h: area.h + extra_h,
        ..area
    };
    let (source, stride) = fetch(picture, source, sy, buffer);
    let shape = Shape { w: area.w, h: area.h, x: part_x, y: part_y, bit_depth };
    if is_luma {
        filter::luma(source, stride, middle, out, shape);
    } else {
        filter::chroma(source, stride, middle, out, shape);
    }
}

/// Returns the samples of a block and the distance of the lines. Outside of the picture the border is repeated.
fn fetch<'a>(picture: &'a Picture, area: Area, shift: u32, buffer: &'a mut [u16; SOURCE]) -> (&'a [u16], usize) {
    let (w, h) = picture.sps.plane_size(area.component);
    let log2 = picture.sps.log2_ctb - shift;
    let line = |y: isize| y.clamp(0, h as isize - 1) as usize;
    let (first, last) = (line(area.y), line(area.y + area.h as isize - 1));
    let is_inside = area.x >= 0 && area.x as usize + area.w <= w && area.y >= 0 && area.y as usize + area.h <= h;
    if is_inside && first >> log2 == last >> log2 {
        let row = &picture.row(first >> log2).planes[area.component];
        return (&row[(first & ((1 << log2) - 1)) * w + area.x as usize..], w);
    }
    let mut current = first >> log2;
    let mut row = &picture.row(current).planes[area.component];
    for (i, out) in buffer.chunks_exact_mut(area.w).take(area.h).enumerate() {
        let y = line(area.y + i as isize);
        if y >> log2 != current {
            current = y >> log2;
            row = &picture.row(current).planes[area.component];
        }
        let from = &row[(y & ((1 << log2) - 1)) * w..][..w];
        if area.x >= 0 && area.x as usize + area.w <= w {
            out.copy_from_slice(&from[area.x as usize..][..area.w]);
        } else {
            for (x, sample) in out.iter_mut().enumerate() {
                *sample = from[(area.x + x as isize).clamp(0, w as isize - 1) as usize];
            }
        }
    }
    (buffer, area.w)
}
