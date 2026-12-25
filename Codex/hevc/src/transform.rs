//! From the coefficients to the difference of the samples.

/// Upper left part of the matrix for 32x32, the smaller ones are contained in it. Every line is a basis function,
/// the second half follows from the symmetry.
#[rustfmt::skip]
static MATRIX: [[i16; 16]; 32] = [
    [64, 64, 64, 64, 64, 64, 64, 64, 64, 64, 64, 64, 64, 64, 64, 64],
    [90, 90, 88, 85, 82, 78, 73, 67, 61, 54, 46, 38, 31, 22, 13, 4],
    [90, 87, 80, 70, 57, 43, 25, 9, -9, -25, -43, -57, -70, -80, -87, -90],
    [90, 82, 67, 46, 22, -4, -31, -54, -73, -85, -90, -88, -78, -61, -38, -13],
    [89, 75, 50, 18, -18, -50, -75, -89, -89, -75, -50, -18, 18, 50, 75, 89],
    [88, 67, 31, -13, -54, -82, -90, -78, -46, -4, 38, 73, 90, 85, 61, 22],
    [87, 57, 9, -43, -80, -90, -70, -25, 25, 70, 90, 80, 43, -9, -57, -87],
    [85, 46, -13, -67, -90, -73, -22, 38, 82, 88, 54, -4, -61, -90, -78, -31],
    [83, 36, -36, -83, -83, -36, 36, 83, 83, 36, -36, -83, -83, -36, 36, 83],
    [82, 22, -54, -90, -61, 13, 78, 85, 31, -46, -90, -67, 4, 73, 88, 38],
    [80, 9, -70, -87, -25, 57, 90, 43, -43, -90, -57, 25, 87, 70, -9, -80],
    [78, -4, -82, -73, 13, 85, 67, -22, -88, -61, 31, 90, 54, -38, -90, -46],
    [75, -18, -89, -50, 50, 89, 18, -75, -75, 18, 89, 50, -50, -89, -18, 75],
    [73, -31, -90, -22, 78, 67, -38, -90, -13, 82, 61, -46, -88, -4, 85, 54],
    [70, -43, -87, 9, 90, 25, -80, -57, 57, 80, -25, -90, -9, 87, 43, -70],
    [67, -54, -78, 38, 85, -22, -90, 4, 90, 13, -88, -31, 82, 46, -73, -61],
    [64, -64, -64, 64, 64, -64, -64, 64, 64, -64, -64, 64, 64, -64, -64, 64],
    [61, -73, -46, 82, 31, -88, -13, 90, -4, -90, 22, 85, -38, -78, 54, 67],
    [57, -80, -25, 90, -9, -87, 43, 70, -70, -43, 87, 9, -90, 25, 80, -57],
    [54, -85, -4, 88, -46, -61, 82, 13, -90, 38, 67, -78, -22, 90, -31, -73],
    [50, -89, 18, 75, -75, -18, 89, -50, -50, 89, -18, -75, 75, 18, -89, 50],
    [46, -90, 38, 54, -90, 31, 61, -88, 22, 67, -85, 13, 73, -82, 4, 78],
    [43, -90, 57, 25, -87, 70, 9, -80, 80, -9, -70, 87, -25, -57, 90, -43],
    [38, -88, 73, -4, -67, 90, -46, -31, 85, -78, 13, 61, -90, 54, 22, -82],
    [36, -83, 83, -36, -36, 83, -83, 36, 36, -83, 83, -36, -36, 83, -83, 36],
    [31, -78, 90, -61, 4, 54, -88, 82, -38, -22, 73, -90, 67, -13, -46, 85],
    [25, -70, 90, -80, 43, 9, -57, 87, -87, 57, -9, -43, 80, -90, 70, -25],
    [22, -61, 85, -90, 73, -38, -4, 46, -78, 90, -82, 54, -13, -31, 67, -88],
    [18, -50, 75, -89, 89, -75, 50, -18, -18, 50, -75, 89, -89, 75, -50, 18],
    [13, -38, 61, -78, 88, -90, 85, -73, 54, -31, 4, 22, -46, 67, -82, 90],
    [9, -25, 43, -57, 70, -80, 87, -90, 90, -87, 80, -70, 57, -43, 25, -9],
    [4, -13, 22, -31, 38, -46, 54, -61, 67, -73, 78, -82, 85, -88, 90, -90],
];

