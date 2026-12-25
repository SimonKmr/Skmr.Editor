//! Filters for positions between the samples, and the way from their result back to samples.

use crate::simd::wide;

/// Is subtracted from all results. Without it the largest ones would not fit into 16 bits.
const OFFSET: i32 = 8192;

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

/// `source` begins with the first sample that the filters need, 3 to the left if there is a horizontal part, and 3 above if there is a vertical one.
pub fn luma(source: &[u16], stride: usize, middle: &mut Middle, out: &mut Part, shape: Shape) {
    filter(source, stride, middle, out, shape, &LUMA[shape.x], &LUMA[shape.y]);
}

/// The same with one sample before.
pub fn chroma(source: &[u16], stride: usize, middle: &mut Middle, out: &mut Part, shape: Shape) {
    filter(source, stride, middle, out, shape, &CHROMA[shape.x], &CHROMA[shape.y]);
}

#[inline]
fn filter<const N: usize>(source: &[u16], stride: usize, middle: &mut Middle, out: &mut Part, shape: Shape, x: &[i16; N], y: &[i16; N]) {
    let Shape { w, h, bit_depth, .. } = shape;
    let first = |out: &mut [i16], step: usize, h: usize, factors: &[i16; N], offset: i32| {
        if bit_depth == 8 {
            narrow_filter(source, stride, step, out, w, h, factors, offset);
        } else {
            wide_filter(source, stride, step, out, w, h, factors, bit_depth - 8, offset);
        }
    };
    match (shape.x != 0, shape.y != 0) {
        (false, false) => copy(source, stride, out, w, h, bit_depth),
        (true, false) => first(out, 1, h, x, OFFSET),
        (false, true) => first(out, stride, h, y, OFFSET),
        (true, true) => {
            first(middle, 1, h + N - 1, x, 0);
            wide_filter(middle, LINE, LINE, out, w, h, y, 6, OFFSET);
        }
    }
}

wide! {
    pub fn copy(source: &[u16], stride: usize, out: &mut Part, w: usize, h: usize, bit_depth: u32) {
        for (out, line) in out.chunks_exact_mut(LINE).zip(source.chunks(stride)).take(h) {
            for (out, &sample) in out[..w].iter_mut().zip(line) {
                *out = (sample << (14 - bit_depth)) as i16 - OFFSET as i16;
            }
        }
    }
}

wide! {
    /// Filter for 8 bits. `step` is the distance of the samples that belong to one result.
    pub fn narrow_filter<const N: usize>(source: &[u16], stride: usize, step: usize, out: &mut [i16], w: usize, h: usize, factors: &[i16; N], offset: i32) {
        for (y, out) in out.chunks_exact_mut(LINE).take(h).enumerate() {
            let lines: [&[u16]; N] = std::array::from_fn(|k| &source[y * stride + k * step..][..w]);
            for (x, out) in out[..w].iter_mut().enumerate() {
                // The result always fits, therefore it does not matter if the steps between do not.
                let mut sum = -offset as i16;
                for k in 0..N {
                    sum = sum.wrapping_add(factors[k].wrapping_mul(lines[k][x] as i16));
                }
                *out = sum;
            }
        }
    }
}

/// Samples have at most 12 bits, so they can be used like signed numbers.
trait Sample: Copy {
    fn wide(self) -> i32;
}

impl Sample for i16 {
    #[inline(always)]
    fn wide(self) -> i32 {
        self as i32
    }
}

impl Sample for u16 {
    #[inline(always)]
    fn wide(self) -> i32 {
        self as i32
    }
}

/// The same with 32 bits before the result is shifted
#[allow(clippy::too_many_arguments)]
#[inline]
fn wide_filter<T: Sample, const N: usize>(source: &[T], stride: usize, step: usize, out: &mut [i16], w: usize, h: usize, factors: &[i16; N], shift: u32, offset: i32) {
    #[cfg(target_arch = "x86_64")]
    if std::arch::is_x86_feature_detected!("avx2") && source.len() >= (h - 1) * stride + (N - 1) * step + w.next_multiple_of(16) {
        // SAFETY: the function only needs AVX2, and it was just checked that the processor has it.
        return unsafe { filter_pairs(source, stride, step, out, w, h, factors, shift, offset) };
    }
    for (y, out) in out.chunks_exact_mut(LINE).take(h).enumerate() {
        let lines: [&[T]; N] = std::array::from_fn(|k| &source[y * stride + k * step..][..w]);
        for (x, out) in out[..w].iter_mut().enumerate() {
            let sum: i32 = (0..N).map(|k| factors[k] as i32 * lines[k][x].wide()).sum();
            *out = ((sum >> shift) - offset) as i16;
        }
    }
}

