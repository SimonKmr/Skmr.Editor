//! Filters for positions between the samples, and the way from their result back to samples.

use crate::simd::wide;

/// Distance of the lines in the results
pub const LINE: usize = 64;
type Part = [i16; 64 * LINE];

static LUMA: [[i16; 8]; 4] = [[0, 0, 0, 64, 0, 0, 0, 0], [-1, 4, -10, 58, 17, -5, 1, 0], [-1, 4, -11, 40, 40, -11, 4, -1], [0, 1, -5, 17, 58, -10, 4, -1]];
static CHROMA: [[i16; 4]; 8] = [
    [0, 64, 0, 0],
    [-2, 58, 10, -2],
    [-4, 54, 16, -2],
    [-6, 46, 28, -4],
    [-4, 36, 36, -4],
    [-4, 28, 46, -6],
    [-2, 16, 54, -4],
    [-2, 10, 58, -2],
];

/// What a filter needs apart from the samples
#[derive(Clone, Copy)]
pub struct Shape {
    pub w: usize,
    pub h: usize,
    /// Parts of the position between the samples, in quarters for luma and in eighths for chroma
    pub x: usize,
    pub y: usize,
    pub bit_depth: u32,
}

/// Lines between the two filters, kept because it takes time to clear them
pub type Middle = [i16; (64 + 7) * LINE];

wide! {
    /// `source` begins with the first sample that the filters need, 3 to the left if there is a horizontal part, and 3 above if there is a vertical one.
    pub fn luma(source: &[u16], stride: usize, middle: &mut Middle, out: &mut Part, shape: Shape) {
        filter(source, stride, middle, out, shape, &LUMA[shape.x], &LUMA[shape.y]);
    }
}

wide! {
    /// The same with one sample before.
    pub fn chroma(source: &[u16], stride: usize, middle: &mut Middle, out: &mut Part, shape: Shape) {
        filter(source, stride, middle, out, shape, &CHROMA[shape.x], &CHROMA[shape.y]);
    }
}

#[inline(always)]
fn filter<const N: usize>(source: &[u16], stride: usize, middle: &mut Middle, out: &mut Part, shape: Shape, x: &[i16; N], y: &[i16; N]) {
    let Shape { w, h, bit_depth, .. } = shape;
    match (shape.x != 0, shape.y != 0) {
        (false, false) => {
            for (out, line) in out.chunks_exact_mut(LINE).zip(source.chunks(stride)).take(h) {
                for (out, &sample) in out[..w].iter_mut().zip(line) {
                    *out = (sample << (14 - bit_depth)) as i16;
                }
            }
        }
        (true, false) => horizontal(source, stride, out, w, h, x, bit_depth),
        (false, true) => {
            for (i, out) in out.chunks_exact_mut(LINE).take(h).enumerate() {
                let lines: [&[u16]; N] = std::array::from_fn(|k| &source[(i + k) * stride..][..w]);
                if bit_depth == 8 {
                    for (x, out) in out[..w].iter_mut().enumerate() {
                        *out = narrow_sum(y, |k| lines[k][x] as i16);
                    }
                } else {
                    for (x, out) in out[..w].iter_mut().enumerate() {
                        *out = (wide_sum(y, |k| lines[k][x] as i16) >> (bit_depth - 8)) as i16;
                    }
                }
            }
        }
        (true, true) => {
            horizontal(source, stride, middle, w, h + N - 1, x, bit_depth);
            for (i, out) in out.chunks_exact_mut(LINE).take(h).enumerate() {
                let lines: [&[i16]; N] = std::array::from_fn(|k| &middle[(i + k) * LINE..][..w]);
                for (x, out) in out[..w].iter_mut().enumerate() {
                    *out = (wide_sum(y, |k| lines[k][x]) >> 6) as i16;
                }
            }
        }
    }
}

