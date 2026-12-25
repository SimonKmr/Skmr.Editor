//! From coefficients back to differences of pixels.

/// Distributes the coefficients of Y2 as DC to the 16 blocks of Y.
pub fn inverse_walsh(input: &[i16; 16]) -> [i16; 16] {
    let mut columns = [0i32; 16];
    for x in 0..4 {
        let [i0, i1, i2, i3] = [0, 4, 8, 12].map(|y| input[y + x] as i32);
        let (a, b, c, d) = (i0 + i3, i1 + i2, i1 - i2, i0 - i3);
        columns[x] = a + b;
        columns[4 + x] = c + d;
        columns[8 + x] = a - b;
        columns[12 + x] = d - c;
    }
    let mut output = [0; 16];
    for (row, out) in columns.chunks_exact(4).zip(output.chunks_exact_mut(4)) {
        let (a, b, c, d) = (row[0] + row[3], row[1] + row[2], row[1] - row[2], row[0] - row[3]);
        for (out, value) in out.iter_mut().zip([a + b, c + d, a - b, d - c]) {
            *out = ((value + 3) >> 3) as i16;
        }
    }
    output
}

/// 4 values in one direction, with factors for sqrt(2) * sin(pi / 8) and sqrt(2) * cos(pi / 8)
#[inline(always)]
fn transform(i: [i32; 4]) -> [i32; 4] {
    let sin = |value: i32| (value * 35468) >> 16;
    let cos = |value: i32| value + ((value * 20091) >> 16);
    let (a, b) = (i[0] + i[2], i[0] - i[2]);
    let c = sin(i[1]) - cos(i[3]);
    let d = cos(i[1]) + sin(i[3]);
    [a + d, b + c, b - c, a - d]
}

/// Adds a block of 4x4 to the prediction.
pub fn add_block(input: &[i16; 16], pixels: &mut [u8], stride: usize) {
    let mut columns = [[0i32; 4]; 4];
    for x in 0..4 {
        let column = transform([0, 4, 8, 12].map(|y| input[y + x] as i32));
        for y in 0..4 {
            columns[y][x] = column[y] as i16 as i32;
        }
    }
    for (row, pixels) in columns.iter().zip(pixels.chunks_mut(stride)) {
        for (pixel, value) in pixels.iter_mut().zip(transform(*row)) {
            *pixel = (*pixel as i32 + ((value + 4) >> 3)).clamp(0, 255) as u8;
        }
    }
}

/// The same as `add_block` if there is only the first coefficient.
pub fn add_dc(dc: i16, pixels: &mut [u8], stride: usize) {
    let value = (dc as i32 + 4) >> 3;
    for pixels in pixels.chunks_mut(stride).take(4) {
        for pixel in &mut pixels[..4] {
            *pixel = (*pixel as i32 + value).clamp(0, 255) as u8;
        }
    }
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
