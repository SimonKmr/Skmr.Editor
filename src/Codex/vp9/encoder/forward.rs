//! Transforms of differences to coefficients, the opposite of `transform`.
//!
//! The inverse DCT consists of rotations and sums, so this one has the transposed steps in the reverse order.

use crate::lanes::{Lanes, Narrow, Wide};
use crate::scan::TxType;
use crate::transform1d::{adst as inverse_adst, halve, rotate};
use std::sync::LazyLock;

/// Differences of up to 32x32 samples, by rows of 32
pub type Difference = [i32; 1024];

/// The coefficients are stored by columns, like in the decoder.
pub fn transform(from: &Difference, coefs: &mut [i32; 1024], tx: usize, kind: TxType, bit_depth: u8) {
    #[cfg(target_arch = "x86_64")]
    if is_x86_feature_detected!("avx2") {
        // SAFETY: the processor has AVX2. The compiler uses it for the lanes.
        return unsafe { transform_avx2(from, coefs, tx, kind, bit_depth) };
    }
    transform_any(from, coefs, tx, kind, bit_depth)
}

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2")]
fn transform_avx2(from: &Difference, coefs: &mut [i32; 1024], tx: usize, kind: TxType, bit_depth: u8) {
    transform_any(from, coefs, tx, kind, bit_depth)
}

#[inline(always)]
fn transform_any(from: &Difference, coefs: &mut [i32; 1024], tx: usize, kind: TxType, bit_depth: u8) {
    // More than 8 bits need a smaller scale between the two steps, so that nothing overflows.
    let extra = if bit_depth > 8 { 2 } else { 0 };
    match tx {
        0 => transform_size::<4, 4, Narrow<4>>(from, coefs, kind, [2, 0, 0]),
        1 => transform_size::<8, 8, Narrow<8>>(from, coefs, kind, [1, 0, 0]),
        2 => transform_size::<16, 8, Narrow<8>>(from, coefs, kind, [0, extra, extra]),
        _ => transform_size::<32, 8, Narrow<8>>(from, coefs, kind, [0, 2 + extra, extra]),
    }
}

/// `shifts` are applied to the left at the start, to the right in the middle, and to the left at the end.
#[inline(always)]
fn transform_size<const N: usize, const L: usize, V: Lanes>(
    from: &Difference,
    coefs: &mut [i32; 1024],
    kind: TxType,
    shifts: [u32; 3],
) {
    let mut middle = [[0; N]; N];
    for start in (0..N).step_by(L) {
        let mut line = [V::ZERO; N];
        for (value, row) in line.iter_mut().zip(from.chunks_exact(32)) {
            *value = V::load(&row[start..]).times(1 << shifts[0]);
        }
        if matches!(kind, TxType::Dct | TxType::DctAdst) {
            dct(&mut line);
        } else {
            adst(&mut line);
        }
        for (row, value) in middle.iter_mut().zip(line) {
            value.store(&mut row[start..]);
        }
    }
    let round = (1 << shifts[1]) >> 1;
    for start in (0..N).step_by(L) {
        let mut line = [V::ZERO; N];
        for (x, value) in line.iter_mut().enumerate() {
            let mut column = [0; L];
            for (to, row) in column.iter_mut().zip(&middle[start..start + L]) {
                *to = (row[x] + round) >> shifts[1];
            }
            *value = V::load(&column);
        }
        if matches!(kind, TxType::Dct | TxType::AdstDct) {
            dct(&mut line);
        } else {
            adst(&mut line);
        }
        for (column, value) in coefs.chunks_exact_mut(N).zip(line) {
            value.times(1 << shifts[2]).store(&mut column[start..]);
        }
    }
}

type Matrix = [[i32; 16]; 16];

/// The factors for 4, 8 and 16 values, by output and input
static ADST: LazyLock<[Matrix; 3]> = LazyLock::new(|| {
    [4, 8, 16].map(|size| {
        let mut matrix = [[0; 16]; 16];
        for (i, row) in matrix.iter_mut().enumerate().take(size) {
            let mut line = [Wide::<1>::ZERO; 16];
            line[i] = Wide::load(&[1 << 14]);
            inverse_adst(&mut line[..size]);
            for (to, value) in row.iter_mut().zip(line) {
                value.store(std::slice::from_mut(to));
            }
        }
        matrix
    })
});

