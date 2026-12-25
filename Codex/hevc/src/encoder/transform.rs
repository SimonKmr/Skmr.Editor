//! From the difference of the samples to coefficients.

use crate::transform::MATRIX;

/// Factor of a line and a column of the matrix for 32x32
const fn factor(line: usize, column: usize) -> i16 {
    if column < 16 {
        MATRIX[line][column]
    } else if line.is_multiple_of(2) {
        MATRIX[line][31 - column]
    } else {
        -MATRIX[line][31 - column]
    }
}

/// The matrices for 4x4, 8x8, 16x16 and 32x32, always with 32 numbers for a line
static MATRICES: [[[i16; 32]; 32]; 4] = {
    let mut out = [[[0; 32]; 32]; 4];
    let mut log2 = 2;
    while log2 <= 5 {
        let size = 1usize << log2;
        let mut i = 0;
        while i < size * size {
            let (line, column) = (i / size, i % size);
            // The first half of a line of a smaller matrix is the first half of a line of the largest one.
            let value = factor(line * (32 / size), if column < size / 2 { column } else { 0 });
            out[log2 - 2][line][column] = value;
            i += 1;
        }
        i = 0;
        while i < size * size {
            let (line, column) = (i / size, i % size);
            if column >= size / 2 {
                let value = out[log2 - 2][line][size - 1 - column];
                out[log2 - 2][line][column] = if line % 2 == 0 { value } else { -value };
            }
            i += 1;
        }
        log2 += 1;
    }
    out
};

/// Transforms every column, the results of one column are next to each other in `out`.
#[inline(always)]
fn pass(input: &[i16], out: &mut [i16], size: usize, matrix: &[[i16; 32]; 32], shift: u32) {
    #[cfg(target_arch = "x86_64")]
    if size >= 8 && std::arch::is_x86_feature_detected!("avx2") {
        // SAFETY: the function only needs AVX2, and it was just checked that the processor has it.
        return unsafe { avx2::pass(input, out, size, matrix, shift) };
    }
    let round = 1 << (shift - 1);
    for x in 0..size {
        for k in 0..size {
            let sum: i32 = (0..size).map(|n| matrix[k][n] as i32 * input[n * size + x] as i32).sum();
            out[x * size + k] = ((sum + round) >> shift).clamp(-32768, 32767) as i16;
        }
    }
}

/// Transforms a block of the size `1 << log2`. `values` is replaced by the coefficients.
pub fn dct(values: &mut [i16; 1024], middle: &mut [i16; 1024], log2: usize, bit_depth: u32) {
    let size = 1 << log2;
    let matrix = &MATRICES[log2 - 2];
    // The first pass transforms the columns and exchanges the axes, the second one does the same with the lines.
    pass(values, middle, size, matrix, log2 as u32 + bit_depth - 9);
    pass(middle, values, size, matrix, log2 as u32 + 6);
}

/// The transform for the difference to intra prediction in blocks of 4x4
pub fn dst(values: &mut [i16; 1024], bit_depth: u32) {
    const M: [[i32; 4]; 4] = [[29, 55, 74, 84], [74, 74, 0, -74], [84, -29, -74, 55], [55, -84, 74, -29]];
    let pass = |input: &[i32; 16], shift: u32| -> [i32; 16] {
        std::array::from_fn(|i| {
            let (x, k) = (i / 4, i % 4);
            ((0..4).map(|n| M[k][n] * input[n * 4 + x]).sum::<i32>() + (1 << (shift - 1))) >> shift
        })
    };
    let input = std::array::from_fn(|i| values[i] as i32);
    let out = pass(&pass(&input, bit_depth - 7), 8);
    for (to, from) in values.iter_mut().zip(out) {
        *to = from as i16;
    }
}

#[cfg(target_arch = "x86_64")]
mod avx2 {
    use std::arch::x86_64::*;

    #[target_feature(enable = "avx2")]
    #[inline]
    fn load(from: &[i16]) -> __m128i {
        let from: &[i16; 8] = from[..8].try_into().unwrap();
        // SAFETY: the array has the 16 bytes that are read. It does not have to be aligned.
        unsafe { _mm_loadu_si128(from.as_ptr().cast()) }
    }

