//! Pictures that others are predicted from, with a border so that motion can point to the outside.

use super::metrics::Source;
use crate::interpolate::{self as filter, Middle, Shape, LINE};
use crate::picture::{Mv, Picture, Row};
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
    /// Far outside of the picture the position is moved to one that has the same samples.
    #[inline]
    fn block(&self, x: isize, y: isize, w: usize, h: usize, margin: usize) -> Source<'_> {
        let limit = |value: isize, size: usize, length: usize| {
            let end = (length + self.border) as isize - size as isize - 4;
            value.clamp(4 - self.border as isize, end) + self.border as isize
        };
        let (x, y) = (limit(x, w, self.width) as usize - margin, limit(y, h, self.height) as usize - margin);
        Source::new(&self.data[y * self.stride + x..], self.stride)
    }
}

pub struct Reference {
    /// Contains the motion of the picture
    pub picture: Arc<Picture>,
    pub planes: [Plane; 3],
}

impl Reference {
    /// Copies all rows of a picture that is finished.
    pub fn new(picture: Arc<Picture>, old: Option<Reference>) -> Self {
        let sps = &picture.sps;
        let planes = match old {
            Some(old) => old.planes,
            None => std::array::from_fn(|i| {
                let (w, h) = sps.plane_size(i);
                Plane::new(w, h, if i == 0 { BORDER } else { BORDER / 2 })
            }),
        };
        let mut out = Reference { picture: picture.clone(), planes };
        std::thread::scope(|scope| {
            for (i, plane) in out.planes.iter_mut().enumerate() {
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
                if i == 0 {
                    scope.spawn(copy);
                } else {
                    copy();
                }
            }
        });
        out
    }

    /// Luma samples at a whole position
    #[inline]
    pub fn luma(&self, x: isize, y: isize, w: usize, h: usize) -> Source<'_> {
        self.planes[0].block(x, y, w, h, 0)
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
