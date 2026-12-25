//! How different two blocks are.

/// A part of a plane, with the distance between its lines
#[derive(Clone, Copy)]
pub struct Source<'a> {
    pub data: &'a [u16],
    pub stride: usize,
}

impl<'a> Source<'a> {
    pub fn new(data: &'a [u16], stride: usize) -> Self {
        Source { data, stride }
    }

    #[inline(always)]
    pub fn line(&self, y: usize, w: usize) -> &'a [u16] {
        &self.data[y * self.stride..][..w]
    }

    pub fn at(&self, x: usize, y: usize) -> Source<'a> {
        Source { data: &self.data[y * self.stride + x..], stride: self.stride }
    }
}

/// Sum of the absolute differences. The width has to be a multiple of 8.
#[inline]
pub fn sad(a: Source, b: Source, w: usize, h: usize) -> u32 {
    #[cfg(target_arch = "x86_64")]
    if std::arch::is_x86_feature_detected!("avx2") {
        // SAFETY: the function only needs AVX2, and it was just checked that the processor has it.
        return unsafe { if w == 8 { avx2::sad_8(a, b, h) } else { avx2::sad(a, b, w, h) } };
    }
    let line = |y: usize| a.line(y, w).iter().zip(b.line(y, w)).map(|(&a, &b)| a.abs_diff(b) as u32).sum::<u32>();
    (0..h).map(line).sum()
}

/// Sum of the squared differences. The width has to be a multiple of 4.
#[inline]
pub fn sse(a: Source, b: Source, w: usize, h: usize) -> u64 {
    #[cfg(target_arch = "x86_64")]
    if w >= 16 && std::arch::is_x86_feature_detected!("avx2") {
        // SAFETY: the function only needs AVX2, and it was just checked that the processor has it.
        return unsafe { avx2::sse(a, b, w, h) };
    }
    let mut sum = 0u64;
    for y in 0..h {
        let line = a.line(y, w).iter().zip(b.line(y, w));
        sum += line.map(|(&a, &b)| (a as i32 - b as i32) * (a as i32 - b as i32)).sum::<i32>() as u64;
    }
    sum
}

/// Sum of the absolute values after a Hadamard transform, which is a good guess for the size of the coefficients.
/// The numbers are about as large as the ones of `sad`. Width and height are 4 or multiples of 8.
pub fn satd(a: Source, b: Source, w: usize, h: usize) -> u32 {
    if w < 8 || h < 8 {
        let blocks = (0..h).step_by(4).flat_map(|y| (0..w).step_by(4).map(move |x| (x, y)));
        return blocks.map(|(x, y)| satd_4(a.at(x, y), b.at(x, y))).sum();
    }
    #[cfg(target_arch = "x86_64")]
    if std::arch::is_x86_feature_detected!("avx2") {
        // SAFETY: the function only needs AVX2, and it was just checked that the processor has it.
        return unsafe { avx2::satd(a, b, w, h) };
    }
    satd_simple(a, b, w, h)
}

/// Two blocks next to each other are rounded together as with AVX2, so that the encoded video is the same on every computer.
fn satd_simple(a: Source, b: Source, w: usize, h: usize) -> u32 {
    let pairs = (0..h).step_by(8).flat_map(|y| (0..w).step_by(16).map(move |x| (x, y)));
    pairs.map(|(x, y)| {
        let sum: u32 = (x..w.min(x + 16)).step_by(8).map(|x| satd_8(a.at(x, y), b.at(x, y))).sum();
        (sum + 2) >> 2
    }).sum()
}

fn satd_4(a: Source, b: Source) -> u32 {
    let mut d = [[0i32; 4]; 4];
    for y in 0..4 {
        let (a, b) = (a.line(y, 4), b.line(y, 4));
        for x in 0..4 {
            d[y][x] = a[x] as i32 - b[x] as i32;
        }
    }
    let turn = |[a, b, c, d]: [i32; 4]| {
        let (e, f, g, h) = (a + b, a - b, c + d, c - d);
        [e + g, f + h, e - g, f - h]
    };
    let d = d.map(turn);
    let mut sum = 0;
    for x in 0..4 {
        sum += turn([d[0][x], d[1][x], d[2][x], d[3][x]]).map(i32::unsigned_abs).iter().sum::<u32>();
    }
    (sum + 1) >> 1
}

