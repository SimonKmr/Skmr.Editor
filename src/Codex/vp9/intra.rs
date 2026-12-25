//! Prediction from the samples above and on the left, section 8.5.1 of the specification.

use crate::block::*;

/// Which sides of a transform block can be used
#[derive(Clone, Copy)]
pub struct Available {
    pub left: bool,
    pub above: bool,
    pub above_right: bool,
}

/// `last` is the last column and row of the frame, rounded up to 8 samples.
pub fn predict(
    rows: &mut [&mut [u16]],
    (x, y): (usize, usize),
    last: (usize, usize),
    tx: usize,
    mode: u8,
    available: Available,
    bit_depth: u8,
) {
    match tx {
        0 => predict_size::<4>(rows, (x, y), last, mode, available, bit_depth),
        1 => predict_size::<8>(rows, (x, y), last, mode, available, bit_depth),
        2 => predict_size::<16>(rows, (x, y), last, mode, available, bit_depth),
        _ => predict_size::<32>(rows, (x, y), last, mode, available, bit_depth),
    }
}

fn average2(a: u16, b: u16) -> u16 {
    (a + b + 1) >> 1
}

fn average3(a: u16, b: u16, c: u16) -> u16 {
    (a + 2 * b + c + 2) >> 2
}

fn predict_size<const N: usize>(
    rows: &mut [&mut [u16]],
    (x, y): (usize, usize),
    last: (usize, usize),
    mode: u8,
    available: Available,
    bit_depth: u8,
) {
    let base = 1u16 << (bit_depth - 1);
    // The corner, the samples above and those on the right of them
    let mut edge = [base - 1; 65];
    if available.above {
        let row = &rows[y - 1][..];
        let row = &row[..row.len().min(last.0 + 1)];
        let count = if N == 4 && available.above_right { 2 * N } else { N }.min(row.len() - x);
        edge[1..=count].copy_from_slice(&row[x..x + count]);
        let end = edge[count];
        edge[count + 1..=2 * N].fill(end);
        edge[0] = if available.left { row[x - 1] } else { base + 1 };
    }
    let mut left = [base + 1; N];
    if available.left {
        let count = N.min(last.1 + 1 - y);
        for (value, row) in left.iter_mut().zip(&rows[y..y + count]) {
            *value = row[x - 1];
        }
        let end = left[count - 1];
        left[count..].fill(end);
    }
    let above: &[u16; N] = edge[1..=N].try_into().unwrap();
    let mut block = [[0u16; N]; N];
    match mode {
        V => block = [*above; N],
        H => {
            for (row, value) in block.iter_mut().zip(left) {
                *row = [value; N];
            }
        }
        TM => {
            let max = (1 << bit_depth) - 1;
            for (row, value) in block.iter_mut().zip(left) {
                let difference = value as i16 - edge[0] as i16;
                for (to, &above) in row.iter_mut().zip(above) {
                    *to = (above as i16 + difference).clamp(0, max) as u16;
                }
            }
        }
        D45 => {
            for (i, row) in block.iter_mut().enumerate() {
                for (j, to) in row.iter_mut().enumerate() {
                    let k = i + j + 1;
                    *to = if k + 1 < 2 * N { average3(edge[k], edge[k + 1], edge[k + 2]) } else { edge[2 * N] };
                }
            }
        }
        D63 => {
            for (i, row) in block.iter_mut().enumerate() {
                for (j, to) in row.iter_mut().enumerate() {
                    let k = i / 2 + j + 1;
                    *to = match i & 1 {
                        0 => average2(edge[k], edge[k + 1]),
                        _ => average3(edge[k], edge[k + 1], edge[k + 2]),
                    };
                }
            }
        }
        D207 => {
            // In every row the pattern moves by two samples, behind the last row it is constant.
            let at = |i: usize| left[i.min(N - 1)];
            for (i, row) in block.iter_mut().enumerate() {
                for (j, to) in row.iter_mut().enumerate() {
                    let k = i + j / 2;
                    *to = match j & 1 {
                        0 => average2(at(k), at(k + 1)),
                        _ => average3(at(k), at(k + 1), at(k + 2)),
                    };
                }
            }
        }
        D135 | D117 | D153 => {
            // The edge from the bottom of the left side to the end of the upper side, the corner is at N.
            let mut line = [0u16; 65];
            for (i, &value) in left.iter().enumerate() {
                line[N - 1 - i] = value;
            }
            line[N..=2 * N].copy_from_slice(&edge[..=N]);
            let smooth = |i: usize| average3(line[i - 1], line[i], line[i + 1]);
            for (i, row) in block.iter_mut().enumerate() {
                for (j, to) in row.iter_mut().enumerate() {
                    *to = match mode {
                        D135 => smooth(N + j - i),
                        D117 if i / 2 <= j && i & 1 == 0 => average2(line[N + j - i / 2], line[N + j - i / 2 + 1]),
                        D117 if i / 2 <= j => smooth(N + j - i / 2),
                        // The rest of the first column, continued along the diagonal
                        D117 => smooth(N + 1 + 2 * j - i),
                        _ if j / 2 <= i && j & 1 == 0 => average2(line[N - 1 + j / 2 - i], line[N + j / 2 - i]),
                        _ if j / 2 <= i => smooth(N + j / 2 - i),
                        _ => smooth(N - 1 + j - 2 * i),
                    };
                }
            }
        }
        _ => {
            let sum = |values: &[u16; N]| values.iter().map(|&value| value as u32).sum::<u32>();
            let size = N as u32;
            let value = match (available.left, available.above) {
                (true, true) => (sum(&left) + sum(above) + size) / (2 * size),
                (true, false) => (sum(&left) + size / 2) / size,
                (false, true) => (sum(above) + size / 2) / size,
                (false, false) => base as u32,
            };
            block = [[value as u16; N]; N];
        }
    }
    for (row, values) in rows[y..y + N].iter_mut().zip(&block) {
        row[x..x + N].copy_from_slice(values);
    }
}
