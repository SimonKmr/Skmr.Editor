//! Pictures that others are predicted from, with a border so that motion can point to the outside.

use super::metrics::Source;
use crate::interpolate::{self as filter, Middle, Shape, LINE};
use crate::picture::{Mv, Picture, Row};
use crate::simd::wide;
use crate::work::Motion;
use std::sync::Arc;

/// Samples around the luma plane. It is enough for the largest block and the filters completely outside of the picture.
const BORDER: usize = 80;

/// Prediction with 14 bits, before it is rounded
pub type Part = [i16; 64 * LINE];

pub struct Plane {
    data: Vec<u16>,
    pub stride: usize,
    border: usize,
    width: usize,
    height: usize,
}

impl Plane {
    fn new(width: usize, height: usize, border: usize) -> Self {
        let stride = width + 2 * border;
        Plane { data: vec![0; stride * (height + 2 * border)], stride, border, width, height }
    }

    fn finish(&mut self) {
        let Plane { data, stride, border, width, height } = self;
        let (stride, border) = (*stride, *border);
        for line in data.chunks_exact_mut(stride).skip(border).take(*height) {
            let (first, last) = (line[border], line[border + *width - 1]);
            line[..border].fill(first);
            line[border + *width..].fill(last);
        }
        let last = (border + *height - 1) * stride;
        for y in 0..border {
            data.copy_within(border * stride..(border + 1) * stride, y * stride);
            data.copy_within(last..last + stride, last + (y + 1) * stride);
        }
    }

    /// The samples from a position on. `margin` samples to the left of it and above it are included.
    #[inline]
    fn block(&self, x: isize, y: isize, w: usize, h: usize, margin: usize) -> Source<'_> {
        Source::new(&self.data[self.start(x, y, w, h) - margin * (self.stride + 1)..], self.stride)
    }

    /// Index of the first sample of a block. Far outside of the picture the position is moved to one that has the same samples.
    #[inline]
    fn start(&self, x: isize, y: isize, w: usize, h: usize) -> usize {
        let limit = |value: isize, size: usize, length: usize| {
            let end = (length + self.border) as isize - size as isize - 4;
            value.clamp(4 - self.border as isize, end) + self.border as isize
        };
        limit(y, h, self.height) as usize * self.stride + limit(x, w, self.width) as usize
    }
}

pub struct Reference {
    /// Contains the motion of the picture
    pub picture: Arc<Picture>,
    pub planes: [Plane; 3],
    /// Luma between two samples: to the right, below, and both. They have the same size as the plane, and are only used for the search,
    /// because values that are rounded twice are not exact.
    halves: [Vec<u16>; 3],
}

impl Reference {
    /// Copies all rows of a picture that is finished.
    pub fn new(picture: Arc<Picture>, old: Option<Reference>, threads: usize) -> Self {
        let sps = &picture.sps;
        let (mut planes, mut halves) = match old {
            Some(old) => (old.planes, old.halves),
            None => {
                let planes: [Plane; 3] = std::array::from_fn(|i| {
                    let (w, h) = sps.plane_size(i);
                    Plane::new(w, h, if i == 0 { BORDER } else { BORDER / 2 })
                });
                let halves = std::array::from_fn(|_| vec![0; planes[0].data.len()]);
                (planes, halves)
            }
        };
        std::thread::scope(|scope| {
            for (i, plane) in planes.iter_mut().enumerate() {
                let picture = &picture;
                let mut copy = move || {
                    let mut lines = plane.data.chunks_exact_mut(plane.stride).skip(plane.border);
                    for y in 0..picture.sps.height_ctb {
                        let row: &Row = picture.row(y);
                        for from in row.planes[i].chunks_exact(plane.width) {
                            if let Some(to) = lines.next() {
                                to[plane.border..plane.border + plane.width].copy_from_slice(from);
                            }
                        }
                    }
                    plane.finish();
                };
                if i == 0 && threads > 1 {
                    scope.spawn(copy);
                } else {
                    copy();
                }
            }
        });
        let [right, below, both] = &mut halves;
        let (data, stride) = (&planes[0].data, planes[0].stride);
        let bit_depth = sps.bit_depth;
        let size = (data.len() / stride).div_ceil(threads) * stride;
        std::thread::scope(|scope| {
            for (i, (right, below)) in right.chunks_mut(size).zip(below.chunks_mut(size)).enumerate() {
                let mut fill = move || {
                    fill_halves(data, right, i * size, stride, 1, bit_depth);
                    fill_halves(data, below, i * size, stride, stride, bit_depth);
                };
                if threads > 1 {
                    scope.spawn(fill);
                } else {
                    fill();
                }
            }
        });
        let right = &*right;
        std::thread::scope(|scope| {
            for (i, both) in both.chunks_mut(size).enumerate() {
                let mut fill = move || fill_halves(right, both, i * size, stride, stride, bit_depth);
                if threads > 1 {
                    scope.spawn(fill);
                } else {
                    fill();
                }
            }
        });
        Reference { picture, planes, halves }
    }

