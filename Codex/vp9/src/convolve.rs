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

pub fn convolve(job: Job, source: Source, middle: &mut Middle) {
    #[cfg(target_arch = "x86_64")]
    if is_x86_feature_detected!("avx2") {
        // SAFETY: the processor has AVX2.
        return unsafe { avx2::convolve(job, source, middle) };
    }
    run(job, source, middle, filter_row);
}

/// `filter` calculates a row from 8 others, which have the same length.
#[inline(always)]
fn run(job: Job, source: Source, middle: &mut Middle, filter: impl Fn(&mut [u16], [&[u16]; 8], &Kernel, u16)) {
    let Job { width, max, .. } = job;
    let (kernel_x, kernel_y) = (&job.kernels[job.fraction.0], &job.kernels[job.fraction.1]);
    let row = |y: usize| &source.data[y * source.stride..][..width + 7];
    let filter_x = |to: &mut [u16], y: usize| {
        let row = row(y);
        filter(to, std::array::from_fn(|i| &row[i..i + width]), kernel_x, max);
    };

    if job.fraction.0 > 0 && job.fraction.1 > 0 {
        for (y, to) in middle.chunks_exact_mut(64).take(job.rows.len() + 7).enumerate() {
            filter_x(&mut to[..width], y);
        }
    }
    let mut line = [0; 64];
    for (y, to) in job.rows.iter_mut().enumerate() {
        let to = &mut to[job.column..][..width];
        let result = if job.is_second { &mut line[..width] } else { &mut *to };
        match (job.fraction.0 > 0, job.fraction.1 > 0) {
            (false, false) => result.copy_from_slice(&row(y + 3)[3..3 + width]),
            (true, false) => filter_x(result, y + 3),
            (false, true) => filter(result, std::array::from_fn(|i| &row(y + i)[3..3 + width]), kernel_y, max),
            (true, true) => {
                let rows = std::array::from_fn(|i| &middle[(y + i) * 64..][..width]);
                filter(result, rows, kernel_y, max);
            }
        }
        if job.is_second {
            average(to, &line[..width]);
        }
    }
}

#[inline(always)]
fn average(to: &mut [u16], other: &[u16]) {
    for (to, other) in to.iter_mut().zip(other) {
        *to = (*to + other + 1) >> 1;
    }
}

#[inline(always)]
fn filter_samples(samples: [u16; 8], kernel: &Kernel, max: u16) -> u16 {
    let sum: i32 = samples.iter().zip(kernel).map(|(&sample, &factor)| sample as i32 * factor as i32).sum();
    ((sum + 64) >> 7).clamp(0, max as i32) as u16
}

#[inline(always)]
fn filter_row(to: &mut [u16], from: [&[u16]; 8], kernel: &Kernel, max: u16) {
    let from = from.map(|row| &row[..to.len()]);
    for (x, to) in to.iter_mut().enumerate() {
        *to = filter_samples(from.map(|row| row[x]), kernel, max);
    }
}

/// `steps` are the distances of samples in the source, in units of 1/16.
pub fn convolve_scaled(job: Job, source: Source, steps: (usize, usize), source_rows: usize, middle: &mut Middle) {
    let (middle, _) = middle.as_chunks_mut::<64>();
    for (to, from) in middle.iter_mut().zip(source.data.chunks(source.stride)).take(source_rows) {
        for (i, to) in to[..job.width].iter_mut().enumerate() {
            let position = job.fraction.0 + steps.0 * i;
            let samples = from[position >> 4..][..8].try_into().unwrap();
            *to = filter_samples(samples, &job.kernels[position & 15], job.max);
        }
    }
    let mut line = [0; 64];
    let line = &mut line[..job.width];
    for (i, row) in job.rows.iter_mut().enumerate() {
        let position = job.fraction.1 + steps.1 * i;
        let from: &[_; 8] = middle[position >> 4..][..8].try_into().unwrap();
        filter_row(line, from.each_ref().map(|row| &row[..job.width]), &job.kernels[position & 15], job.max);
        let to = &mut row[job.column..][..job.width];
        if job.is_second {
            average(to, line);
        } else {
            to.copy_from_slice(line);
        }
    }
}

#[cfg(target_arch = "x86_64")]
mod avx2 {
    use super::{Job, Kernel, Middle, Source};
    use std::arch::x86_64::*;

    #[target_feature(enable = "avx2")]
    pub fn convolve(job: Job, source: Source, middle: &mut Middle) {
        super::run(job, source, middle, |to, from, kernel, max| filter_row(to, from, kernel, max));
    }

    /// Multiplies pairs of neighbors with 16 bits, which the compiler does not find on its own.
    /// Multiplies pairs of neighbors with 16 bits, which the compiler does not find on its own. This makes the whole
    /// decoder about twice as fast.
    #[inline]
    #[target_feature(enable = "avx2")]
    fn filter_row(to: &mut [u16], from: [&[u16]; 8], kernel: &Kernel, max: u16) {
        let width = to.len();
        assert!(from.iter().all(|row| row.len() == width));
        let mut factors = [_mm256_setzero_si256(); 4];
        for (factor, pair) in factors.iter_mut().zip(kernel.chunks_exact(2)) {
            *factor = _mm256_set1_epi32(pair[0] as u16 as i32 | (pair[1] as i32) << 16);
        }
        let max_values = _mm256_set1_epi16(max as i16);
        let mut rows = [_mm256_setzero_si256(); 8];
        let mut x = 0;
        // SAFETY: all rows have `width` samples, the loads and stores of 16, 8 and 4 samples stay below it.
        unsafe {
            while x + 16 <= width {
                for (row, from) in rows.iter_mut().zip(&from) {
                    *row = _mm256_loadu_si256(from.as_ptr().add(x).cast());
                }
                _mm256_storeu_si256(to.as_mut_ptr().add(x).cast(), filter(&rows, &factors, max_values));
                x += 16;
            }
            if x + 8 <= width {
                for (row, from) in rows.iter_mut().zip(&from) {
                    *row = _mm256_castsi128_si256(_mm_loadu_si128(from.as_ptr().add(x).cast()));
                }
                let result = _mm256_castsi256_si128(filter(&rows, &factors, max_values));
                _mm_storeu_si128(to.as_mut_ptr().add(x).cast(), result);
                x += 8;
            }
            if x + 4 <= width {
                for (row, from) in rows.iter_mut().zip(&from) {
                    *row = _mm256_castsi128_si256(_mm_loadl_epi64(from.as_ptr().add(x).cast()));
                }
                let result = _mm256_castsi256_si128(filter(&rows, &factors, max_values));
                _mm_storel_epi64(to.as_mut_ptr().add(x).cast(), result);
                x += 4;
            }
        }
        for x in x..width {
            to[x] = super::filter_samples(from.map(|row| row[x]), kernel, max);
        }
    }

    #[inline]
    #[target_feature(enable = "avx2")]
    fn filter(rows: &[__m256i; 8], factors: &[__m256i; 4], max: __m256i) -> __m256i {
        let mut low = _mm256_set1_epi32(64);
        let mut high = low;
        for (pair, &factor) in rows.chunks_exact(2).zip(factors) {
            low = _mm256_add_epi32(low, _mm256_madd_epi16(_mm256_unpacklo_epi16(pair[0], pair[1]), factor));
            high = _mm256_add_epi32(high, _mm256_madd_epi16(_mm256_unpackhi_epi16(pair[0], pair[1]), factor));
        }
        let result = _mm256_packus_epi32(_mm256_srai_epi32::<7>(low), _mm256_srai_epi32::<7>(high));
        _mm256_min_epu16(result, max)
    }
}