#[inline(always)]
fn adst<V: Lanes>(x: &mut [V]) {
    let matrix = &ADST[x.len().ilog2() as usize - 2];
    let mut result = [V::ZERO; 16];
    for (result, factors) in result.iter_mut().zip(matrix).take(x.len()) {
        for (value, &factor) in x.iter().zip(factors) {
            *result = result.add(value.times(factor));
        }
    }
    for (x, result) in x.iter_mut().zip(result) {
        *x = result.round14();
    }
}

#[inline(always)]
fn dct<V: Lanes>(x: &mut [V]) {
    match x.len() {
        4 => dct4(x),
        8 => dct8(x),
        16 => dct16(x),
        _ => dct32(x),
    }
}

/// Splits into the parts for the even and the odd coefficients.
#[inline(always)]
fn split<V: Lanes, const H: usize>(x: &[V]) -> ([V; H], [V; H]) {
    let even = std::array::from_fn(|i| x[i].add(x[2 * H - 1 - i]));
    let odd = std::array::from_fn(|i| x[H - 1 - i].sub(x[H + i]));
    (even, odd)
}

#[inline(always)]
fn join<V: Lanes, const H: usize>(x: &mut [V], even: &[V; H], odd: &[V; H]) {
    for i in 0..H {
        x[2 * i] = even[i];
        x[2 * i + 1] = odd[i];
    }
}

/// Sum and difference
#[inline(always)]
fn both<V: Lanes>(a: V, b: V) -> (V, V) {
    (a.add(b), a.sub(b))
}

#[inline(always)]
fn dct4<V: Lanes>(x: &mut [V]) {
    let ([e0, e1], [o0, o1]) = split(x);
    let (y2, y0) = halve(e0, e1);
    let (y3, y1) = rotate(o1, o0, 24);
    join(x, &[y0, y2], &[y1, y3]);
}

#[inline(always)]
fn dct8<V: Lanes>(x: &mut [V]) {
    let (mut even, [o4, b5, b6, o7]) = split::<V, 4>(x);
    dct4(&mut even);
    let (q, p) = halve(b6, b5);
    let (a4, a5) = both(o4, q);
    let (a7, a6) = both(o7, p);
    let (y7, y1) = rotate(a7, a4, 28);
    let (y3, y5) = rotate(a6, a5, 12);
    join(x, &even, &[y1, y3, y5, y7]);
}

#[inline(always)]
fn dct16<V: Lanes>(x: &mut [V]) {
    let (mut even, odd) = split::<V, 8>(x);
    dct8(&mut even);
    let (q, p) = halve(odd[5], odd[2]);
    let (c14, c13) = both(odd[6], p);
    let (c9, c10) = both(odd[1], q);
    let (q, p) = halve(odd[4], odd[3]);
    let (b15, b12) = both(odd[7], p);
    let (b8, b11) = both(odd[0], q);

    let (b9, b14) = rotate(c14, c9, 24);
    let (b10, b13) = rotate(c10.negated(), c13, 24);

    let (a8, a9) = both(b8, b9);
    let (a11, a10) = both(b11, b10);
    let (a12, a13) = both(b12, b13);
    let (a15, a14) = both(b15, b14);

    let (y15, y1) = rotate(a15, a8, 30);
    let (y7, y9) = rotate(a14, a9, 14);
    let (y11, y5) = rotate(a13, a10, 22);
    let (y3, y13) = rotate(a12, a11, 6);
    join(x, &even, &[y1, y3, y5, y7, y9, y11, y13, y15]);
}