    /// Luma samples at any position, which are nearly the same as the ones of the real prediction. `buffer` is used if it is necessary.
    #[inline]
    pub fn sketch<'a>(&'a self, place: Place, mv: Mv, buffer: &'a mut [u16]) -> Source<'a> {
        let plane = &self.planes[0];
        let (part_x, part_y) = (mv.x & 3, mv.y & 3);
        let start = plane.start(place.x as isize + (mv.x >> 2) as isize, place.y as isize + (mv.y >> 2) as isize, place.size, place.size);
        let [right, below, both] = &self.halves;
        // Next whole or half position in both directions
        let (next_x, next_y) = (start + (part_x == 3) as usize, start + (part_y == 3) as usize * plane.stride);
        let (first, second) = match (part_x, part_y) {
            (0, 0) => (&plane.data[start..], None),
            (2, 0) => (&right[start..], None),
            (0, 2) => (&below[start..], None),
            (2, 2) => (&both[start..], None),
            (_, 0) => (&plane.data[next_x..], Some(&right[start..])),
            (0, _) => (&plane.data[next_y..], Some(&below[start..])),
            (_, 2) => (&below[next_x..], Some(&both[start..])),
            (2, _) => (&right[next_y..], Some(&both[start..])),
            _ => (&right[next_y..], Some(&below[next_x..])),
        };
        let Some(second) = second else { return Source::new(first, plane.stride) };
        mean(buffer, place.size, Source::new(first, plane.stride), Source::new(second, plane.stride), place.size);
        Source::new(buffer, place.size)
    }

    /// Luma samples at a whole position
    #[inline]
    pub fn luma(&self, x: isize, y: isize, w: usize, h: usize) -> Source<'_> {
        self.planes[0].block(x, y, w, h, 0)
    }
}

/// Calculates the values between samples with the distance `step`, for the lines that begin at `first`.
fn fill_halves(data: &[u16], out: &mut [u16], first: usize, stride: usize, step: usize, bit_depth: u32) {
    let end = data.len().saturating_sub(4 * step + 1);
    for (y, line) in out.chunks_exact_mut(stride).enumerate() {
        // At the outer border all samples are the same.
        let place = first + y * stride;
        line.copy_from_slice(&data[place..place + stride]);
        let begin = if step == 1 { 3 } else { 0 };
        if place + begin < 3 * step || place + stride > end + 4 * (step == 1) as usize {
            continue;
        }
        let line = &mut line[begin..stride - if step == 1 { 4 } else { 0 }];
        let source = &data[place + begin - 3 * step..];
        if bit_depth == 8 {
            half_line(line, source, step);
        } else {
            half_line_wide(line, source, step, bit_depth);
        }
    }
}

wide! {
    pub fn half_line(out: &mut [u16], source: &[u16], step: usize) {
        let w = out.len();
        let lines: [&[u16]; 8] = std::array::from_fn(|k| &source[k * step..][..w]);
        for x in 0..w {
            let pair = |a: usize| (lines[a][x] + lines[7 - a][x]) as i16;
            let sum = 40 * pair(3) - 11 * pair(2) + 4 * pair(1) - pair(0);
            out[x] = ((sum + 32) >> 6).clamp(0, 255) as u16;
        }
    }
}

