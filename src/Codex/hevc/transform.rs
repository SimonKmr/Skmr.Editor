//! From the coefficients to the difference of the samples.

use crate::simd::wide;

/// Upper left part of the matrix for 32x32, the smaller ones are contained in it. Every line is a basis function,
/// the second half follows from the symmetry.
#[rustfmt::skip]
pub static MATRIX: [[i16; 16]; 32] = [
    [64, 64, 64, 64, 64, 64, 64, 64, 64, 64, 64, 64, 64, 64, 64, 64],
    [90, 90, 88, 85, 82, 78, 73, 67, 61, 54, 46, 38, 31, 22, 13, 4],
    [90, 87, 80, 70, 57, 43, 25, 9, -9, -25, -43, -57, -70, -80, -87, -90],
    [90, 82, 67, 46, 22, -4, -31, -54, -73, -85, -90, -88, -78, -61, -38, -13],
    [89, 75, 50, 18, -18, -50, -75, -89, -89, -75, -50, -18, 18, 50, 75, 89],
    [88, 67, 31, -13, -54, -82, -90, -78, -46, -4, 38, 73, 90, 85, 61, 22],
    [87, 57, 9, -43, -80, -90, -70, -25, 25, 70, 90, 80, 43, -9, -57, -87],
    [85, 46, -13, -67, -90, -73, -22, 38, 82, 88, 54, -4, -61, -90, -78, -31],
    [83, 36, -36, -83, -83, -36, 36, 83, 83, 36, -36, -83, -83, -36, 36, 83],
    [82, 22, -54, -90, -61, 13, 78, 85, 31, -46, -90, -67, 4, 73, 88, 38],
    [80, 9, -70, -87, -25, 57, 90, 43, -43, -90, -57, 25, 87, 70, -9, -80],
    [78, -4, -82, -73, 13, 85, 67, -22, -88, -61, 31, 90, 54, -38, -90, -46],
    [75, -18, -89, -50, 50, 89, 18, -75, -75, 18, 89, 50, -50, -89, -18, 75],
    [73, -31, -90, -22, 78, 67, -38, -90, -13, 82, 61, -46, -88, -4, 85, 54],
    [70, -43, -87, 9, 90, 25, -80, -57, 57, 80, -25, -90, -9, 87, 43, -70],
    [67, -54, -78, 38, 85, -22, -90, 4, 90, 13, -88, -31, 82, 46, -73, -61],
    [64, -64, -64, 64, 64, -64, -64, 64, 64, -64, -64, 64, 64, -64, -64, 64],
    [61, -73, -46, 82, 31, -88, -13, 90, -4, -90, 22, 85, -38, -78, 54, 67],
    [57, -80, -25, 90, -9, -87, 43, 70, -70, -43, 87, 9, -90, 25, 80, -57],
    [54, -85, -4, 88, -46, -61, 82, 13, -90, 38, 67, -78, -22, 90, -31, -73],
    [50, -89, 18, 75, -75, -18, 89, -50, -50, 89, -18, -75, 75, 18, -89, 50],
    [46, -90, 38, 54, -90, 31, 61, -88, 22, 67, -85, 13, 73, -82, 4, 78],
    [43, -90, 57, 25, -87, 70, 9, -80, 80, -9, -70, 87, -25, -57, 90, -43],
    [38, -88, 73, -4, -67, 90, -46, -31, 85, -78, 13, 61, -90, 54, 22, -82],
    [36, -83, 83, -36, -36, 83, -83, 36, 36, -83, 83, -36, -36, 83, -83, 36],
    [31, -78, 90, -61, 4, 54, -88, 82, -38, -22, 73, -90, 67, -13, -46, 85],
    [25, -70, 90, -80, 43, 9, -57, 87, -87, 57, -9, -43, 80, -90, 70, -25],
    [22, -61, 85, -90, 73, -38, -4, 46, -78, 90, -82, 54, -13, -31, 67, -88],
    [18, -50, 75, -89, 89, -75, 50, -18, -18, 50, -75, 89, -89, 75, -50, 18],
    [13, -38, 61, -78, 88, -90, 85, -73, 54, -31, 4, 22, -46, 67, -82, 90],
    [9, -25, 43, -57, 70, -80, 87, -90, 90, -87, 80, -70, 57, -43, 25, -9],
    [4, -13, 22, -31, 38, -46, 54, -61, 67, -73, 78, -82, 85, -88, 90, -90],
];

