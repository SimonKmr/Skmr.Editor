//! From differences of pixels to coefficients, the opposite direction of `crate::transform`.

// The two factors of `crate::transform`, times 4096
const SIN: i32 = 2217;
const COS: i32 = 5352;

/// The result is twice as large as the one of a transform which keeps the length.
#[inline]
pub fn forward(input: &[i16; 16]) -> [i16; 16] {
    let mut rows = [[0i32; 4]; 4];
    for (row, input) in rows.iter_mut().zip(input.chunks_exact(4)) {
        let i = [0, 1, 2, 3].map(|x| input[x] as i32 * 8);
        let (a, b, c, d) = (i[0] + i[3], i[1] + i[2], i[1] - i[2], i[0] - i[3]);
        *row = [a + b, (c * SIN + d * COS + 2048) >> 12, a - b, (d * SIN - c * COS + 2048) >> 12];
    }
    let mut output = [0; 16];
    for x in 0..4 {
        let i = [0, 1, 2, 3].map(|y| rows[y][x]);
        let (a, b, c, d) = (i[0] + i[3], i[1] + i[2], i[1] - i[2], i[0] - i[3]);
        output[x] = ((a + b + 8) >> 4) as i16;
        output[4 + x] = ((c * SIN + d * COS + 32768) >> 16) as i16;
        output[8 + x] = ((a - b + 8) >> 4) as i16;
        output[12 + x] = ((d * SIN - c * COS + 32768) >> 16) as i16;
    }
    output
}

/// One row of up to 4 blocks which are next to each other
type Lanes = [i16; 16];

#[inline(always)]
fn zip(a: &Lanes, b: &Lanes, f: impl Fn(i16, i16) -> i16) -> Lanes {
    let mut output = [0; 16];
    for i in 0..16 {
        output[i] = f(a[i], b[i]);
    }
    output
}

/// Exchanges rows and columns in all of the blocks, in two steps because that is easier to vectorize.
#[inline(always)]
fn transpose(rows: [Lanes; 4]) -> [Lanes; 4] {
    let mut half = [[0; 16]; 4];
    let mut output = [[0; 16]; 4];
    for x in [0, 4, 8, 12] {
        for i in [0, 2] {
            let (a, b) = (&rows[i], &rows[i + 1]);
            half[i][x..x + 4].copy_from_slice(&[a[x], b[x], a[x + 1], b[x + 1]]);
            half[i + 1][x..x + 4].copy_from_slice(&[a[x + 2], b[x + 2], a[x + 3], b[x + 3]]);
        }
    }
    for x in [0, 4, 8, 12] {
        for i in [0, 1] {
            let (a, b) = (&half[i], &half[i + 2]);
            output[i * 2][x..x + 4].copy_from_slice(&[a[x], a[x + 1], b[x], b[x + 1]]);
            output[i * 2 + 1][x..x + 4].copy_from_slice(&[a[x + 2], a[x + 3], b[x + 2], b[x + 3]]);
        }
    }
    output
}

/// One direction of `forward`. The results are shifted by `half` and by `whole` bits, because the factors have 12 bits more.
#[inline(always)]
fn pass(i: [Lanes; 4], half: u32, whole: u32) -> [Lanes; 4] {
    let (a, b) = (zip(&i[0], &i[3], |a, b| a + b), zip(&i[1], &i[2], |a, b| a + b));
    let (c, d) = (zip(&i[1], &i[2], |a, b| a - b), zip(&i[0], &i[3], |a, b| a - b));
    let turn = |a: i16, b: i16| ((a as i32 * SIN + b as i32 * COS + (1 << whole >> 1)) >> whole) as i16;
    let round = |value: i16| (value + (1 << half >> 1)) >> half;
    [
        zip(&a, &b, |a, b| round(a + b)),
        zip(&c, &d, turn),
        zip(&a, &b, |a, b| round(a - b)),
        zip(&d, &c, |d, c| ((d as i32 * SIN - c as i32 * COS + (1 << whole >> 1)) >> whole) as i16),
    ]
}

/// `forward` for the differences between the source and a prediction, for N / 4 blocks next to each other
pub fn forward_row<const N: usize>(source: &[u8], source_stride: usize, prediction: &[u8], stride: usize) -> [[i16; 16]; 4] {
    let mut rows = [[0; 16]; 4];
    for (y, row) in rows.iter_mut().enumerate() {
        let (a, b) = (&source[y * source_stride..][..N], &prediction[y * stride..][..N]);
        for x in 0..N {
            row[x] = (a[x] as i16 - b[x] as i16) * 8;
        }
    }
    let output = pass(transpose(pass(transpose(rows), 0, 12)), 4, 16);
    let mut blocks = [[0; 16]; 4];
    for (i, block) in blocks.iter_mut().enumerate() {
        for (to, from) in block.chunks_exact_mut(4).zip(&output) {
            to.copy_from_slice(&from[i * 4..i * 4 + 4]);
        }
    }
    blocks
}

/// Makes the block Y2 of the DC coefficients of all blocks of Y, it is again scaled by two.
pub fn forward_walsh(input: &[i16; 16]) -> [i16; 16] {
    let butterfly = |i: [i32; 4]| {
        let (a, b, c, d) = (i[0] + i[3], i[1] + i[2], i[1] - i[2], i[0] - i[3]);
        [a + b, c + d, a - b, d - c]
    };
    let mut rows = [[0; 4]; 4];
    for (row, input) in rows.iter_mut().zip(input.chunks_exact(4)) {
        *row = butterfly([0, 1, 2, 3].map(|x| input[x] as i32));
    }
    let mut output = [0; 16];
    for x in 0..4 {
        for (y, value) in butterfly([0, 1, 2, 3].map(|y| rows[y][x])).into_iter().enumerate() {
            output[y * 4 + x] = ((value + (value > 0) as i32) >> 1) as i16;
        }
    }
    output
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::transform::{add_block, inverse_walsh};

    #[test]
    fn inverse_restores_the_block() {
        let mut random = 7u32;
        for _ in 0..1000 {
            let mut next = |range: u32| {
                random = random.wrapping_mul(1664525).wrapping_add(1013904223);
                ((random >> 8) % range) as i16
            };
            let source: [u8; 16] = std::array::from_fn(|_| next(256) as u8);
            let mut pixels: [u8; 16] = std::array::from_fn(|_| next(256) as u8);
            let difference = std::array::from_fn(|i| source[i] as i16 - pixels[i] as i16);
            // The same block at all places
            let wide = |pixels: &[u8; 16]| -> [u8; 64] { std::array::from_fn(|i| pixels[i / 16 * 4 + i % 4]) };
            let coefficients = forward(&difference);
            assert_eq!(forward_row::<16>(&wide(&source), 16, &wide(&pixels), 16), [coefficients; 4]);
            add_block(&coefficients, &mut pixels, 4);
            assert!(source.iter().zip(&pixels).all(|(a, b)| a.abs_diff(*b) <= 1), "{source:?} {pixels:?}");

            let dc: [i16; 16] = std::array::from_fn(|_| next(4000) - 2000);
            let restored = inverse_walsh(&forward_walsh(&dc));
            assert!(dc.iter().zip(&restored).all(|(a, b)| a.abs_diff(*b) <= 1), "{dc:?} {restored:?}");
        }
    }
}