/// Not divided yet
fn satd_8(a: Source, b: Source) -> u32 {
    let mut d = [[0i32; 8]; 8];
    for y in 0..8 {
        let (a, b) = (a.line(y, 8), b.line(y, 8));
        for x in 0..8 {
            d[y][x] = a[x] as i32 - b[x] as i32;
        }
    }
    let turn = |mut v: [i32; 8]| {
        for step in [4, 2, 1] {
            for i in (0..8).filter(|i| i & step == 0) {
                (v[i], v[i + step]) = (v[i] + v[i + step], v[i] - v[i + step]);
            }
        }
        v
    };
    let d = d.map(turn);
    let mut sum = 0;
    for x in 0..8 {
        sum += turn(std::array::from_fn(|y| d[y][x])).map(i32::unsigned_abs).iter().sum::<u32>();
    }
    sum
}

#[cfg(target_arch = "x86_64")]
mod avx2 {
    use super::Source;
    use crate::simd::avx2::load;
    use std::arch::x86_64::*;

    #[target_feature(enable = "avx2")]
    #[inline]
    fn sum_32(values: __m256i) -> u32 {
        let sum = _mm_add_epi32(_mm256_castsi256_si128(values), _mm256_extracti128_si256::<1>(values));
        let sum = _mm_add_epi32(sum, _mm_shuffle_epi32::<0b01001110>(sum));
        _mm_cvtsi128_si32(_mm_add_epi32(sum, _mm_shuffle_epi32::<0b10110001>(sum))) as u32
    }

    /// The width has to be a multiple of 16.
    #[target_feature(enable = "avx2")]
    pub fn sad(a: Source, b: Source, w: usize, h: usize) -> u32 {
        let ones = _mm256_set1_epi16(1);
        let mut sum = _mm256_setzero_si256();
        for y in 0..h {
            let (a, b) = (a.line(y, w), b.line(y, w));
            for x in (0..w).step_by(16) {
                let difference = _mm256_abs_epi16(_mm256_sub_epi16(load(&a[x..]), load(&b[x..])));
                sum = _mm256_add_epi32(sum, _mm256_madd_epi16(difference, ones));
            }
        }
        sum_32(sum)
    }

    /// The width has to be a multiple of 16.
    #[target_feature(enable = "avx2")]
    pub fn sse(a: Source, b: Source, w: usize, h: usize) -> u64 {
        let mut total = 0;
        for y in 0..h {
            let (a, b) = (a.line(y, w), b.line(y, w));
            let mut sum = _mm256_setzero_si256();
            for x in (0..w).step_by(16) {
                let difference = _mm256_sub_epi16(load(&a[x..]), load(&b[x..]));
                sum = _mm256_add_epi32(sum, _mm256_madd_epi16(difference, difference));
            }
            total += sum_32(sum) as u64;
        }
        total
    }

    #[target_feature(enable = "avx2")]
    #[inline]
    fn load_8(from: &[u16]) -> __m128i {
        let from: &[u16; 8] = from[..8].try_into().unwrap();
        // SAFETY: the array has the 16 bytes that are read. It does not have to be aligned.
        unsafe { _mm_loadu_si128(from.as_ptr().cast()) }
    }

    /// For blocks with a width of 8 and an even height
    #[target_feature(enable = "avx2")]
    pub fn sad_8(a: Source, b: Source, h: usize) -> u32 {
        let ones = _mm256_set1_epi16(1);
        let mut sum = _mm256_setzero_si256();
        let pair = |source: Source, y: usize| _mm256_set_m128i(load_8(&source.data[(y + 1) * source.stride..]), load_8(&source.data[y * source.stride..]));
        for y in (0..h).step_by(2) {
            let difference = _mm256_abs_epi16(_mm256_sub_epi16(pair(a, y), pair(b, y)));
            sum = _mm256_add_epi32(sum, _mm256_madd_epi16(difference, ones));
        }
        sum_32(sum)
    }

    /// Width and height have to be multiples of 8.
    #[target_feature(enable = "avx2")]
    pub fn satd(a: Source, b: Source, w: usize, h: usize) -> u32 {
        let mut sum = 0;
        for y in (0..h).step_by(8) {
            let mut x = 0;
            while x + 16 <= w {
                let lines = std::array::from_fn(|i| {
                    let place = (y + i) * a.stride + x;
                    let other = (y + i) * b.stride + x;
                    _mm256_sub_epi16(load(&a.data[place..]), load(&b.data[other..]))
                });
                sum += pair(lines);
                x += 16;
            }
            if x < w {
                let lines = std::array::from_fn(|i| {
                    let place = (y + i) * a.stride + x;
                    let other = (y + i) * b.stride + x;
                    _mm256_zextsi128_si256(_mm_sub_epi16(load_8(&a.data[place..]), load_8(&b.data[other..])))
                });
                sum += pair(lines);
            }
        }
        sum
    }

