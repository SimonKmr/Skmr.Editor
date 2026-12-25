//! Prediction from the pixels around a block.

use crate::tables::*;

/// The pixels around a block of a whole macroblock
pub struct Edges<const N: usize> {
    pub above: [u8; N],
    pub left: [u8; N],
    pub corner: u8,
    /// Outside of the picture `above` and `left` have constant values, but DC does not use them.
    pub has_above: bool,
    pub has_left: bool,
}

pub fn predict<const N: usize>(mode: u8, edges: &Edges<N>, pixels: &mut [u8], stride: usize) {
    let rows = pixels.chunks_mut(stride).take(N);
    match mode {
        VERTICAL => rows.for_each(|row| row[..N].copy_from_slice(&edges.above)),
        HORIZONTAL => rows.zip(edges.left).for_each(|(row, left)| row[..N].fill(left)),
        TRUE_MOTION => {
            for (row, left) in rows.zip(edges.left) {
                let base = left as i16 - edges.corner as i16;
                for (pixel, above) in row[..N].iter_mut().zip(edges.above) {
                    *pixel = (base + above as i16).clamp(0, 255) as u8;
                }
            }
        }
        _ => {
            let sum = |values: &[u8; N]| values.iter().map(|&v| v as usize).sum::<usize>();
            let value = match (edges.has_above, edges.has_left) {
                (true, true) => (sum(&edges.above) + sum(&edges.left) + N) / (2 * N),
                (true, false) => (sum(&edges.above) + N / 2) / N,
                (false, true) => (sum(&edges.left) + N / 2) / N,
                (false, false) => 128,
            };
            rows.for_each(|row| row[..N].fill(value as u8));
        }
    }
}

/// `edge` goes from the lower left over the corner at index 4 to the upper right.
pub fn predict_block(mode: u8, edge: &[u8; 13], pixels: &mut [u8], stride: usize) {
    let e = |i: usize| edge[i] as u32;
    // Averages around or after an index
    let three = |i: usize| ((e(i - 1) + 2 * e(i) + e(i + 1) + 2) >> 2) as u8;
    let two = |i: usize| ((e(i) + e(i + 1) + 1) >> 1) as u8;
    let mut block = [[0u8; 4]; 4];
    match mode {
        B_DC => {
            let sum: u32 = (0..4).map(|i| e(i) + e(5 + i)).sum();
            block = [[((sum + 4) >> 3) as u8; 4]; 4];
        }
        B_TRUE_MOTION => {
            for (y, row) in block.iter_mut().enumerate() {
                let base = edge[3 - y] as i32 - edge[4] as i32;
                *row = std::array::from_fn(|x| (base + edge[5 + x] as i32).clamp(0, 255) as u8);
            }
        }
        B_VERTICAL => block = [std::array::from_fn(|x| three(5 + x)); 4],
        B_HORIZONTAL => {
            let last = ((e(1) + 3 * e(0) + 2) >> 2) as u8;
            block = [three(3), three(2), three(1), last].map(|value| [value; 4]);
        }
        B_LEFT_DOWN => {
            let last = ((e(11) + 3 * e(12) + 2) >> 2) as u8;
            let line: [u8; 7] = std::array::from_fn(|i| if i < 6 { three(6 + i) } else { last });
            block = std::array::from_fn(|y| std::array::from_fn(|x| line[x + y]));
        }
        B_RIGHT_DOWN => block = std::array::from_fn(|y| std::array::from_fn(|x| three(4 + x - y))),
        B_VERTICAL_RIGHT => {
            block[0] = [two(4), two(5), two(6), two(7)];
            block[1] = [three(4), three(5), three(6), three(7)];
            block[2] = [three(3), two(4), two(5), two(6)];
            block[3] = [three(2), three(4), three(5), three(6)];
        }
        B_VERTICAL_LEFT => {
            block[0] = [two(5), two(6), two(7), two(8)];
            block[1] = [three(6), three(7), three(8), three(9)];
            block[2] = [two(6), two(7), two(8), three(10)];
            block[3] = [three(7), three(8), three(9), three(11)];
        }
        B_HORIZONTAL_DOWN => {
            block[0] = [two(3), three(4), three(5), three(6)];
            block[1] = [two(2), three(3), two(3), three(4)];
            block[2] = [two(1), three(2), two(2), three(3)];
            block[3] = [two(0), three(1), two(1), three(2)];
        }
        _ => {
            let end = edge[0];
            let almost = ((e(1) + 3 * e(0) + 2) >> 2) as u8;
            block[0] = [two(2), three(2), two(1), three(1)];
            block[1] = [two(1), three(1), two(0), almost];
            block[2] = [two(0), almost, end, end];
            block[3] = [end; 4];
        }
    }
    for (row, pixels) in block.iter().zip(pixels.chunks_mut(stride)) {
        pixels[..4].copy_from_slice(row);
    }
}
