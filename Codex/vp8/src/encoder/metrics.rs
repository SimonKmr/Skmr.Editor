//! How different two blocks are.

#[inline(always)]
pub fn difference<const N: usize>(a: &[u8; N], b: &[u8; N]) -> u32 {
    a.iter().zip(b).map(|(a, b)| a.abs_diff(*b) as u32).sum()
}

/// Sum of the absolute differences of a square of N pixels
#[inline]
pub fn sad<const N: usize>(a: &[u8], a_stride: usize, b: &[u8], b_stride: usize) -> u32 {
    // Faster than `chunks`, which divides by the stride
    if N < 16 {
        // Only for 16 pixels and more one instruction is used
        let gather = |pixels: &[u8], stride: usize| {
            let mut block = [0; 64];
            for y in 0..N {
                block[y * N..][..N].copy_from_slice(&pixels[y * stride..][..N]);
            }
            block
        };
        return difference(&gather(a, a_stride), &gather(b, b_stride));
    }
    let row = |pixels: &[u8], start: usize| -> [u8; N] { *pixels[start..].first_chunk().expect("N pixels") };
    (0..N).map(|y| difference(&row(a, y * a_stride), &row(b, y * b_stride))).sum()
}

/// Sum of the absolute values after a Hadamard transform of all blocks of 4x4.
/// That says more about the size of the coefficients than `sad`, and is about as large.
#[inline]
pub fn satd<const N: usize>(a: &[u8], a_stride: usize, b: &[u8], b_stride: usize) -> u32 {
    let mut sum = 0;
    for (a, b) in a.chunks(a_stride * 4).zip(b.chunks(b_stride * 4)).take(N / 4) {
        // One array for every column of the blocks, with all rows of all blocks after each other
        let mut d = [[0i16; 16]; 4];
        for (y, (a, b)) in a.chunks(a_stride).zip(b.chunks(b_stride)).enumerate() {
            for (block, (a, b)) in a[..N].chunks_exact(4).zip(b[..N].chunks_exact(4)).enumerate() {
                for x in 0..4 {
                    d[x][y * 4 + block] = a[x] as i16 - b[x] as i16;
                }
            }
        }
        let mut h = [[0i16; 16]; 4];
        for i in 0..16 {
            let (a, b, c, e) = (d[0][i] + d[1][i], d[0][i] - d[1][i], d[2][i] + d[3][i], d[2][i] - d[3][i]);
            (h[0][i], h[1][i], h[2][i], h[3][i]) = (a + c, a - c, b + e, b - e);
        }
        for h in &h {
            for i in 0..4 {
                let (a, b, c, e) = (h[i] + h[4 + i], h[i] - h[4 + i], h[8 + i] + h[12 + i], h[8 + i] - h[12 + i]);
                sum += ((a + c).unsigned_abs() + (a - c).unsigned_abs()) as u32 + ((b + e).unsigned_abs() + (b - e).unsigned_abs()) as u32;
            }
        }
    }
    sum / 2
}

/// Sum of the squared differences of a square of N pixels
#[inline]
pub fn sse<const N: usize>(a: &[u8], a_stride: usize, b: &[u8], b_stride: usize) -> u32 {
    let mut sum = 0;
    for (a, b) in a.chunks(a_stride).zip(b.chunks(b_stride)).take(N) {
        sum += sse_row(&a[..N], &b[..N]);
    }
    sum
}

/// Only for one row, more than 60000 pixels could be too much for the sum.
#[inline]
pub fn sse_row(a: &[u8], b: &[u8]) -> u32 {
    a.iter().zip(b).map(|(&a, &b)| (a as i16 - b as i16) as i32).map(|d| (d * d) as u32).sum()
}
