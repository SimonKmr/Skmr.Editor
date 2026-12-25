//! Inverse transforms. All of them clear the coefficients that they used.

use crate::simd::wide;

#[inline(always)]
fn step_4([a, b, c, d]: [i32; 4]) -> [i32; 4] {
    let (e, f) = (a.wrapping_add(c), a.wrapping_sub(c));
    let (g, h) = ((b >> 1).wrapping_sub(d), b.wrapping_add(d >> 1));
    [e.wrapping_add(h), f.wrapping_add(g), f.wrapping_sub(g), e.wrapping_sub(h)]
}

#[inline(always)]
fn step_8(v: [i32; 8]) -> [i32; 8] {
    let add = i32::wrapping_add;
    let sub = i32::wrapping_sub;
    let even = step_4([v[0], v[2], v[4], v[6]]);
    let a = sub(sub(v[5], v[3]), add(v[7], v[7] >> 1));
    let b = sub(add(v[1], v[7]), add(v[3], v[3] >> 1));
    let c = add(sub(v[7], v[1]), add(v[5], v[5] >> 1));
    let d = add(add(v[3], v[5]), add(v[1], v[1] >> 1));
    let odd = [add(a, d >> 2), add(b, c >> 2), sub(b >> 2, c), sub(d, a >> 2)];
    [
        add(even[0], odd[3]),
        add(even[1], odd[2]),
        add(even[2], odd[1]),
        add(even[3], odd[0]),
        sub(even[3], odd[0]),
        sub(even[2], odd[1]),
        sub(even[1], odd[2]),
        sub(even[0], odd[3]),
    ]
}

/// Adds a block of differences to the samples.
pub fn add_4x4(out: &mut [u16], stride: usize, block: &mut [i32], max: i32) {
    let block: &mut [i32; 16] = (&mut block[..16]).try_into().unwrap();
    let mut rows = [[0; 4]; 4];
    for (row, line) in rows.iter_mut().zip(block.chunks_exact(4)) {
        *row = step_4([line[0], line[1], line[2], line[3]]);
    }
    *block = [0; 16];
    let mut result = [[0; 4]; 4];
    for x in 0..4 {
        let column = step_4([rows[0][x], rows[1][x], rows[2][x], rows[3][x]]);
        for y in 0..4 {
            result[y][x] = column[y].wrapping_add(32) >> 6;
        }
    }
    for (out, line) in out.chunks_mut(stride).zip(&result) {
        let out: &mut [u16; 4] = (&mut out[..4]).try_into().unwrap();
        for (out, value) in out.iter_mut().zip(line) {
            *out = (*out as i32).wrapping_add(*value).clamp(0, max) as u16;
        }
    }
}

wide! {
    pub fn add_8x8(out: &mut [u16], stride: usize, block: &mut [i32], max: i32) {
        let block: &mut [i32; 64] = (&mut block[..64]).try_into().unwrap();
        // Lines first. With all columns at once the compiler can use vectors.
        let mut columns = [[0; 8]; 8];
        for x in 0..8 {
            for y in 0..8 {
                columns[x][y] = block[y * 8 + x];
            }
        }
        *block = [0; 64];
        let mut rows = [[0; 8]; 8];
        for y in 0..8 {
            let line = step_8(std::array::from_fn(|x| columns[x][y]));
            for x in 0..8 {
                rows[x][y] = line[x];
            }
        }
        let mut swapped = [[0; 8]; 8];
        for x in 0..8 {
            for y in 0..8 {
                swapped[y][x] = rows[x][y];
            }
        }
        let mut result = [[0; 8]; 8];
        for x in 0..8 {
            let column = step_8(std::array::from_fn(|y| swapped[y][x]));
            for y in 0..8 {
                result[y][x] = column[y].wrapping_add(32) >> 6;
            }
        }
        for (out, line) in out.chunks_mut(stride).zip(&result) {
            let out: &mut [u16; 8] = (&mut out[..8]).try_into().unwrap();
            for (out, value) in out.iter_mut().zip(line) {
                *out = (*out as i32).wrapping_add(*value).clamp(0, max) as u16;
            }
        }
    }
}

