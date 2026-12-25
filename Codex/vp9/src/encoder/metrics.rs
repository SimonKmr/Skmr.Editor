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

/// Creates a function that uses AVX2 if the processor has it. The compiler vectorizes the loops.
macro_rules! vectorized {
    ($(#[$meta:meta])* $name:ident($($arg:ident: $kind:ty),*) -> $result:ty $body:block) => {
        $(#[$meta])*
        pub fn $name($($arg: $kind),*) -> $result {
            #[inline(always)]
            fn portable($($arg: $kind),*) -> $result $body

            #[cfg(target_arch = "x86_64")]
            {
                #[target_feature(enable = "avx2")]
                fn avx2($($arg: $kind),*) -> $result {
                    portable($($arg),*)
                }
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
    let mut sum = 0;
    for i in 0..a.len().min(b.len()) {
        let difference = (a[i] as i16 - b[i] as i16) as i32;
        sum += (difference * difference) as u32;
    }
    sum as u64
}

vectorized! {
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

#[cfg(test)]
mod tests {
    use super::*;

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