wide! {
    pub fn half_line_wide(out: &mut [u16], source: &[u16], step: usize, bit_depth: u32) {
        let w = out.len();
        let max = (1 << bit_depth) - 1;
        let lines: [&[u16]; 8] = std::array::from_fn(|k| &source[k * step..][..w]);
        for x in 0..w {
            let pair = |a: usize| (lines[a][x] + lines[7 - a][x]) as i32;
            let sum = 40 * pair(3) - 11 * pair(2) + 4 * pair(1) - pair(0);
            out[x] = ((sum + 32) >> 6).clamp(0, max) as u16;
        }
    }
}

wide! {
    /// Rounded average of two blocks
    pub fn mean(out: &mut [u16], stride: usize, a: Source, b: Source, size: usize) {
        for (y, out) in out.chunks_mut(stride).take(size).enumerate() {
            let (a, b) = (&a.data[y * a.stride..][..size], &b.data[y * b.stride..][..size]);
            for (out, (&a, &b)) in out[..size].iter_mut().zip(a.iter().zip(b)) {
                *out = (a + b + 1) >> 1;
            }
        }
    }
}

/// Memory for the interpolation
pub struct Buffers {
    pub middle: Middle,
    pub parts: [Part; 2],
}

impl Buffers {
    pub fn new() -> Box<Self> {
        Box::new(Buffers { middle: [0; (64 + 7) * LINE], parts: [[0; 64 * LINE]; 2] })
    }
}

/// A block of luma samples in the picture
#[derive(Clone, Copy, Debug)]
pub struct Place {
    pub x: usize,
    pub y: usize,
    /// Width and height
    pub size: usize,
}

/// Prediction with 14 bits for one component
pub fn interpolate(reference: &Reference, component: usize, place: Place, mv: Mv, bit_depth: u32, middle: &mut Middle, out: &mut Part) {
    let plane = &reference.planes[component];
    let (mv_x, mv_y) = (mv.x as isize, mv.y as isize);
    if component == 0 {
        let (x, y) = (place.x as isize + (mv_x >> 2), place.y as isize + (mv_y >> 2));
        let source = plane.block(x, y, place.size, place.size, 3);
        let shape = Shape { w: place.size, h: place.size, x: mv_x as usize & 3, y: mv_y as usize & 3, bit_depth };
        let skipped = if shape.x == 0 { 3 } else { 0 } + if shape.y == 0 { 3 * plane.stride } else { 0 };
        filter::luma(&source.data[skipped..], plane.stride, middle, out, shape);
    } else {
        let size = place.size / 2;
        let (x, y) = ((place.x / 2) as isize + (mv_x >> 3), (place.y / 2) as isize + (mv_y >> 3));
        let source = plane.block(x, y, size, size, 1);
        let shape = Shape { w: size, h: size, x: mv_x as usize & 7, y: mv_y as usize & 7, bit_depth };
        let skipped = if shape.x == 0 { 1 } else { 0 } + if shape.y == 0 { plane.stride } else { 0 };
        filter::chroma(&source.data[skipped..], plane.stride, middle, out, shape);
    }
}

/// Predicts a component of a block. `references` has the same order as `Job::references`.
#[allow(clippy::too_many_arguments)]
pub fn predict(references: &[Arc<Reference>], component: usize, place: Place, motion: &Motion, bit_depth: u32, buffers: &mut Buffers, out: &mut [u16], stride: usize) {
    let size = if component == 0 { place.size } else { place.size / 2 };
    let mut count = 0;
    for list in 0..2 {
        if motion.is_used(list) {
            let reference = &references[motion.picture[list] as usize];
            interpolate(reference, component, place, motion.mv[list], bit_depth, &mut buffers.middle, &mut buffers.parts[count]);
            count += 1;
        }
    }
    let [first, second] = &buffers.parts;
    if count == 2 {
        filter::average(out, stride, first, second, size, size, bit_depth);
    } else {
        filter::store(out, stride, first, size, size, bit_depth);
    }
}