/// The same for a block that has only a DC coefficient
pub fn add_dc<const N: usize>(out: &mut [u16], stride: usize, block: &mut [i32], max: i32) {
    let value = block[0].wrapping_add(32) >> 6;
    block[0] = 0;
    for out in out.chunks_mut(stride).take(N) {
        let out: &mut [u16; N] = (&mut out[..N]).try_into().unwrap();
        for out in out {
            *out = (*out as i32).wrapping_add(value).clamp(0, max) as u16;
        }
    }
}

/// How the differences of a lossless block have to be added up
#[derive(Clone, Copy, PartialEq, Eq)]
pub enum Sum {
    No,
    Horizontal,
    Vertical,
}

/// Adds differences without transform, for blocks with a width and height of `size`.
pub fn add_lossless(out: &mut [u16], stride: usize, block: &mut [i32], size: usize, sum: Sum, max: i32) {
    for y in 0..size {
        for x in 0..size {
            let i = y * size + x;
            let before = match sum {
                Sum::Horizontal if x > 0 => block[i - 1],
                Sum::Vertical if y > 0 => block[i - size],
                _ => 0,
            };
            block[i] = block[i].wrapping_add(before);
            let out = &mut out[y * stride + x];
            *out = (*out as i32).wrapping_add(block[i]).clamp(0, max) as u16;
        }
    }
    block[..size * size].fill(0);
}

#[inline]
fn butterfly([a, b, c, d]: [i32; 4]) -> [i32; 4] {
    let (e, f) = (a.wrapping_add(b), a.wrapping_sub(b));
    let (g, h) = (c.wrapping_add(d), c.wrapping_sub(d));
    [e.wrapping_add(g), e.wrapping_sub(g), f.wrapping_sub(h), f.wrapping_add(h)]
}

/// DC coefficients of Intra 16x16. `factor` is the one for the first coefficient, already multiplied for the quantizer.
pub fn luma_dc(block: &mut [i32; 16], factor: i32) {
    for line in block.chunks_exact_mut(4) {
        line.copy_from_slice(&butterfly([line[0], line[1], line[2], line[3]]));
    }
    for x in 0..4 {
        let column = butterfly([block[x], block[x + 4], block[x + 8], block[x + 12]]);
        for y in 0..4 {
            block[y * 4 + x] = column[y].wrapping_mul(factor).wrapping_add(32) >> 6;
        }
    }
}

pub fn chroma_dc_420(block: &mut [i32; 8], factor: i32) {
    let [a, b, c, d, ..] = *block;
    let sum = |b: i32, c: i32, d: i32| a.wrapping_add(b).wrapping_add(c).wrapping_add(d).wrapping_mul(factor) >> 5;
    *block = [sum(b, c, d), sum(b.wrapping_neg(), c, d.wrapping_neg()), sum(b, c.wrapping_neg(), d.wrapping_neg()), sum(b.wrapping_neg(), c.wrapping_neg(), d), 0, 0, 0, 0];
}

/// Here `factor` belongs to a quantizer that is larger by 3.
pub fn chroma_dc_422(block: &mut [i32; 8], factor: i32) {
    let left = butterfly([block[0], block[2], block[4], block[6]]);
    let right = butterfly([block[1], block[3], block[5], block[7]]);
    for y in 0..4 {
        block[y * 2] = left[y].wrapping_add(right[y]).wrapping_mul(factor).wrapping_add(32) >> 6;
        block[y * 2 + 1] = left[y].wrapping_sub(right[y]).wrapping_mul(factor).wrapping_add(32) >> 6;
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn dc_is_the_same_as_everything() {
        for value in [-5000, -100, -31, 0, 31, 32, 700, 9000] {
            let mut expected = [100; 64];
            add_8x8(&mut expected, 8, &mut std::array::from_fn::<i32, 64, _>(|i| if i == 0 { value } else { 0 }), 255);
            let mut out = [100; 64];
            let mut block = [0; 64];
            block[0] = value;
            add_dc::<8>(&mut out, 8, &mut block, 255);
            assert_eq!(out, expected);
            block[0] = value;
            let mut small = [100; 16];
            add_4x4(&mut small, 4, &mut block, 255);
            assert_eq!(small, expected[..16]);
        }
    }
}