    /// Two blocks of 8x8 next to each other
    #[target_feature(enable = "avx2")]
    #[inline]
    fn pair(mut v: [__m256i; 8]) -> u32 {
        for step in [4, 2, 1] {
            for i in 0..8 {
                if i & step == 0 {
                    (v[i], v[i + step]) = (_mm256_add_epi16(v[i], v[i + step]), _mm256_sub_epi16(v[i], v[i + step]));
                }
            }
        }
        // Exchange lines and columns in both halves
        let a: [__m256i; 8] = [
            _mm256_unpacklo_epi16(v[0], v[1]),
            _mm256_unpackhi_epi16(v[0], v[1]),
            _mm256_unpacklo_epi16(v[2], v[3]),
            _mm256_unpackhi_epi16(v[2], v[3]),
            _mm256_unpacklo_epi16(v[4], v[5]),
            _mm256_unpackhi_epi16(v[4], v[5]),
            _mm256_unpacklo_epi16(v[6], v[7]),
            _mm256_unpackhi_epi16(v[6], v[7]),
        ];
        let b: [__m256i; 8] = [
            _mm256_unpacklo_epi32(a[0], a[2]),
            _mm256_unpackhi_epi32(a[0], a[2]),
            _mm256_unpacklo_epi32(a[1], a[3]),
            _mm256_unpackhi_epi32(a[1], a[3]),
            _mm256_unpacklo_epi32(a[4], a[6]),
            _mm256_unpackhi_epi32(a[4], a[6]),
            _mm256_unpacklo_epi32(a[5], a[7]),
            _mm256_unpackhi_epi32(a[5], a[7]),
        ];
        let mut v: [__m256i; 8] = [
            _mm256_unpacklo_epi64(b[0], b[4]),
            _mm256_unpackhi_epi64(b[0], b[4]),
            _mm256_unpacklo_epi64(b[1], b[5]),
            _mm256_unpackhi_epi64(b[1], b[5]),
            _mm256_unpacklo_epi64(b[2], b[6]),
            _mm256_unpackhi_epi64(b[2], b[6]),
            _mm256_unpacklo_epi64(b[3], b[7]),
            _mm256_unpackhi_epi64(b[3], b[7]),
        ];
        for step in [4, 2] {
            for i in 0..8 {
                if i & step == 0 {
                    (v[i], v[i + step]) = (_mm256_add_epi16(v[i], v[i + step]), _mm256_sub_epi16(v[i], v[i + step]));
                }
            }
        }
        // The last step would not fit into 16 bits, but |a + b| + |a - b| is twice the larger one of |a| and |b|.
        let ones = _mm256_set1_epi16(1);
        let mut sum = _mm256_setzero_si256();
        for i in [0, 2, 4, 6] {
            let largest = _mm256_max_epi16(_mm256_abs_epi16(v[i]), _mm256_abs_epi16(v[i + 1]));
            sum = _mm256_add_epi32(sum, _mm256_madd_epi16(largest, ones));
        }
        (sum_32(sum) + 1) >> 1
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn is_the_same_as_the_definition() {
        let max = 1023;
        let a: Vec<u16> = (0..64 * 64).map(|i| (i * 7919 % 1031) as u16 & max).collect();
        // The second one has the largest differences in one block
        let b: Vec<u16> = (0..64 * 64).map(|i| if i < 640 { max - a[i] } else { (i * 104729 % 1033) as u16 & max }).collect();
        let (a, b) = (Source::new(&a, 64), Source::new(&b, 64));
        for size in [8, 16, 32, 64] {
            let pixels = || (0..size * size).map(|i| (a.data[i / size * 64 + i % size] as i64 - b.data[i / size * 64 + i % size] as i64).unsigned_abs());
            assert_eq!(sad(a, b, size, size) as u64, pixels().sum::<u64>());
            assert_eq!(sse(a, b, size, size), pixels().map(|value| value * value).sum::<u64>());
            assert_eq!(satd(a, b, size, size), satd_simple(a, b, size, size), "{size}");
        }
    }
}
