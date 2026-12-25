//! Inverse transforms of blocks, section 8.7.2 of the specification.

use crate::lanes::{Lanes, Narrow, Wide};
use crate::residual::Extent;
use crate::scan::TxType;
use crate::transform1d::{adst, dct};

/// Up to this sum of the coefficients all intermediate results fit into 32 bits.
const MAX_NARROW: u32 = 1 << 15;

/// Adds the transformed coefficients to the samples from column `x` and sets the coefficients to zero.
/// They are stored by columns.
pub fn add(
    rows: &mut [&mut [u16]],
    x: usize,
    coefs: &mut [i32; 1024],
    tx: usize,
    kind: TxType,
    extent: &Extent,
    max: i32,
) {
    if extent.last == 0 && kind == TxType::Dct {
        return add_constant(rows, x, coefs, tx, max);
    }
    if extent.sum >= MAX_NARROW {
        return match tx {
            0 => add_size::<4, 4, Wide<4>>(rows, x, coefs, kind, extent, max),
            1 => add_size::<8, 4, Wide<4>>(rows, x, coefs, kind, extent, max),
            2 => add_size::<16, 4, Wide<4>>(rows, x, coefs, kind, extent, max),
            _ => add_size::<32, 4, Wide<4>>(rows, x, coefs, kind, extent, max),
        };
    }
    #[cfg(target_arch = "x86_64")]
    if is_x86_feature_detected!("avx2") {
        // SAFETY: the processor has AVX2. The compiler uses it for the lanes, which needs only a quarter of the
        // instructions.
        return unsafe { add_avx2(rows, x, coefs, tx, kind, extent, max) };
    }
    add_narrow(rows, x, coefs, tx, kind, extent, max)
}

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2")]
fn add_avx2(
    rows: &mut [&mut [u16]],
    x: usize,
    coefs: &mut [i32; 1024],
    tx: usize,
    kind: TxType,
    extent: &Extent,
    max: i32,
) {
    add_narrow(rows, x, coefs, tx, kind, extent, max)
}

#[inline(always)]
fn add_narrow(
    rows: &mut [&mut [u16]],
    x: usize,
    coefs: &mut [i32; 1024],
    tx: usize,
    kind: TxType,
    extent: &Extent,
    max: i32,
) {
    match tx {
        0 => add_size::<4, 4, Narrow<4>>(rows, x, coefs, kind, extent, max),
        1 => add_size::<8, 8, Narrow<8>>(rows, x, coefs, kind, extent, max),
        2 => add_size::<16, 8, Narrow<8>>(rows, x, coefs, kind, extent, max),
        _ => add_size::<32, 8, Narrow<8>>(rows, x, coefs, kind, extent, max),
    }
}

/// Only the first coefficient, which changes all samples in the same way
fn add_constant(rows: &mut [&mut [u16]], x: usize, coefs: &mut [i32; 1024], tx: usize, max: i32) {
    let scale = |value: i64| (value * 11585 + (1 << 13)) >> 14;
    let shift = (tx + 4).min(6);
    let value = (scale(scale(coefs[0] as i64)) + (1 << (shift - 1))) >> shift;
    coefs[0] = 0;
    for row in rows {
        for sample in &mut row[x..x + (4 << tx)] {
            *sample = (*sample as i32 + value as i32).clamp(0, max) as u16;
        }
    }
}

#[inline(always)]
fn add_size<const N: usize, const L: usize, V: Lanes>(
    rows: &mut [&mut [u16]],
    x: usize,
    coefs: &mut [i32; 1024],
    kind: TxType,
    extent: &Extent,
    max: i32,
) {
    // What is not zero in the coefficients
    let width = extent.last / N + 1;
    let height = (extent.bits % N + 1).next_power_of_two();

    let mut middle = [[0; N]; N];
    for y in (0..height).step_by(L) {
        let mut line = [V::ZERO; N];
        for (value, column) in line.iter_mut().zip(coefs.chunks_exact(N)).take(width) {
            *value = V::load(&column[y..]);
        }
        if matches!(kind, TxType::Dct | TxType::AdstDct) {
            dct(&mut line);
        } else {
            adst(&mut line);
        }
        for (column, value) in middle.iter_mut().zip(line) {
            value.store(&mut column[y..]);
        }
    }
    for column in coefs.chunks_exact_mut(N).take(width) {
        column[..height].fill(0);
    }

    let shift = (N.ilog2() + 2).min(6);
    for start in (0..N).step_by(L) {
        let mut line = [V::ZERO; N];
        for (y, value) in line.iter_mut().enumerate().take(height.max(L)) {
            let mut row = [0; L];
            for (to, column) in row.iter_mut().zip(&middle[start..start + L]) {
                *to = column[y];
            }
            *value = V::load(&row);
        }
        if matches!(kind, TxType::Dct | TxType::DctAdst) {
            dct(&mut line);
        } else {
            adst(&mut line);
        }
        for (row, value) in rows.iter_mut().zip(line) {
            let mut difference = [0; L];
            value.store(&mut difference);
            for (sample, difference) in row[x + start..][..L].iter_mut().zip(difference) {
                let difference = (difference + (1 << (shift - 1))) >> shift;
                *sample = (*sample as i32 + difference).clamp(0, max) as u16;
            }
        }
    }
}

/// The Walsh-Hadamard transform, always for 4x4 samples
pub fn add_lossless(rows: &mut [&mut [u16]], x: usize, coefs: &mut [i32; 1024], max: i32) {
    let transform = |[a, c, d, b]: [i32; 4]| {
        let a = a.wrapping_add(c);
        let d = d.wrapping_sub(b);
        let e = a.wrapping_sub(d) >> 1;
        let b = e.wrapping_sub(b);
        let c = e.wrapping_sub(c);
        [a.wrapping_sub(b), b, c, d.wrapping_add(c)]
    };
    let mut middle = [[0; 4]; 4];
    for (y, row) in middle.iter_mut().enumerate() {
        *row = transform([0, 1, 2, 3].map(|x| coefs[x * 4 + y] >> 2));
    }
    coefs[..16].fill(0);
    for column in 0..4 {
        let values = transform(middle.map(|row| row[column]));
        for (row, value) in rows.iter_mut().zip(values) {
            let sample = &mut row[x + column];
            *sample = (*sample as i32).wrapping_add(value).clamp(0, max) as u16;
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    /// Damaged data can have the largest value in every coefficient.
    #[test]
    fn huge_coefficients() {
        for tx in 0..4 {
            for kind in [TxType::Dct, TxType::AdstDct, TxType::DctAdst, TxType::Adst] {
                for pattern in 0..64 {
                    let count = 16 << (2 * tx);
                    let mut coefs = [0; 1024];
                    for (i, coef) in coefs[..count].iter_mut().enumerate() {
                        *coef = if (i & pattern).count_ones() & 1 == 1 { -(1 << 22) } else { 1 << 22 };
                    }
                    let extent = Extent { count, sum: u32::MAX, last: count - 1, bits: count - 1 };
                    let mut samples = vec![vec![100; 32]; 4 << tx];
                    let mut rows: Vec<_> = samples.iter_mut().map(|row| &mut row[..]).collect();
                    add(&mut rows, 0, &mut coefs, tx, kind, &extent, 255);
                    assert!(coefs == [0; 1024] && samples.iter().flatten().all(|&sample| sample <= 255));
                }
            }
        }
    }
}