/// The block is not transformed, only its precision has to be adapted.
pub fn skip(coeffs: &mut [i16], bit_depth: u32) {
    let shift = 20 - bit_depth;
    for value in coeffs {
        *value = ((((*value as i32) << 7) + (1 << (shift - 1))) >> shift) as i16;
    }
}

/// The transform for the difference to intra prediction in blocks of 4x4
pub fn dst(coeffs: &mut [i16], bit_depth: u32) {
    const M: [[i32; 4]; 4] = [[29, 55, 74, 84], [74, 74, 0, -74], [84, -29, -74, 55], [55, -84, 74, -29]];
    let mut middle = [0i16; 16];
    for x in 0..4 {
        for y in 0..4 {
            let sum: i32 = (0..4).map(|k| M[k][y] * coeffs[k * 4 + x] as i32).sum();
            middle[y * 4 + x] = ((sum + 64) >> 7).clamp(-32768, 32767) as i16;
        }
    }
    let shift = 20 - bit_depth;
    for y in 0..4 {
        for x in 0..4 {
            let sum: i32 = (0..4).map(|k| M[k][x] * middle[y * 4 + k] as i32).sum();
            coeffs[y * 4 + x] = ((sum + (1 << (shift - 1))) >> shift).clamp(-32768, 32767) as i16;
        }
    }
}

/// Output of the first pass, kept between the calls because it takes time to clear it
pub type Middle = [i16; 1024];

/// Coefficients of a block. Only the first `columns` and `rows` have other values than 0.
pub struct Coeffs<'a> {
    pub values: &'a [i16; 1024],
    pub log2: u32,
    pub columns: usize,
    pub rows: usize,
}

/// Transforms the coefficients and adds the result to the samples.
pub fn dct(coeffs: &Coeffs, middle: &mut Middle, plane: &mut [u16], stride: usize, bit_depth: u32) {
    #[cfg(target_arch = "x86_64")]
    if coeffs.log2 >= 4 && std::arch::is_x86_feature_detected!("avx2") {
        // SAFETY: the functions only need AVX2, and it was just checked that the processor has it.
        return unsafe {
            match coeffs.log2 {
                4 => avx2::dct::<8, 4>(&avx2::PAIRS_16, coeffs, middle, plane, stride, bit_depth),
                _ => avx2::dct::<16, 8>(&avx2::PAIRS_32, coeffs, middle, plane, stride, bit_depth),
            }
        };
    }
    match coeffs.log2 {
        2 => dct_of_size::<2>(coeffs, middle, plane, stride, bit_depth),
        3 => dct_of_size::<4>(coeffs, middle, plane, stride, bit_depth),
        4 => dct_of_size::<8>(coeffs, middle, plane, stride, bit_depth),
        _ => dct_of_size::<16>(coeffs, middle, plane, stride, bit_depth),
    }
}

wide! {
    /// `HALF` is half of the width and height.
    pub fn dct_of_size<const HALF: usize>(coeffs: &Coeffs, middle: &mut Middle, plane: &mut [u16], stride: usize, bit_depth: u32) {
        if HALF == 2 {
            columns::<HALF, 4>(coeffs, middle);
        } else {
            columns::<HALF, 8>(coeffs, middle);
        }
        lines::<HALF>(middle, coeffs.columns, plane, stride, bit_depth);
    }
}