/// Calculates always 16 results at once, so it reads and writes also behind `w`. It uses the instruction that multiplies pairs
/// of numbers and adds them. The compiler does not find it by itself, and without it these filters need twice as many instructions.
#[cfg(target_arch = "x86_64")]
#[allow(clippy::too_many_arguments)]
#[target_feature(enable = "avx2")]
fn filter_pairs<T: Sample, const N: usize>(source: &[T], stride: usize, step: usize, out: &mut [i16], w: usize, h: usize, factors: &[i16; N], shift: u32, offset: i32) {
    use std::arch::x86_64::*;
    const { assert!(size_of::<T>() == 2) };
    let start = _mm256_set1_epi32(-offset << shift);
    let shift = _mm_cvtsi32_si128(shift as i32);
    let mut pairs = [_mm256_setzero_si256(); 4];
    for (pair, factors) in pairs.iter_mut().zip(factors.chunks_exact(2)) {
        *pair = _mm256_set1_epi32((factors[1] as i32) << 16 | factors[0] as u16 as i32);
    }
    for (y, out) in out.chunks_exact_mut(LINE).take(h).enumerate() {
        for (x, out) in out.chunks_exact_mut(16).take(w.div_ceil(16)).enumerate() {
            let mut low = start;
            let mut high = start;
            for k in 0..N / 2 {
                let place = y * stride + 2 * k * step + x * 16;
                let (a, b): (&[T; 16], &[T; 16]) = (source[place..place + 16].try_into().unwrap(), source[place + step..place + step + 16].try_into().unwrap());
                // SAFETY: both are arrays of 16 numbers with 2 bytes, which is what is read.
                let (a, b) = unsafe { (_mm256_loadu_si256(a.as_ptr().cast()), _mm256_loadu_si256(b.as_ptr().cast())) };
                low = _mm256_add_epi32(low, _mm256_madd_epi16(_mm256_unpacklo_epi16(a, b), pairs[k]));
                high = _mm256_add_epi32(high, _mm256_madd_epi16(_mm256_unpackhi_epi16(a, b), pairs[k]));
            }
            let result = _mm256_packs_epi32(_mm256_sra_epi32(low, shift), _mm256_sra_epi32(high, shift));
            // SAFETY: `out` has 16 numbers with 2 bytes.
            unsafe { _mm256_storeu_si256(out.as_mut_ptr().cast(), result) };
        }
    }
}

wide! {
    /// Rounds a prediction to samples.
    pub fn store(out: &mut [u16], stride: usize, part: &Part, w: usize, h: usize, bit_depth: u32) {
        let shift = 14 - bit_depth;
        let (round, max) = ((1 << shift >> 1) + OFFSET, (1 << bit_depth) - 1);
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
        let (round, max) = ((1 << (shift - 1)) + 2 * OFFSET, (1 << bit_depth) - 1);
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
        let (round, max) = ((1 << shift >> 1) + OFFSET * weight.0, (1 << bit_depth) - 1);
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
        let (round, max) = (((a.1 + b.1 + 1) << shift) + OFFSET * (a.0 + b.0), (1 << bit_depth) - 1);
        let parts = first.chunks_exact(LINE).zip(second.chunks_exact(LINE));
        for (out, (first, second)) in out.chunks_mut(stride).zip(parts).take(h) {
            for (out, (&x, &y)) in out[..w].iter_mut().zip(first.iter().zip(second)) {
                *out = ((x as i32 * a.0 + y as i32 * b.0 + round) >> (shift + 1)).clamp(0, max) as u16;
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    /// The formulas of the standard, without any limits
    fn simple(source: &[u16], stride: usize, x: usize, y: usize, column: usize, line: usize, bit_depth: u32) -> i32 {
        let horizontal = |line: usize| (0..8).map(|k| LUMA[x][k] as i32 * source[line * stride + column + k] as i32).sum::<i32>() >> (bit_depth - 8);
        (0..8).map(|k| LUMA[y][k] as i32 * horizontal(line + k)).sum::<i32>() >> 6
    }

    #[test]
    fn luma_is_exact() {
        const STRIDE: usize = 90;
        for bit_depth in [8, 10, 12] {
            let max = (1 << bit_depth) - 1;
            for (kind, x, y) in (0..3).flat_map(|kind| (0..16).map(move |i| (kind, i % 4, i / 4))) {
                // The second kind has the largest results that are possible, the third one the smallest
                let sample = |i: usize| {
                    let is_positive = (LUMA[x][i % STRIDE % 8] >= 0) == (LUMA[y][i / STRIDE % 8] >= 0);
                    match kind {
                        0 => (i * 7919 % 1031) as u16 & max,
                        1 => if is_positive { max } else { 0 },
                        _ => if is_positive { 0 } else { max },
                    }
                };
                let source: Vec<u16> = (0..STRIDE * 71).map(sample).collect();
                for w in [4, 8, 12, 16, 24, 64] {
                    let begin = if x > 0 { 0 } else { 3 } + if y > 0 { 0 } else { 3 * STRIDE };
                    let mut out = [0; 64 * LINE];
                    luma(&source[begin..], STRIDE, &mut [0; (64 + 7) * LINE], &mut out, Shape { w, h: 64, x, y, bit_depth });
                    let mut samples = vec![0; 64 * w];
                    store(&mut samples, w, &out, w, 64, bit_depth);
                    for i in 0..64 * w {
                        let value = simple(&source, STRIDE, x, y, i % w, i / w, bit_depth);
                        assert_eq!(out[i / w * LINE + i % w] as i32 + OFFSET, value, "{bit_depth} {kind} {x} {y} {w} {i}");
                        let shift = 14 - bit_depth;
                        assert_eq!(samples[i] as i32, ((value + (1 << shift >> 1)) >> shift).clamp(0, max as i32));
                    }
                }
            }
        }
    }
}
