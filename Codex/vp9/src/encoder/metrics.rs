//! Differences between two pictures.
#![allow(clippy::needless_range_loop)]

use super::forward::Difference;

/// Samples of a picture, starting at the upper left corner of a block
#[derive(Clone, Copy)]
pub struct View<'a> {
    pub data: &'a [u16],
    pub stride: usize,
}

impl<'a> View<'a> {
    #[inline(always)]
    fn row(&self, y: usize, width: usize) -> &'a [u16] {
        &self.data[y * self.stride..][..width]
    }

    pub fn at(&self, x: usize, y: usize) -> View<'a> {
        View { data: &self.data[y * self.stride + x..], stride: self.stride }
    }
}

/// Part of the rows of a tile
#[derive(Clone, Copy)]
pub struct Block<'a, 'b> {
    pub rows: &'a [&'b mut [u16]],
    pub x: usize,
}

impl Block<'_, '_> {
    #[inline(always)]
    fn row(&self, y: usize, width: usize) -> &[u16] {
        &self.rows[y][self.x..][..width]
    }
}

/// Creates a function that uses AVX2 if the processor has it: either another function, or the compiler vectorizes the
/// loops.
macro_rules! vectorized {
    ($(#[$meta:meta])* $name:ident($($arg:ident: $kind:ty),*) -> $result:ty $body:block) => {
        vectorized! {
            #[target_feature(enable = "avx2")]
            fn avx2($($arg: $kind),*) -> $result {
                portable($($arg),*)
            }
            $(#[$meta])* $name($($arg: $kind),*) -> $result $body
        }
    };
    ($avx2:item $(#[$meta:meta])* $name:ident($($arg:ident: $kind:ty),*) -> $result:ty $body:block) => {
        $(#[$meta])*
        pub fn $name($($arg: $kind),*) -> $result {
            #[inline(always)]
            fn portable($($arg: $kind),*) -> $result $body

            #[cfg(target_arch = "x86_64")]
            {
                $avx2
                if is_x86_feature_detected!("avx2") {
                    // SAFETY: the processor has AVX2.
                    return unsafe { avx2($($arg),*) };
                }
            }
            portable($($arg),*)
        }
    };
}

// Plain loops, because the closures of iterators are not always compiled for AVX2 too.

#[inline(always)]
fn sad_row(a: &[u16], b: &[u16]) -> u32 {
    let mut sum = 0;
    for i in 0..a.len().min(b.len()) {
        sum += (a[i] as i16 - b[i] as i16).unsigned_abs() as u32;
    }
    sum
}

#[inline(always)]
fn sse_row(a: &[u16], b: &[u16]) -> u64 {
    let mut all = 0;
    // The sum of 1024 values with 10 bits fits in 32 bits.
    for (a, b) in a.chunks(1024).zip(b.chunks(1024)) {
        let mut sum = 0;
        for i in 0..a.len().min(b.len()) {
            let difference = (a[i] as i16 - b[i] as i16) as i32;
            sum += (difference * difference) as u32;
        }
        all += sum as u64;
    }
    all
}

vectorized! {
    use avx2::sad as avx2;
    /// Sum of absolute differences
    sad(a: View, b: View, width: usize, height: usize) -> u32 {
        let mut sum = 0;
        for y in 0..height {
            sum += sad_row(a.row(y, width), b.row(y, width));
        }
        sum
    }
}

vectorized! {
    /// Sum of squared differences
    sse_views(a: View, b: View, width: usize, height: usize) -> u64 {
        let mut sum = 0;
        for y in 0..height {
            sum += sse_row(a.row(y, width), b.row(y, width));
        }
        sum
    }
}

vectorized! {
    use avx2::sse as avx2;
    /// Sum of squared differences
    sse(a: View, b: Block, width: usize, height: usize) -> u64 {
        let mut sum = 0;
        for y in 0..height {
            sum += sse_row(a.row(y, width), b.row(y, width));
        }
        sum
    }
}

/// Sum of the absolute coefficients of a Hadamard transform with N x N samples, but only of one half: the last step
/// calculates |a + b| + |a - b|, which is twice the maximum of both. Without this step everything fits in 16 bits.
#[inline(always)]
fn hadamard<const N: usize>(mut m: [[i16; N]; N]) -> u32 {
    let mut distance = N / 2;
    while distance > 0 {
        for start in (0..N).step_by(2 * distance) {
            for i in start..start + distance {
                for x in 0..N {
                    let (a, b) = (m[i][x], m[i + distance][x]);
                    m[i][x] = a + b;
                    m[i + distance][x] = a - b;
                }
            }
        }
        distance /= 2;
    }
    let mut t = [[0; N]; N];
    for y in 0..N {
        for x in 0..N {
            t[x][y] = m[y][x];
        }
    }
    distance = N / 2;
    while distance > 1 {
        for start in (0..N).step_by(2 * distance) {
            for i in start..start + distance {
                for x in 0..N {
                    let (a, b) = (t[i][x], t[i + distance][x]);
                    t[i][x] = a + b;
                    t[i + distance][x] = a - b;
                }
            }
        }
        distance /= 2;
    }
    let mut sum = 0;
    for i in (0..N).step_by(2) {
        for x in 0..N {
            sum += t[i][x].abs().max(t[i + 1][x].abs()) as u32;
        }
    }
    sum
}

#[inline(always)]
fn hadamard_block<const N: usize>(a: View, b: Block, x: usize, y: usize) -> u32 {
    let mut m = [[0; N]; N];
    for (i, row) in m.iter_mut().enumerate() {
        let a: &[u16; N] = a.row(y + i, x + N)[x..].try_into().unwrap();
        let b: &[u16; N] = b.row(y + i, x + N)[x..].try_into().unwrap();
        for x in 0..N {
            row[x] = a[x] as i16 - b[x] as i16;
        }
    }
    hadamard(m)
}

vectorized! {
    use avx2::satd as avx2;
    /// Sum of the absolute differences after a Hadamard transform, which is closer to the number of bits.
    /// The scale is that of an orthonormal transform.
    satd(a: View, b: Block, width: usize, height: usize) -> u32 {
        let mut sum = 0;
        if width % 8 == 0 && height % 8 == 0 {
            for y in (0..height).step_by(8) {
                for x in (0..width).step_by(8) {
                    sum += hadamard_block::<8>(a, b, x, y);
                }
            }
            sum.div_ceil(4)
        } else {
            for y in (0..height).step_by(4) {
                for x in (0..width).step_by(4) {
                    sum += hadamard_block::<4>(a, b, x, y);
                }
            }
            sum.div_ceil(2)
        }
    }
}

vectorized! {
    /// Returns the squared sum and stores `a - b` for a block of `size` x `size` samples, with zeros outside of the visible part.
    subtract(a: View, b: Block, size: usize, visible: (usize, usize), to: &mut Difference) -> u64 {
        let mut sum = 0;
        for (y, to) in to.chunks_exact_mut(32).enumerate().take(size) {
            if y >= visible.1 {
                to[..size].fill(0);
                continue;
            }
            let (a, b, to_visible) = (a.row(y, visible.0), b.row(y, visible.0), &mut to[..visible.0]);
            for i in 0..visible.0 {
                to_visible[i] = a[i] as i32 - b[i] as i32;
            }
            sum += sse_row(a, b);
            to[visible.0..size].fill(0);
        }
        sum
    }
}

/// The compiler finds only much slower versions of these.
#[cfg(target_arch = "x86_64")]
mod avx2 {
    use super::{hadamard_block, Block, View};
    use std::arch::x86_64::*;

    /// The first `N` samples, with zeros behind them
    #[inline]
    #[target_feature(enable = "avx2")]
    fn load<const N: usize>(row: &[u16]) -> __m256i {
        let row: &[u16; N] = row[..N].try_into().unwrap();
        // SAFETY: the row has the 16, 8 or 4 samples that are read.
        unsafe {
            match N {
                16 => _mm256_loadu_si256(row.as_ptr().cast()),
                8 => _mm256_zextsi128_si256(_mm_loadu_si128(row.as_ptr().cast())),
                4 => _mm256_zextsi128_si256(_mm_loadl_epi64(row.as_ptr().cast())),
                _ => unreachable!(),
            }
        }
    }

    #[inline]
    #[target_feature(enable = "avx2")]
    fn sum(values: __m256i) -> u64 {
        let zero = _mm256_setzero_si256();
        let wide = _mm256_add_epi64(_mm256_unpacklo_epi32(values, zero), _mm256_unpackhi_epi32(values, zero));
        let half = _mm_add_epi64(_mm256_castsi256_si128(wide), _mm256_extracti128_si256::<1>(wide));
        (_mm_cvtsi128_si64(half) + _mm_extract_epi64::<1>(half)) as u64
    }

    /// The width has to be a multiple of `N`.
    #[inline]
    #[target_feature(enable = "avx2")]
    fn sad_size<const N: usize>(a: View, b: View, width: usize, height: usize) -> u32 {
        let ones = _mm256_set1_epi16(1);
        let mut all = _mm256_setzero_si256();
        for y in 0..height {
            let (a, b) = (a.row(y, width), b.row(y, width));
            for (a, b) in a.chunks_exact(N).zip(b.chunks_exact(N)) {
                let difference = _mm256_abs_epi16(_mm256_sub_epi16(load::<N>(a), load::<N>(b)));
                all = _mm256_add_epi32(all, _mm256_madd_epi16(difference, ones));
            }
        }
        sum(all) as u32
    }

    #[target_feature(enable = "avx2")]
    pub fn sad(a: View, b: View, width: usize, height: usize) -> u32 {
        match width {
            _ if width % 16 == 0 => sad_size::<16>(a, b, width, height),
            _ if width % 8 == 0 => sad_size::<8>(a, b, width, height),
            _ => sad_size::<4>(a, b, width, height),
        }
    }

    /// The size is the one of a block, so the sum of a vector fits in 32 bits.
    #[inline]
    #[target_feature(enable = "avx2")]
    fn sse_size<const N: usize>(a: View, b: Block, width: usize, height: usize) -> u64 {
        let mut all = _mm256_setzero_si256();
        for y in 0..height {
            let (a, b) = (a.row(y, width), b.row(y, width));
            for (a, b) in a.chunks_exact(N).zip(b.chunks_exact(N)) {
                let difference = _mm256_sub_epi16(load::<N>(a), load::<N>(b));
                all = _mm256_add_epi32(all, _mm256_madd_epi16(difference, difference));
            }
        }
        sum(all)
    }

    #[target_feature(enable = "avx2")]
    pub fn sse(a: View, b: Block, width: usize, height: usize) -> u64 {
        match width {
            _ if width % 16 == 0 => sse_size::<16>(a, b, width, height),
            _ if width % 8 == 0 => sse_size::<8>(a, b, width, height),
            _ => sse_size::<4>(a, b, width, height),
        }
    }

    /// Without the last step, see [`super::hadamard`]
    #[inline]
    #[target_feature(enable = "avx2")]
    fn steps(m: &mut [__m256i; 8], distances: &[usize]) {
        for distance in distances {
            for i in (0..8).filter(|i| i & distance == 0) {
                let (a, b) = (m[i], m[i + distance]);
                m[i] = _mm256_add_epi16(a, b);
                m[i + distance] = _mm256_sub_epi16(a, b);
            }
        }
    }

    /// Two transforms at once if `N` is 16, else the second one is empty.
    #[inline]
    #[target_feature(enable = "avx2")]
    fn hadamard_8<const N: usize>(a: View, b: Block, x: usize, y: usize) -> __m256i {
        let mut m = [_mm256_setzero_si256(); 8];
        for (i, row) in m.iter_mut().enumerate() {
            let (a, b) = (&a.row(y + i, x + N)[x..], &b.row(y + i, x + N)[x..]);
            *row = _mm256_sub_epi16(load::<N>(a), load::<N>(b));
        }
        steps(&mut m, &[4, 2, 1]);
        // Both halves are transposed.
        let mut t = [_mm256_setzero_si256(); 8];
        for i in 0..4 {
            t[2 * i] = _mm256_unpacklo_epi16(m[2 * i], m[2 * i + 1]);
            t[2 * i + 1] = _mm256_unpackhi_epi16(m[2 * i], m[2 * i + 1]);
        }
        for i in 0..2 {
            let part = 4 * i;
            for j in 0..2 {
                m[part + 2 * j] = _mm256_unpacklo_epi32(t[part + j], t[part + j + 2]);
                m[part + 2 * j + 1] = _mm256_unpackhi_epi32(t[part + j], t[part + j + 2]);
            }
        }
        for i in 0..4 {
            t[2 * i] = _mm256_unpacklo_epi64(m[i], m[i + 4]);
            t[2 * i + 1] = _mm256_unpackhi_epi64(m[i], m[i + 4]);
        }
        steps(&mut t, &[4, 2]);
        let ones = _mm256_set1_epi16(1);
        let mut all = _mm256_setzero_si256();
        for pair in t.chunks_exact(2) {
            let larger = _mm256_max_epi16(_mm256_abs_epi16(pair[0]), _mm256_abs_epi16(pair[1]));
            all = _mm256_add_epi32(all, _mm256_madd_epi16(larger, ones));
        }
        all
    }

    #[target_feature(enable = "avx2")]
    pub fn satd(a: View, b: Block, width: usize, height: usize) -> u32 {
        if width % 8 != 0 || height % 8 != 0 {
            let positions = (0..height).step_by(4).flat_map(|y| (0..width).step_by(4).map(move |x| (x, y)));
            return positions.map(|(x, y)| hadamard_block::<4>(a, b, x, y)).sum::<u32>().div_ceil(2);
        }
        let mut all = _mm256_setzero_si256();
        for y in (0..height).step_by(8) {
            let mut x = 0;
            while x + 16 <= width {
                all = _mm256_add_epi32(all, hadamard_8::<16>(a, b, x, y));
                x += 16;
            }
            if x < width {
                all = _mm256_add_epi32(all, hadamard_8::<8>(a, b, x, y));
            }
        }
        (sum(all) as u32).div_ceil(4)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[cfg(target_arch = "x86_64")]
    #[test]
    fn same_results_with_avx2() {
        if !is_x86_feature_detected!("avx2") {
            return;
        }
        let mut random = 1u32;
        let mut next = || {
            random = random.wrapping_mul(1664525).wrapping_add(1013904223);
            (random >> 20) as u16 & 1023
        };
        let a: Vec<_> = (0..64 * 64).map(|_| next()).collect();
        let mut b: Vec<_> = (0..64 * 64).map(|_| next()).collect();
        let copy = b.clone();
        let rows: Vec<_> = b.chunks_exact_mut(64).collect();
        let (a, b, c) = (View { data: &a, stride: 64 }, Block { rows: &rows, x: 0 }, View { data: &copy, stride: 64 });
        for (width, height) in [(4, 8), (8, 4), (8, 8), (16, 8), (24, 16), (64, 64)] {
            let mut expected = (0, 0, 0);
            for y in 0..height {
                expected.0 += sad_row(a.row(y, width), c.row(y, width));
                expected.1 += sse_row(a.row(y, width), b.row(y, width));
            }
            let size = if height % 8 == 0 && width % 8 == 0 { 8 } else { 4 };
            for (x, y) in (0..height).step_by(size).flat_map(|y| (0..width).step_by(size).map(move |x| (x, y))) {
                expected.2 += if size == 8 { hadamard_block::<8>(a, b, x, y) } else { hadamard_block::<4>(a, b, x, y) };
            }
            let satd = satd(a, b, width, height);
            expected.2 = expected.2.div_ceil(size as u32 / 2);
            assert_eq!((sad(a, c, width, height), sse(a, b, width, height), satd), expected, "{width}x{height}");
        }
    }

    #[test]
    fn simple_differences() {
        let a = vec![7; 64 * 64];
        let mut b = vec![5; 64 * 64];
        b[0] = 9;
        let view = View { data: &a, stride: 64 };
        let rows: Vec<_> = b.chunks_exact_mut(64).collect();
        let block = Block { rows: &rows, x: 0 };
        assert_eq!(sse(view, block, 64, 64), 4 * 64 * 64);
        // A constant difference has only one coefficient for each 8x8 or 4x4 samples.
        assert_eq!(satd(view, Block { rows: &rows, x: 8 }, 32, 16), 8 * 2 * 8);
        assert_eq!(satd(view, Block { rows: &rows, x: 8 }, 4, 8), 2 * 2 * 4);
        let mut difference = [1; 1024];
        subtract(view, block, 8, (8, 4), &mut difference);
        assert_eq!((difference[0], difference[1], difference[7 + 3 * 32], difference[4 * 32]), (-2, 2, 2, 0));
        drop(rows);
        assert_eq!(sad(view, View { data: &b, stride: 64 }, 64, 64), 2 * 64 * 64);
    }
}