/// First pass from top to bottom, `LANES` columns at once
#[inline(always)]
fn columns<const HALF: usize, const LANES: usize>(coeffs: &Coeffs, middle: &mut Middle) {
    let size = 2 * HALF;
    let step = 32 / size;
    for x in (0..coeffs.columns.min(size)).step_by(LANES) {
        for y in 0..HALF {
            let mut sums = [[0i32; LANES]; 2];
            for (k, line) in coeffs.values.chunks_exact(size).take(coeffs.rows).enumerate() {
                let factor = MATRIX[(k * step) & 31][y];
                let line: &[i16; LANES] = line[x..x + LANES].try_into().unwrap();
                let sum = &mut sums[k & 1];
                for i in 0..LANES {
                    sum[i] += factor as i32 * line[i] as i32;
                }
            }
            let [even, odd] = sums;
            let out: &mut [i16; LANES] = (&mut middle[y * size + x..][..LANES]).try_into().unwrap();
            for i in 0..LANES {
                out[i] = ((even[i] + odd[i] + 64) >> 7).clamp(-32768, 32767) as i16;
            }
            let out: &mut [i16; LANES] = (&mut middle[(size - 1 - y) * size + x..][..LANES]).try_into().unwrap();
            for i in 0..LANES {
                out[i] = ((even[i] - odd[i] + 64) >> 7).clamp(-32768, 32767) as i16;
            }
        }
    }
}

/// Second pass from left to right
#[inline(always)]
fn lines<const HALF: usize>(middle: &Middle, columns: usize, plane: &mut [u16], stride: usize, bit_depth: u32) {
    let size = 2 * HALF;
    let step = 32 / size;
    let shift = 20 - bit_depth;
    let round = 1 << (shift - 1);
    let max = (1 << bit_depth) - 1;
    for (line, out) in middle.chunks_exact(size).zip(plane.chunks_mut(stride)).take(size) {
        let (mut even, mut odd) = ([round; HALF], [0i32; HALF]);
        for (k, pair) in line[..columns.min(size)].chunks_exact(2).enumerate() {
            let factors: [&[i16; HALF]; 2] = [0, 1].map(|i| MATRIX[((2 * k + i) * step) & 31][..HALF].try_into().unwrap());
            for i in 0..HALF {
                even[i] += factors[0][i] as i32 * pair[0] as i32;
            }
            for i in 0..HALF {
                odd[i] += factors[1][i] as i32 * pair[1] as i32;
            }
        }
        let (left, right) = out[..size].split_at_mut(HALF);
        let (left, right): (&mut [u16; HALF], &mut [u16; HALF]) = (left.try_into().unwrap(), right.try_into().unwrap());
        for i in 0..HALF {
            left[i] = (left[i] as i32 + ((even[i] + odd[i]) >> shift)).clamp(0, max) as u16;
        }
        for i in 0..HALF {
            let k = HALF - 1 - i;
            right[i] = (right[i] as i32 + ((even[k] - odd[k]) >> shift)).clamp(0, max) as u16;
        }
    }
}

wide! {
    /// The same if only the first coefficient is not 0
    pub fn dc(value: i16, plane: &mut [u16], stride: usize, size: usize, bit_depth: u32) {
        let shift = 20 - bit_depth;
        let first = (64 * value as i32 + 64) >> 7;
        let difference = ((64 * first + (1 << (shift - 1))) >> shift) as i16;
        let max = (1 << bit_depth) - 1;
        for line in plane.chunks_mut(stride).take(size) {
            for sample in &mut line[..size] {
                *sample = (*sample as i16).saturating_add(difference).clamp(0, max) as u16;
            }
        }
    }
}

wide! {
    /// Adds the difference to the samples.
    pub fn add(plane: &mut [u16], stride: usize, difference: &[i16], size: usize, bit_depth: u32) {
        let max = (1 << bit_depth) - 1;
        for (line, difference) in plane.chunks_mut(stride).zip(difference.chunks_exact(size)) {
            for (sample, &difference) in line[..size].iter_mut().zip(difference) {
                *sample = (*sample as i16).saturating_add(difference).clamp(0, max) as u16;
            }
        }
    }
}

/// The same for the two largest sizes with the instruction that multiplies pairs of numbers and adds them. The compiler does not
/// find it by itself, and it needs only a third of the instructions.
#[cfg(target_arch = "x86_64")]
mod avx2 {
    use super::{Coeffs, Middle, MATRIX};
    use crate::simd::avx2::{load, store};
    use std::arch::x86_64::*;

    /// Factors of the lines `4 * i + k` and `4 * i + k + 2` in the lower and upper half of the numbers. The indices are `i`, `k` and the column.
    type Pairs<const COUNT: usize> = [[[i32; 16]; 2]; COUNT];

    pub static PAIRS_16: Pairs<4> = pairs(2);
    pub static PAIRS_32: Pairs<8> = pairs(1);