/// The block is not transformed, only its precision has to be adapted.
pub fn skip(coeffs: &mut [i16], bit_depth: u32) {
    let shift = 20 - bit_depth;
    for value in coeffs {
        *value = ((((*value as i32) << 7) + (1 << (shift - 1))) >> shift) as i16;
    }
}

/// Only the first coefficient is not 0.
pub fn dc(coeffs: &mut [i16], bit_depth: u32) {
    let shift = 20 - bit_depth;
    let first = (64 * coeffs[0] as i32 + 64) >> 7;
    coeffs.fill(((64 * first + (1 << (shift - 1))) >> shift) as i16);
}

/// The transform for the difference to intra prediction in blocks of 4x4
pub fn dst(coeffs: &mut [i16], bit_depth: u32) {
    const M: [[i32; 4]; 4] = [[29, 55, 74, 84], [74, 74, 0, -74], [84, -29, -74, 55], [55, -84, 74, -29]];
    let mut middle = [0i16; 16];
    for x in 0..4 {
        for y in 0..4 {
            let sum: i32 = (0..4).map(|k| M[k][y] * coeffs[k * 4 + x] as i32).sum();
            middle[y * 4 + x] = ((sum + 64) >> 7).clamp(-32768, 32767) as i16;
        }
    }
    let shift = 20 - bit_depth;
    for y in 0..4 {
        for x in 0..4 {
            let sum: i32 = (0..4).map(|k| M[k][x] * middle[y * 4 + k] as i32).sum();
            coeffs[y * 4 + x] = ((sum + (1 << (shift - 1))) >> shift).clamp(-32768, 32767) as i16;
        }
    }
}

/// Only the first `columns` and `rows` have coefficients.
pub fn dct(coeffs: &mut [i16], log2: u32, bit_depth: u32, columns: usize, rows: usize) {
    let mut middle = [0i16; 1024];
    let size = 1 << log2;
    // Both passes write their result transposed, then the same function can be used
    pass(coeffs, &mut middle[..size * size], log2, 7, columns, rows);
    pass(&middle[..size * size], coeffs, log2, 20 - bit_depth, size, columns);
}

/// Transforms the columns of `from` and writes them as lines.
fn pass(from: &[i16], to: &mut [i16], log2: u32, shift: u32, columns: usize, rows: usize) {
    let size = 1usize << log2;
    let step = 32 >> log2;
    let round = 1 << (shift - 1);
    for x in 0..columns {
        let line = &mut to[x * size..][..size];
        for y in 0..size / 2 {
            let (mut even, mut odd) = (0, 0);
            for k in (0..rows).step_by(2) {
                even += MATRIX[k * step][y] as i32 * from[k * size + x] as i32;
                odd += MATRIX[(k + 1) * step][y] as i32 * from[(k + 1) * size + x] as i32;
            }
            line[y] = ((even + odd + round) >> shift).clamp(-32768, 32767) as i16;
            line[size - 1 - y] = ((even - odd + round) >> shift).clamp(-32768, 32767) as i16;
        }
    }
}

/// Adds the difference to the samples.
pub fn add(plane: &mut [u16], stride: usize, difference: &[i16], size: usize, bit_depth: u32) {
    let max = (1 << bit_depth) - 1;
    for (line, difference) in plane.chunks_mut(stride).zip(difference.chunks_exact(size)) {
        for (sample, &difference) in line[..size].iter_mut().zip(difference) {
            *sample = (*sample as i32 + difference as i32).clamp(0, max) as u16;
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn matrix_is_nearly_orthogonal() {
        for a in 0..32 {
            for b in 0..32 {
                let sign = if (a + b) % 2 == 0 { 1 } else { -1 };
                let sum: i32 = (0..16).map(|i| MATRIX[a][i] as i32 * MATRIX[b][i] as i32).sum::<i32>() * (1 + sign);
                let expected = if a == b { 131072 } else { 0 };
                assert!((sum - expected).abs() < 1000, "{a} {b} {sum}");
            }
        }
    }

    #[test]
    fn dc_is_the_same_as_dct() {
        let mut a = [0; 64];
        a[0] = 1234;
        let mut b = a;
        dc(&mut a, 8);
        dct(&mut b, 3, 8, 4, 4);
        assert_eq!(a, b);
    }
}