#[inline(always)]
fn dct32<V: Lanes>(x: &mut [V]) {
    let (mut even, odd) = split::<V, 16>(x);
    dct16(&mut even);
    let (q, p) = halve(odd[11], odd[4]);
    let (e28, e27) = both(odd[12], p);
    let (e19, e20) = both(odd[3], q);
    let (q, p) = halve(odd[10], odd[5]);
    let (e29, e26) = both(odd[13], p);
    let (e18, e21) = both(odd[2], q);
    let (q, p) = halve(odd[9], odd[6]);
    let (d30, d25) = both(odd[14], p);
    let (d17, d22) = both(odd[1], q);
    let (q, p) = halve(odd[8], odd[7]);
    let (d31, d24) = both(odd[15], p);
    let (d16, d23) = both(odd[0], q);

    let (d18, d29) = rotate(e29, e18, 24);
    let (d19, d28) = rotate(e28, e19, 24);
    let (d20, d27) = rotate(e20.negated(), e27, 24);
    let (d21, d26) = rotate(e21.negated(), e26, 24);

    let (b16, b19) = both(d16, d19);
    let (c17, c18) = both(d17, d18);
    let (b23, b20) = both(d23, d20);
    let (c22, c21) = both(d22, d21);
    let (b24, b27) = both(d24, d27);
    let (c25, c26) = both(d25, d26);
    let (b31, b28) = both(d31, d28);
    let (c30, c29) = both(d30, d29);

    let (b17, b30) = rotate(c30, c17, 28);
    let (b18, b29) = rotate(c18.negated(), c29, 28);
    let (b21, b26) = rotate(c26, c21, 12);
    let (b22, b25) = rotate(c22.negated(), c25, 12);

    let (a16, a17) = both(b16, b17);
    let (a19, a18) = both(b19, b18);
    let (a20, a21) = both(b20, b21);
    let (a23, a22) = both(b23, b22);
    let (a24, a25) = both(b24, b25);
    let (a27, a26) = both(b27, b26);
    let (a28, a29) = both(b28, b29);
    let (a31, a30) = both(b31, b30);

    let (y31, y1) = rotate(a31, a16, 31);
    let (y15, y17) = rotate(a30, a17, 15);
    let (y23, y9) = rotate(a29, a18, 23);
    let (y7, y25) = rotate(a28, a19, 7);
    let (y27, y5) = rotate(a27, a20, 27);
    let (y11, y21) = rotate(a26, a21, 11);
    let (y19, y13) = rotate(a25, a22, 19);
    let (y3, y29) = rotate(a24, a23, 3);
    join(x, &even, &[y1, y3, y5, y7, y9, y11, y13, y15, y17, y19, y21, y23, y25, y27, y29, y31]);
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::residual::Extent;

    #[test]
    fn inverse_restores_differences() {
        let mut random = 1u32;
        let mut next = |end: i32| {
            random = random.wrapping_mul(1664525).wrapping_add(1013904223);
            (random >> 12) as i32 % end
        };
        for bit_depth in [8, 10] {
            let max = (1 << bit_depth) - 1;
            for tx in 0..4 {
                let size = 4 << tx;
                for kind in [TxType::Dct, TxType::AdstDct, TxType::DctAdst, TxType::Adst] {
                    if tx == 3 && kind != TxType::Dct {
                        continue;
                    }
                    for extreme in [false, true] {
                        let mut difference = [0; 1024];
                        let mut rows = vec![vec![0u16; size]; size];
                        let mut expected = rows.clone();
                        for y in 0..size {
                            for x in 0..size {
                                let mut pick = || if extreme { next(2) * max } else { next(max + 1) };
                                let (a, b) = (pick(), pick());
                                rows[y][x] = a as u16;
                                expected[y][x] = b as u16;
                                difference[y * 32 + x] = b - a;
                            }
                        }
                        let mut coefs = [0; 1024];
                        transform(&difference, &mut coefs, tx, kind, bit_depth);
                        if tx == 3 {
                            // The scale of these is different.
                            coefs.iter_mut().for_each(|value| *value = *value / 2 * 2);
                        }
                        let extent = Extent { count: 1, sum: 1 << 20, last: size * size - 1, bits: size * size - 1 };
                        let mut slices: Vec<_> = rows.iter_mut().map(|row| &mut row[..]).collect();
                        crate::transform::add(&mut slices, 0, &mut coefs, tx, kind, &extent, max);
                        for (row, expected) in rows.iter().zip(&expected) {
                            for (a, b) in row.iter().zip(expected) {
                                assert!(
                                    a.abs_diff(*b) <= 2 * tx.max(1) as u16,
                                    "{a} instead of {b}, size {size} {kind:?} {bit_depth}"
                                );
                            }
                        }
                    }
                }
            }
        }
    }
}