    const fn pairs<const COUNT: usize>(step: usize) -> Pairs<COUNT> {
        let mut out = [[[0; 16]; 2]; COUNT];
        let mut i = 0;
        while i < COUNT * 32 {
            let (pair, k, column) = (i / 32, i / 16 % 2, i % 16);
            let line = 4 * pair + k;
            out[pair][k][column] = MATRIX[line * step][column] as u16 as i32 | (MATRIX[(line + 2) * step][column] as i32) << 16;
            i += 1;
        }
        out
    }

    #[target_feature(enable = "avx2")]
    #[inline]
    fn load_pairs(from: &[i32]) -> __m256i {
        let from: &[i32; 8] = from[..8].try_into().unwrap();
        // SAFETY: the array has the 32 bytes that are read. It does not have to be aligned.
        unsafe { _mm256_loadu_si256(from.as_ptr().cast()) }
    }

    #[target_feature(enable = "avx2")]
    pub fn dct<const HALF: usize, const COUNT: usize>(
        pairs: &Pairs<COUNT>,
        coeffs: &Coeffs,
        middle: &mut Middle,
        plane: &mut [u16],
        stride: usize,
        bit_depth: u32,
    ) {
        let size = 2 * HALF;
        let zero = _mm256_setzero_si256();
        let round = _mm256_set1_epi32(64);
        for x in (0..coeffs.columns.min(size)).step_by(16) {
            // The lines `4 * i + k` and `4 * i + k + 2` mixed, in two halves
            let mut mixed = [[[zero; 2]; 2]; COUNT];
            let groups = coeffs.rows.div_ceil(4).min(COUNT);
            for (i, mixed) in mixed[..groups].iter_mut().enumerate() {
                for (k, mixed) in mixed.iter_mut().enumerate() {
                    let line = (4 * i + k) * size + x;
                    let (a, b) = (load(&coeffs.values[line..]), load(&coeffs.values[line + 2 * size..]));
                    *mixed = [_mm256_unpacklo_epi16(a, b), _mm256_unpackhi_epi16(a, b)];
                }
            }
            for y in 0..HALF {
                let mut sums = [[round, round], [zero, zero]];
                for (mixed, pairs) in mixed[..groups].iter().zip(pairs) {
                    for k in 0..2 {
                        let factors = _mm256_set1_epi32(pairs[k][y]);
                        for half in 0..2 {
                            sums[k][half] = _mm256_add_epi32(sums[k][half], _mm256_madd_epi16(mixed[k][half], factors));
                        }
                    }
                }
                let [even, odd] = sums;
                let pack = |a: __m256i, b: __m256i| _mm256_packs_epi32(_mm256_srai_epi32::<7>(a), _mm256_srai_epi32::<7>(b));
                store(&mut middle[y * size + x..], pack(_mm256_add_epi32(even[0], odd[0]), _mm256_add_epi32(even[1], odd[1])));
                let last = (size - 1 - y) * size + x;
                store(&mut middle[last..], pack(_mm256_sub_epi32(even[0], odd[0]), _mm256_sub_epi32(even[1], odd[1])));
            }
        }

        let shift = 20 - bit_depth;
        let round = _mm256_set1_epi32(1 << (shift - 1));
        let shift = _mm_cvtsi32_si128(shift as i32);
        let max = _mm256_set1_epi16((1 << bit_depth) - 1);
        for (line, out) in middle.chunks_exact(size).zip(plane.chunks_mut(stride)).take(size) {
            let mut sums = [[round, round], [zero, zero]];
            for (values, pairs) in line[..coeffs.columns.min(size)].chunks_exact(4).zip(pairs) {
                for k in 0..2 {
                    let pair = _mm256_set1_epi32(values[k] as u16 as i32 | (values[k + 2] as i32) << 16);
                    for half in 0..HALF / 8 {
                        sums[k][half] = _mm256_add_epi32(sums[k][half], _mm256_madd_epi16(load_pairs(&pairs[k][half * 8..]), pair));
                    }
                }
            }
            let [even, odd] = sums;
            let left: [__m256i; 2] = [_mm256_add_epi32(even[0], odd[0]), _mm256_add_epi32(even[1], odd[1])];
            let right: [__m256i; 2] = [_mm256_sub_epi32(even[0], odd[0]), _mm256_sub_epi32(even[1], odd[1])];
            // The right half is calculated from the right to the left.
            let turn = |value: __m256i| _mm256_permutevar8x32_epi32(value, _mm256_setr_epi32(7, 6, 5, 4, 3, 2, 1, 0));
            let pack = |a: __m256i, b: __m256i| {
                let packed = _mm256_packs_epi32(_mm256_sra_epi32(a, shift), _mm256_sra_epi32(b, shift));
                _mm256_permute4x64_epi64::<0b11011000>(packed)
            };
            let mut add = |x: usize, difference: __m256i| {
                let sum = _mm256_adds_epi16(load(&out[x..]), difference);
                store(&mut out[x..], _mm256_min_epi16(_mm256_max_epi16(sum, zero), max));
            };
            if HALF == 8 {
                add(0, pack(left[0], turn(right[0])));
            } else {
                add(0, pack(left[0], left[1]));
                add(16, pack(turn(right[1]), turn(right[0])));
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn matrix_is_nearly_orthogonal() {
        for a in 0..32 {
            for b in 0..32 {
                let sign = if (a + b) % 2 == 0 { 1 } else { -1 };
                let sum: i32 = (0..16).map(|i| MATRIX[a][i] as i32 * MATRIX[b][i] as i32).sum::<i32>() * (1 + sign);
                let expected = if a == b { 131072 } else { 0 };
                assert!((sum - expected).abs() < 1000, "{a} {b} {sum}");
            }
        }
    }

    /// Direct calculation with the formula of the standard
    fn simple(coeffs: &[i16; 1024], size: usize) -> Vec<i32> {
        let factor = |k: usize, i: usize| {
            let sign = if k % 2 == 1 && i >= size / 2 { -1 } else { 1 };
            sign * MATRIX[k * 32 / size][if i < size / 2 { i } else { size - 1 - i }] as i32
        };
        let mut middle = vec![0; size * size];
        for y in 0..size {
            for x in 0..size {
                let sum: i32 = (0..size).map(|k| factor(k, y) * coeffs[k * size + x] as i32).sum();
                middle[y * size + x] = ((sum + 64) >> 7).clamp(-32768, 32767);
            }
        }
        (0..size * size).map(|i| ((0..size).map(|k| factor(k, i % size) * middle[i / size * size + k]).sum::<i32>() + 2048) >> 12).collect()
    }

    #[test]
    fn dct_is_exact() {
        for log2 in 2..=5 {
            let size = 1usize << log2;
            for (columns, rows) in [(4, 4), (size, 4), (4, size), (size / 2, size), (size, size)] {
                let (columns, rows) = (columns.max(4), rows);
                let mut values = [0; 1024];
                for i in (0..size * size).filter(|i| i % size < columns && i / size < rows) {
                    values[i] = ((i * 7919 + columns) % 401) as i16 * if i % 3 == 0 { 80 } else { -1 };
                }
                let mut plane = vec![100; size * size];
                let coeffs = Coeffs { values: &values, log2, columns, rows };
                dct(&coeffs, &mut [0; 1024], &mut plane, size, 8);
                let expected: Vec<u16> = simple(&values, size).iter().map(|value| (value + 100).clamp(0, 255) as u16).collect();
                assert_eq!(plane, expected, "{size} {columns} {rows}");
                // Without the special instructions
                let mut plane = vec![100; size * size];
                match log2 {
                    4 => dct_of_size::<8>(&coeffs, &mut [0; 1024], &mut plane, size, 8),
                    5 => dct_of_size::<16>(&coeffs, &mut [0; 1024], &mut plane, size, 8),
                    _ => continue,
                }
                assert_eq!(plane, expected, "{size} {columns} {rows}");
            }
        }
    }

    #[test]
    fn dc_is_the_same_as_dct() {
        let mut values = [0; 1024];
        values[0] = 1234;
        let (mut a, mut b) = ([99; 64], [99; 64]);
        dc(1234, &mut a, 8, 8, 8);
        dct(&Coeffs { values: &values, log2: 3, columns: 4, rows: 4 }, &mut [0; 1024], &mut b, 8, 8);
        assert_eq!(a, b);
    }
}
