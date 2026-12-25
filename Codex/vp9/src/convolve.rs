//! Interpolation between samples with filters of 8 values.

/// Samples from 3 columns and 3 rows before the block
pub struct Source<'a> {
    pub data: &'a [u16],
    pub stride: usize,
}

/// What has to be calculated, and where the result is stored
pub struct Job<'a, 'b> {
    pub rows: &'a mut [&'b mut [u16]],
    pub column: usize,
    pub width: usize,
    /// For every 1/16 of a sample
    pub kernels: &'static [Kernel; 16],
    pub fraction: (usize, usize),
    /// The result is the average with what is there already.
    pub is_second: bool,
    pub max: u16,
}

pub type Kernel = [i16; 8];

pub const MAX_ROWS: usize = 2 * 64 + 8;

/// Rows after the horizontal filter
pub type Middle = [u16; 64 * MAX_ROWS];

/// Where the result of a filter is stored
trait Target {
    fn row(&mut self, y: usize) -> &mut [u16];
}

impl Target for Job<'_, '_> {
    #[inline(always)]
    fn row(&mut self, y: usize) -> &mut [u16] {
        &mut self.rows[y][self.column..][..self.width]
    }
}

struct MiddleRows<'a> {
    middle: &'a mut Middle,
    width: usize,
}

impl Target for MiddleRows<'_> {
    #[inline(always)]
    fn row(&mut self, y: usize) -> &mut [u16] {
        &mut self.middle[y * 64..][..self.width]
    }
}

/// How the samples of a block are calculated from those of a source
struct Pass {
    kernel: Kernel,
    /// Distance of the samples that belong together: 1, or the length of a row
    step: usize,
    rows: usize,
    is_second: bool,
    max: u16,
}

/// `filter` for a certain processor
trait Filter {
    fn filter(to: &mut impl Target, from: Source, pass: &Pass);
}

pub fn convolve(job: Job, source: Source, middle: &mut Middle) {
    if job.fraction == (0, 0) {
        return copy(job, source);
    }
    #[cfg(target_arch = "x86_64")]
    if is_x86_feature_detected!("avx2") {
        return run::<avx2::Avx2>(job, source, middle);
    }
    run::<Portable>(job, source, middle)
}

fn copy(mut job: Job, source: Source) {
    for y in 0..job.rows.len() {
        let is_second = job.is_second;
        let to = job.row(y);
        let from = &source.data[(y + 3) * source.stride + 3..][..to.len()];
        if is_second {
            average(to, from);
        } else {
            to.copy_from_slice(from);
        }
    }
}

fn run<F: Filter>(mut job: Job, source: Source, middle: &mut Middle) {
    let (x, y) = job.fraction;
    let Source { data, stride } = source;
    let (rows, max) = (job.rows.len(), job.max);
    let mut last = Pass { kernel: job.kernels[x], step: 1, rows, is_second: job.is_second, max };
    if y == 0 {
        return F::filter(&mut job, Source { data: &data[3 * stride..], stride }, &last);
    }
    last.kernel = job.kernels[y];
    if x == 0 {
        last.step = stride;
        return F::filter(&mut job, Source { data: &data[3..], stride }, &last);
    }
    let first = Pass { kernel: job.kernels[x], step: 1, rows: rows + 7, is_second: false, max };
    F::filter(&mut MiddleRows { middle, width: job.width }, source, &first);
    last.step = 64;
    F::filter(&mut job, Source { data: middle, stride: 64 }, &last);
}

fn average(to: &mut [u16], other: &[u16]) {
    for (to, other) in to.iter_mut().zip(other) {
        *to = (*to + other + 1) >> 1;
    }
}

fn filter_samples(samples: [u16; 8], kernel: &Kernel, max: u16) -> u16 {
    let sum: i32 = samples.iter().zip(kernel).map(|(&sample, &factor)| sample as i32 * factor as i32).sum();
    ((sum + 64) >> 7).clamp(0, max as i32) as u16
}

fn filter_row(to: &mut [u16], from: [&[u16]; 8], pass: &Pass) {
    let from = from.map(|row| &row[..to.len()]);
    for (x, to) in to.iter_mut().enumerate() {
        let value = filter_samples(from.map(|row| row[x]), &pass.kernel, pass.max);
        *to = if pass.is_second { (*to + value + 1) >> 1 } else { value };
    }
}

struct Portable;

impl Filter for Portable {
    fn filter(to: &mut impl Target, from: Source, pass: &Pass) {
        for y in 0..pass.rows {
            let from = &from.data[y * from.stride..];
            filter_row(to.row(y), std::array::from_fn(|i| &from[i * pass.step..]), pass);
        }
    }
}

/// `steps` are the distances of samples in the source, in units of 1/16.
pub fn convolve_scaled(mut job: Job, source: Source, steps: (usize, usize), source_rows: usize, middle: &mut Middle) {
    let (middle, _) = middle.as_chunks_mut::<64>();
    for (to, from) in middle.iter_mut().zip(source.data.chunks(source.stride)).take(source_rows) {
        for (i, to) in to[..job.width].iter_mut().enumerate() {
            let position = job.fraction.0 + steps.0 * i;
            let samples = from[position >> 4..][..8].try_into().unwrap();
            *to = filter_samples(samples, &job.kernels[position & 15], job.max);
        }
    }
    for y in 0..job.rows.len() {
        let position = job.fraction.1 + steps.1 * y;
        let from: &[_; 8] = middle[position >> 4..][..8].try_into().unwrap();
        let kernel = job.kernels[position & 15];
        let pass = Pass { kernel, step: 64, rows: 1, is_second: job.is_second, max: job.max };
        filter_row(job.row(y), from.each_ref().map(|row| &row[..]), &pass);
    }
}