    #[target_feature(enable = "avx2")]
    #[inline]
    fn store(to: &mut [i16], value: __m128i) {
        let to: &mut [i16; 8] = (&mut to[..8]).try_into().unwrap();
        // SAFETY: the same as above
        unsafe { _mm_storeu_si128(to.as_mut_ptr().cast(), value) }
    }

    /// Always 8 columns at once. The lines of the matrix are symmetric, therefore lines of the input are added and subtracted first, and
    /// what remains is calculated with the instruction that multiplies pairs and adds them.
    #[target_feature(enable = "avx2")]
    pub fn pass(input: &[i16], out: &mut [i16], size: usize, matrix: &[[i16; 32]; 32], shift: u32) {
        let round = _mm256_set1_epi32(1 << (shift - 1));
        let shift = _mm_cvtsi32_si128(shift as i32);
        let zero = _mm_setzero_si128();
        for x in (0..size).step_by(8) {
            // Sums of four values have to fit in 16 bits. Strong edges give larger values, then all lines are multiplied.
            let mut all = [zero; 32];
            let mut bits = zero;
            for (n, line) in all[..size].iter_mut().enumerate() {
                *line = load(&input[n * size + x..]);
                bits = _mm_or_si128(bits, _mm_xor_si128(*line, _mm_srai_epi16::<15>(*line)));
            }
            let is_small = _mm_testz_si128(bits, _mm_set1_epi16(!8191)) != 0;
            let (mut even, mut odd) = ([zero; 16], [zero; 16]);
            for n in 0..size / 2 {
                let (a, b) = (all[n], all[size - 1 - n]);
                (even[n], odd[n]) = (_mm_add_epi16(a, b), _mm_sub_epi16(a, b));
            }
            let (mut even_even, mut even_odd) = ([zero; 8], [zero; 8]);
            for n in 0..size / 4 {
                let (a, b) = (even[n], even[size / 2 - 1 - n]);
                (even_even[n], even_odd[n]) = (_mm_add_epi16(a, b), _mm_sub_epi16(a, b));
            }
            let mix = |lines: &[__m128i], out: &mut [__m256i]| {
                for (out, pair) in out.iter_mut().zip(lines.chunks_exact(2)) {
                    *out = _mm256_set_m128i(_mm_unpackhi_epi16(pair[0], pair[1]), _mm_unpacklo_epi16(pair[0], pair[1]));
                }
            };
            let mut mixed = [[_mm256_setzero_si256(); 16]; 3];
            if is_small {
                mix(&odd[..size / 2], &mut mixed[0]);
                mix(&even_even[..size / 4], &mut mixed[1]);
                mix(&even_odd[..size / 4], &mut mixed[2]);
            } else {
                mix(&all[..size], &mut mixed[0]);
            }
            for k in (0..size).step_by(8) {
                let mut lines = [zero; 8];
                for (i, (line, factors)) in lines.iter_mut().zip(&matrix[k..k + 8]).enumerate() {
                    let (mixed, count) = match i % 4 {
                        _ if !is_small => (&mixed[0], size / 2),
                        0 => (&mixed[1], size / 8),
                        2 => (&mixed[2], size / 8),
                        _ => (&mixed[0], size / 4),
                    };
                    let mut sum = round;
                    for (mixed, pair) in mixed[..count].iter().zip(factors.chunks_exact(2)) {
                        let pair = _mm256_set1_epi32((pair[1] as i32) << 16 | pair[0] as u16 as i32);
                        sum = _mm256_add_epi32(sum, _mm256_madd_epi16(*mixed, pair));
                    }
                    let sum = _mm256_sra_epi32(sum, shift);
                    *line = _mm_packs_epi32(_mm256_castsi256_si128(sum), _mm256_extracti128_si256::<1>(sum));
                }
                for (i, line) in turn(lines).into_iter().enumerate() {
                    store(&mut out[(x + i) * size + k..], line);
                }
            }
        }
    }

