//! From differences of pixels to coefficients, the opposite direction of `crate::transform`.

/// The result is twice as large as the one of a transform which keeps the length.
#[inline]
pub fn forward(input: &[i16; 16]) -> [i16; 16] {
    // The two factors of `crate::transform`, times 4096
    const SIN: i32 = 2217;
    const COS: i32 = 5352;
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
            add_block(&forward(&difference), &mut pixels, 4);
            assert!(source.iter().zip(&pixels).all(|(a, b)| a.abs_diff(*b) <= 1), "{source:?} {pixels:?}");

            let dc: [i16; 16] = std::array::from_fn(|_| next(4000) - 2000);
            let restored = inverse_walsh(&forward_walsh(&dc));
            assert!(dc.iter().zip(&restored).all(|(a, b)| a.abs_diff(*b) <= 1), "{dc:?} {restored:?}");
        }
    }
}