#[cfg(target_arch = "x86_64")]
mod avx2 {
    use super::{Filter, Pass, Source, Target};
    use std::arch::x86_64::*;

    /// Must only be used if the processor has AVX2.
    pub struct Avx2;

    impl Filter for Avx2 {
        fn filter(to: &mut impl Target, from: Source, pass: &Pass) {
            // SAFETY: the processor has AVX2.
            unsafe { filter(to, from, pass) }
        }
    }

    /// Multiplies pairs of neighbors with 16 bits, which the compiler does not find on its own. This makes the whole
    /// decoder about twice as fast.
    #[target_feature(enable = "avx2")]
    fn filter(to: &mut impl Target, from: Source, pass: &Pass) {
        let mut factors = [_mm256_setzero_si256(); 4];
        for (factor, pair) in factors.iter_mut().zip(pass.kernel.chunks_exact(2)) {
            *factor = _mm256_set1_epi32(pair[0] as u16 as i32 | (pair[1] as i32) << 16);
        }
        let max = _mm256_set1_epi16(pass.max as i16);
        for y in 0..pass.rows {
            let to = to.row(y);
            let width = to.len();
            assert!(width % 4 == 0);
            let from = &from.data[y * from.stride..][..7 * pass.step + width];
            let mut x = 0;
            while x < width {
                // SAFETY: the loads and stores of 16, 8 or 4 samples end before `width`, or `7 * step + width`.
                unsafe {
                    let to = to.as_mut_ptr().add(x);
                    let from = |i: usize| from.as_ptr().add(x + i * pass.step);
                    if x + 16 <= width {
                        let mut result = combine(|i| _mm256_loadu_si256(from(i).cast()), &factors, max);
                        if pass.is_second {
                            result = _mm256_avg_epu16(result, _mm256_loadu_si256(to.cast()));
                        }
                        _mm256_storeu_si256(to.cast(), result);
                        x += 16;
                    } else if x + 8 <= width {
                        let load = |i| _mm256_castsi128_si256(_mm_loadu_si128(from(i).cast()));
                        let mut result = _mm256_castsi256_si128(combine(load, &factors, max));
                        if pass.is_second {
                            result = _mm_avg_epu16(result, _mm_loadu_si128(to.cast()));
                        }
                        _mm_storeu_si128(to.cast(), result);
                        x += 8;
                    } else {
                        let load = |i| _mm256_castsi128_si256(_mm_loadl_epi64(from(i).cast()));
                        let mut result = _mm256_castsi256_si128(combine(load, &factors, max));
                        if pass.is_second {
                            result = _mm_avg_epu16(result, _mm_loadl_epi64(to.cast()));
                        }
                        _mm_storel_epi64(to.cast(), result);
                        x += 4;
                    }
                }
            }
        }
    }

    #[inline]
    #[target_feature(enable = "avx2")]
    fn combine(load: impl Fn(usize) -> __m256i, factors: &[__m256i; 4], max: __m256i) -> __m256i {
        let mut low = _mm256_set1_epi32(64);
        let mut high = low;
        for (i, &factor) in factors.iter().enumerate() {
            let (a, b) = (load(2 * i), load(2 * i + 1));
            low = _mm256_add_epi32(low, _mm256_madd_epi16(_mm256_unpacklo_epi16(a, b), factor));
            high = _mm256_add_epi32(high, _mm256_madd_epi16(_mm256_unpackhi_epi16(a, b), factor));
        }
        let result = _mm256_packus_epi32(_mm256_srai_epi32::<7>(low), _mm256_srai_epi32::<7>(high));
        _mm256_min_epu16(result, max)
    }
}

#[cfg(all(test, target_arch = "x86_64"))]
mod tests {
    use super::*;
    use crate::tables::FILTERS;

    #[test]
    fn same_result_with_avx2() {
        if !is_x86_feature_detected!("avx2") {
            return;
        }
        let mut random = 1u32;
        let mut next = || {
            random = random.wrapping_mul(1664525).wrapping_add(1013904223);
            random >> 20
        };
        let data: Vec<_> = (0..80 * 80).map(|_| next() as u16).collect();
        for round in 0..200 {
            let fraction = (next() as usize & 15, 1 + next() as usize % 15);
            let (width, height) = ([4, 8, 12, 32, 60, 64][round % 6], 1 + next() as usize % 64);
            let calculate = |convolve: fn(Job, Source, &mut Middle)| {
                let mut result = vec![vec![100; 70]; height];
                let mut rows: Vec<_> = result.iter_mut().map(|row| &mut row[..]).collect();
                let kernels = &FILTERS[round % 4];
                let job =
                    Job { rows: &mut rows, column: 3, width, kernels, fraction, is_second: round & 1 == 1, max: 4095 };
                convolve(job, Source { data: &data, stride: 80 }, &mut [0; 64 * MAX_ROWS]);
                result
            };
            assert_eq!(calculate(run::<avx2::Avx2>), calculate(run::<Portable>));
        }
    }
}