#[inline(always)]
fn horizontal<const N: usize>(source: &[u16], stride: usize, out: &mut [i16], w: usize, h: usize, factors: &[i16; N], bit_depth: u32) {
    for (out, line) in out.chunks_exact_mut(LINE).zip(source.chunks(stride)).take(h) {
        let columns: [&[u16]; N] = std::array::from_fn(|k| &line[k..][..w]);
        if bit_depth == 8 {
            for (x, out) in out[..w].iter_mut().enumerate() {
                *out = narrow_sum(factors, |k| columns[k][x] as i16);
            }
        } else {
            for (x, out) in out[..w].iter_mut().enumerate() {
                *out = (wide_sum(factors, |k| columns[k][x] as i16) >> (bit_depth - 8)) as i16;
            }
        }
    }
}

/// With 8 bits the result always fits, therefore it does not matter if the steps between do not.
#[inline(always)]
fn narrow_sum<const N: usize>(factors: &[i16; N], sample: impl Fn(usize) -> i16) -> i16 {
    let mut sum = 0i16;
    for k in 0..N {
        sum = sum.wrapping_add(factors[k].wrapping_mul(sample(k)));
    }
    sum
}

#[inline(always)]
fn wide_sum<const N: usize>(factors: &[i16; N], sample: impl Fn(usize) -> i16) -> i32 {
    let mut sum = 0;
    for k in 0..N {
        sum += factors[k] as i32 * sample(k) as i32;
    }
    sum
}

wide! {
    /// Rounds a prediction to samples.
    pub fn store(out: &mut [u16], stride: usize, part: &Part, w: usize, h: usize, bit_depth: u32) {
        let shift = 14 - bit_depth;
        let (round, max) = (1 << shift >> 1, (1 << bit_depth) - 1);
        for (out, part) in out.chunks_mut(stride).zip(part.chunks_exact(LINE)).take(h) {
            for (out, &value) in out[..w].iter_mut().zip(part) {
                *out = ((value as i32 + round) >> shift).clamp(0, max) as u16;
            }
        }
    }
}

wide! {
    pub fn average(out: &mut [u16], stride: usize, first: &Part, second: &Part, w: usize, h: usize, bit_depth: u32) {
        let shift = 15 - bit_depth;
        let (round, max) = (1 << (shift - 1), (1 << bit_depth) - 1);
        let parts = first.chunks_exact(LINE).zip(second.chunks_exact(LINE));
        for (out, (first, second)) in out.chunks_mut(stride).zip(parts).take(h) {
            for (out, (&a, &b)) in out[..w].iter_mut().zip(first.iter().zip(second)) {
                *out = ((a as i32 + b as i32 + round) >> shift).clamp(0, max) as u16;
            }
        }
    }
}

wide! {
    /// A weight is a pair of factor and offset.
    pub fn weighted(out: &mut [u16], stride: usize, part: &Part, w: usize, h: usize, bit_depth: u32, denom: u32, weight: (i32, i32)) {
        let shift = denom + 14 - bit_depth;
        let (round, max) = (1 << shift >> 1, (1 << bit_depth) - 1);
        for (out, part) in out.chunks_mut(stride).zip(part.chunks_exact(LINE)).take(h) {
            for (out, &value) in out[..w].iter_mut().zip(part) {
                *out = (((value as i32 * weight.0 + round) >> shift) + weight.1).clamp(0, max) as u16;
            }
        }
    }
}

wide! {
    pub fn weighted_average(
        out: &mut [u16],
        stride: usize,
        first: &Part,
        second: &Part,
        w: usize,
        h: usize,
        bit_depth: u32,
        denom: u32,
        a: (i32, i32),
        b: (i32, i32),
    ) {
        let shift = denom + 14 - bit_depth;
        let (round, max) = ((a.1 + b.1 + 1) << shift, (1 << bit_depth) - 1);
        let parts = first.chunks_exact(LINE).zip(second.chunks_exact(LINE));
        for (out, (first, second)) in out.chunks_mut(stride).zip(parts).take(h) {
            for (out, (&x, &y)) in out[..w].iter_mut().zip(first.iter().zip(second)) {
                *out = ((x as i32 * a.0 + y as i32 * b.0 + round) >> (shift + 1)).clamp(0, max) as u16;
            }
        }
    }
}