    /// Exchanges lines and columns.
    #[target_feature(enable = "avx2")]
    #[inline]
    fn turn(a: [__m128i; 8]) -> [__m128i; 8] {
        let b: [__m128i; 8] = [
            _mm_unpacklo_epi16(a[0], a[1]),
            _mm_unpackhi_epi16(a[0], a[1]),
            _mm_unpacklo_epi16(a[2], a[3]),
            _mm_unpackhi_epi16(a[2], a[3]),
            _mm_unpacklo_epi16(a[4], a[5]),
            _mm_unpackhi_epi16(a[4], a[5]),
            _mm_unpacklo_epi16(a[6], a[7]),
            _mm_unpackhi_epi16(a[6], a[7]),
        ];
        let c: [__m128i; 8] = [
            _mm_unpacklo_epi32(b[0], b[2]),
            _mm_unpackhi_epi32(b[0], b[2]),
            _mm_unpacklo_epi32(b[1], b[3]),
            _mm_unpackhi_epi32(b[1], b[3]),
            _mm_unpacklo_epi32(b[4], b[6]),
            _mm_unpackhi_epi32(b[4], b[6]),
            _mm_unpacklo_epi32(b[5], b[7]),
            _mm_unpackhi_epi32(b[5], b[7]),
        ];
        [
            _mm_unpacklo_epi64(c[0], c[4]),
            _mm_unpackhi_epi64(c[0], c[4]),
            _mm_unpacklo_epi64(c[1], c[5]),
            _mm_unpackhi_epi64(c[1], c[5]),
            _mm_unpacklo_epi64(c[2], c[6]),
            _mm_unpackhi_epi64(c[2], c[6]),
            _mm_unpacklo_epi64(c[3], c[7]),
            _mm_unpackhi_epi64(c[3], c[7]),
        ]
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::transform::{self as inverse, Coeffs};

    #[test]
    fn is_the_inverse() {
        for bit_depth in [8, 10] {
            for log2 in 2..=5 {
                let size = 1usize << log2;
                let max = (1 << bit_depth) - 1;
                let source: Vec<i16> = (0..size * size).map(|i| ((i * 7919) % (2 * max + 1)) as i16 - max as i16).collect();
                let mut values = [0; 1024];
                values[..size * size].copy_from_slice(&source);
                dct(&mut values, &mut [0; 1024], log2, bit_depth);
                let mut plane = vec![1 << (bit_depth - 1); size * size];
                inverse::dct(&Coeffs { values: &values, log2: log2 as u32, columns: size, rows: size }, &mut [0; 1024], &mut plane, size, bit_depth);
                for (&sample, &source) in plane.iter().zip(&source) {
                    let expected = (source as i32 + (1 << (bit_depth - 1))).clamp(0, max as i32);
                    assert!((sample as i32 - expected).abs() <= max as i32 / 64 + 1, "{bit_depth} {size}: {sample} {expected}");
                }
            }
        }
    }

    #[test]
    fn is_the_same_without_avx2() {
        // Small and large values are calculated in different ways.
        for (log2, largest) in (3..=5).flat_map(|log2| [(log2, 8191), (log2, 32767)]) {
            let size = 1usize << log2;
            let input: [i16; 1024] = std::array::from_fn(|i| (i as i32 * 7919 % (2 * largest + 1) - largest) as i16);
            let mut out = [0; 1024];
            let shift = log2 as u32 + 6;
            pass(&input, &mut out, size, &MATRICES[log2 - 2], shift);
            for i in 0..size * size {
                let (x, k) = (i / size, i % size);
                let sum: i32 = (0..size).map(|n| MATRICES[log2 - 2][k][n] as i32 * input[n * size + x] as i32).sum();
                assert_eq!(out[i], ((sum + (1 << (shift - 1))) >> shift).clamp(-32768, 32767) as i16);
            }
        }
    }

    #[test]
    fn dst_is_the_inverse() {
        let source: [i16; 16] = std::array::from_fn(|i| (i * 7919 % 401) as i16 - 200);
        let mut values = [0; 1024];
        values[..16].copy_from_slice(&source);
        dst(&mut values, 8);
        let mut out: [i16; 16] = values[..16].try_into().unwrap();
        // The coefficients have a precision of 5 bits more than the samples.
        out.iter_mut().for_each(|value| *value = (*value + 16) >> 5 << 5);
        inverse::dst(&mut out, 8);
        for (a, b) in out.iter().zip(source) {
            assert!((a - b).abs() <= 2, "{a} {b}");
        }
    }
}
