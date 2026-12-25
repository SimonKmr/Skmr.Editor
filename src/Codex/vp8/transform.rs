//! From coefficients back to differences of pixels.
//!
//! Correct streams never need more than 16 bits. Others wrap around, in the same way as in the vectorized libvpx.

use std::num::Wrapping;

type Value = Wrapping<i16>;

/// Distributes the coefficients of Y2 as DC to the 16 blocks of Y.
pub fn inverse_walsh(input: &[i16; 16]) -> [i16; 16] {
    let butterfly = |i: [Value; 4]| {
        let (a, b, c, d) = (i[0] + i[3], i[1] + i[2], i[1] - i[2], i[0] - i[3]);
        [a + b, c + d, a - b, d - c]
    };
    let mut rows = [[Wrapping(0); 4]; 4];
    for x in 0..4 {
        let column = butterfly([0, 4, 8, 12].map(|y| Wrapping(input[y + x])));
        for y in 0..4 {
            rows[y][x] = column[y];
        }
    }
    let mut output = [0; 16];
    for (row, output) in rows.iter().zip(output.chunks_exact_mut(4)) {
        for (output, value) in output.iter_mut().zip(butterfly(*row)) {
            *output = (value + Wrapping(3)).0 >> 3;
        }
    }
    output
}

/// 4 values in one direction, with factors for sqrt(2) * sin(pi / 8) and sqrt(2) * cos(pi / 8)
#[inline(always)]
fn transform(i: [Value; 4]) -> [Value; 4] {
    let sin = |value: Value| Wrapping(((value.0 as i32 * 35468) >> 16) as i16);
    let cos = |value: Value| value + Wrapping(((value.0 as i32 * 20091) >> 16) as i16);
    let (a, b) = (i[0] + i[2], i[0] - i[2]);
    let c = sin(i[1]) - cos(i[3]);
    let d = cos(i[1]) + sin(i[3]);
    [a + d, b + c, b - c, a - d]
}

/// Adds a block of 4x4 to the prediction.
pub fn add_block(input: &[i16; 16], pixels: &mut [u8], stride: usize) {
    let mut rows = [[Wrapping(0); 4]; 4];
    for x in 0..4 {
        let column = transform([0, 4, 8, 12].map(|y| Wrapping(input[y + x])));
        for y in 0..4 {
            rows[y][x] = column[y];
        }
    }
    for (row, pixels) in rows.iter().zip(pixels.chunks_mut(stride)) {
        for (pixel, value) in pixels.iter_mut().zip(transform(*row)) {
            *pixel = add(*pixel, value.0);
        }
    }
}

/// The same as `add_block` if there is only the first coefficient.
pub fn add_dc(dc: i16, pixels: &mut [u8], stride: usize) {
    for pixels in pixels.chunks_mut(stride).take(4) {
        for pixel in &mut pixels[..4] {
            *pixel = add(*pixel, dc);
        }
    }
}

#[inline(always)]
fn add(pixel: u8, value: i16) -> u8 {
    (pixel as i16 + (value.wrapping_add(4) >> 3)).clamp(0, 255) as u8
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_dc_is_the_same_as_everything() {
        for dc in [-2000, -37, -4, 0, 3, 4, 5, 800] {
            let mut block = [0; 16];
            block[0] = dc;
            let (mut a, mut b) = ([100u8; 16], [100u8; 16]);
            add_block(&block, &mut a, 4);
            add_dc(dc, &mut b, 4);
            assert_eq!(a, b);
            assert_eq!(inverse_walsh(&block), [((dc as i32 + 3) >> 3) as i16; 16]);
        }
    }
}
