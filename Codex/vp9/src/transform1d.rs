//! Inverse transforms of one row or column, section 8.7.1 of the specification.

use crate::lanes::Lanes;

/// 16384 * cos(n * pi / 64)
const C: [i32; 32] = [
    16384, 16364, 16305, 16207, 16069, 15893, 15679, 15426, 15137, 14811, 14449, 14053, 13623, 13160, 12665, 12140,
    11585, 11003, 10394, 9760, 9102, 8423, 7723, 7005, 6270, 5520, 4756, 3981, 3196, 2404, 1606, 804,
];

/// `a * cos(n) - b * sin(n)` and `a * sin(n) + b * cos(n)`, before rounding
#[inline(always)]
fn rotate_raw<V: Lanes>(a: V, b: V, n: usize) -> (V, V) {
    let (cos, sin) = (C[n], C[32 - n]);
    (a.times(cos).sub(b.times(sin)), a.times(sin).add(b.times(cos)))
}

#[inline(always)]
pub fn rotate<V: Lanes>(a: V, b: V, n: usize) -> (V, V) {
    let (x, y) = rotate_raw(a, b, n);
    (x.round14(), y.round14())
}

/// Like [`rotate`], but the second result is negative. That has to happen before rounding.
#[inline(always)]
fn rotate_flipped<V: Lanes>(a: V, b: V, n: usize) -> (V, V) {
    let (x, y) = rotate_raw(a, b, n);
    (x.round14(), y.negated().round14())
}

/// Difference and sum, scaled by the square root of 1/2
#[inline(always)]
pub fn halve<V: Lanes>(a: V, b: V) -> (V, V) {
    (a.sub(b).times(C[16]).round14(), a.add(b).times(C[16]).round14())
}

/// Combines the results for even and odd inputs, `odd` is for the outputs from the middle to the start.
#[inline(always)]
fn mirror<V: Lanes, const H: usize>(x: &mut [V], even: &[V; H], odd: &[V; H]) {
    for i in 0..H {
        x[i] = even[i].add(odd[H - 1 - i]);
        x[2 * H - 1 - i] = even[i].sub(odd[H - 1 - i]);
    }
}

#[inline(always)]
fn even_inputs<V: Lanes, const H: usize>(x: &[V]) -> [V; H] {
    std::array::from_fn(|i| x[2 * i])
}

#[inline(always)]
pub fn dct<V: Lanes>(x: &mut [V]) {
    match x.len() {
        4 => dct4(x),
        8 => dct8(x),
        16 => dct16(x),
        _ => dct32(x),
    }
}

#[inline(always)]
pub fn adst<V: Lanes>(x: &mut [V]) {
    match x.len() {
        4 => adst4(x),
        8 => adst8(x),
        _ => adst16(x),
    }
}

#[inline(always)]
fn dct4<V: Lanes>(x: &mut [V]) {
    let (e1, e0) = halve(x[0], x[2]);
    let (o0, o1) = rotate(x[1], x[3], 24);
    mirror(x, &[e0, e1], &[o0, o1]);
}

#[inline(always)]
fn dct8<V: Lanes>(x: &mut [V]) {
    let mut even: [V; 4] = even_inputs(x);
    dct4(&mut even);
    let (a4, a7) = rotate(x[1], x[7], 28);
    let (a5, a6) = rotate(x[5], x[3], 12);
    let (b5, b6) = halve(a7.sub(a6), a4.sub(a5));
    mirror(x, &even, &[a4.add(a5), b5, b6, a7.add(a6)]);
}

#[inline(always)]
fn dct16<V: Lanes>(x: &mut [V]) {
    let mut even: [V; 8] = even_inputs(x);
    dct8(&mut even);
    let (a8, a15) = rotate(x[1], x[15], 30);
    let (a9, a14) = rotate(x[9], x[7], 14);
    let (a10, a13) = rotate(x[5], x[11], 22);
    let (a11, a12) = rotate(x[13], x[3], 6);

    let (b8, b9) = (a8.add(a9), a8.sub(a9));
    let (b11, b10) = (a11.add(a10), a11.sub(a10));
    let (b12, b13) = (a12.add(a13), a12.sub(a13));
    let (b15, b14) = (a15.add(a14), a15.sub(a14));

    let (c9, c14) = rotate(b14, b9, 24);
    let (c13, c10) = rotate_flipped(b13, b10, 24);

    let (d10, d13) = halve(c14.sub(c13), c9.sub(c10));
    let (d11, d12) = halve(b15.sub(b12), b8.sub(b11));
    mirror(x, &even, &[b8.add(b11), c9.add(c10), d10, d11, d12, d13, c14.add(c13), b15.add(b12)]);
}

#[inline(always)]
fn dct32<V: Lanes>(x: &mut [V]) {
    let mut even: [V; 16] = even_inputs(x);
    dct16(&mut even);
    let (a16, a31) = rotate(x[1], x[31], 31);
    let (a17, a30) = rotate(x[17], x[15], 15);
    let (a18, a29) = rotate(x[9], x[23], 23);
    let (a19, a28) = rotate(x[25], x[7], 7);
    let (a20, a27) = rotate(x[5], x[27], 27);
    let (a21, a26) = rotate(x[21], x[11], 11);
    let (a22, a25) = rotate(x[13], x[19], 19);
    let (a23, a24) = rotate(x[29], x[3], 3);

    let (b16, b17) = (a16.add(a17), a16.sub(a17));
    let (b19, b18) = (a19.add(a18), a19.sub(a18));
    let (b20, b21) = (a20.add(a21), a20.sub(a21));
    let (b23, b22) = (a23.add(a22), a23.sub(a22));
    let (b24, b25) = (a24.add(a25), a24.sub(a25));
    let (b27, b26) = (a27.add(a26), a27.sub(a26));
    let (b28, b29) = (a28.add(a29), a28.sub(a29));
    let (b31, b30) = (a31.add(a30), a31.sub(a30));

    let (c17, c30) = rotate(b30, b17, 28);
    let (c29, c18) = rotate_flipped(b29, b18, 28);
    let (c21, c26) = rotate(b26, b21, 12);
    let (c25, c22) = rotate_flipped(b25, b22, 12);

    let (d16, d19) = (b16.add(b19), b16.sub(b19));
    let (d17, d18) = (c17.add(c18), c17.sub(c18));
    let (d23, d20) = (b23.add(b20), b23.sub(b20));
    let (d22, d21) = (c22.add(c21), c22.sub(c21));
    let (d24, d27) = (b24.add(b27), b24.sub(b27));
    let (d25, d26) = (c25.add(c26), c25.sub(c26));
    let (d31, d28) = (b31.add(b28), b31.sub(b28));
    let (d30, d29) = (c30.add(c29), c30.sub(c29));

    let (e18, e29) = rotate(d29, d18, 24);
    let (e19, e28) = rotate(d28, d19, 24);
    let (e27, e20) = rotate_flipped(d27, d20, 24);
    let (e26, e21) = rotate_flipped(d26, d21, 24);

    let (f20, f27) = halve(e28.sub(e27), e19.sub(e20));
    let (f21, f26) = halve(e29.sub(e26), e18.sub(e21));
    let (f22, f25) = halve(d30.sub(d25), d17.sub(d22));
    let (f23, f24) = halve(d31.sub(d24), d16.sub(d23));
    let odd = [
        d16.add(d23),
        d17.add(d22),
        e18.add(e21),
        e19.add(e20),
        f20,
        f21,
        f22,
        f23,
        f24,
        f25,
        f26,
        f27,
        e28.add(e27),
        e29.add(e26),
        d30.add(d25),
        d31.add(d24),
    ];
    mirror(x, &even, &odd);
}

#[inline(always)]
fn adst4<V: Lanes>(x: &mut [V]) {
    const S: [i32; 5] = [0, 5283, 9929, 13377, 15212];
    let a = x[0].times(S[1]).add(x[2].times(S[4])).add(x[3].times(S[2]));
    let b = x[0].times(S[2]).sub(x[2].times(S[1])).sub(x[3].times(S[4]));
    let c = x[1].times(S[3]);
    let d = x[0].sub(x[2]).add(x[3]).times(S[3]);
    x[0] = a.add(c).round14();
    x[1] = b.add(c).round14();
    x[2] = d.round14();
    x[3] = a.add(b).sub(c).round14();
}

/// Sums and differences of two rotated pairs, rounded
#[inline(always)]
fn combine<V: Lanes>(a: (V, V), b: (V, V)) -> [V; 4] {
    [a.0.add(b.0).round14(), a.1.add(b.1).round14(), a.0.sub(b.0).round14(), a.1.sub(b.1).round14()]
}

#[inline(always)]
fn butterfly<V: Lanes>(a: (V, V), b: (V, V)) -> [V; 4] {
    [a.0.add(b.0), a.1.add(b.1), a.0.sub(b.0), a.1.sub(b.1)]
}

/// `a * sin(n) + b * cos(n)` and `a * cos(n) - b * sin(n)`
#[inline(always)]
fn swapped<V: Lanes>(a: V, b: V, n: usize) -> (V, V) {
    let (x, y) = rotate_raw(a, b, n);
    (y, x)
}

/// The second half of a stage uses the rotation in the other direction.
#[inline(always)]
fn combine_rotated<V: Lanes>(x: [V; 4], n: usize) -> [V; 4] {
    combine(swapped(x[0], x[1], n), rotate_raw(x[3], x[2], 32 - n))
}

#[inline(always)]
fn adst8<V: Lanes>(x: &mut [V]) {
    let a = swapped(x[7], x[0], 30);
    let b = swapped(x[5], x[2], 22);
    let c = swapped(x[3], x[4], 14);
    let d = swapped(x[1], x[6], 6);
    let [a0, a1, a4, a5] = combine(a, c);
    let [a2, a3, a6, a7] = combine(b, d);

    let [b0, b1, b2, b3] = butterfly((a0, a1), (a2, a3));
    let [b4, b5, b6, b7] = combine_rotated([a4, a5, a6, a7], 24);

    let (c3, c2) = halve(b2, b3);
    let (c7, c6) = halve(b6, b7);
    x[0] = b0;
    x[1] = b4.negated();
    x[2] = c6;
    x[3] = c2.negated();
    x[4] = c3;
    x[5] = c7.negated();
    x[6] = b5;
    x[7] = b1.negated();
}

#[inline(always)]
fn adst16<V: Lanes>(x: &mut [V]) {
    let pair = |i: usize| swapped(x[15 - 2 * i], x[2 * i], 31 - 4 * i);
    let [a0, a1, a8, a9] = combine(pair(0), pair(4));
    let [a2, a3, a10, a11] = combine(pair(1), pair(5));
    let [a4, a5, a12, a13] = combine(pair(2), pair(6));
    let [a6, a7, a14, a15] = combine(pair(3), pair(7));

    let [b0, b1, b4, b5] = butterfly((a0, a1), (a4, a5));
    let [b2, b3, b6, b7] = butterfly((a2, a3), (a6, a7));
    let [b8, b9, b12, b13] = combine_rotated([a8, a9, a12, a13], 28);
    let [b10, b11, b14, b15] = combine_rotated([a10, a11, a14, a15], 12);

    let [c0, c1, c2, c3] = butterfly((b0, b1), (b2, b3));
    let [c4, c5, c6, c7] = combine_rotated([b4, b5, b6, b7], 24);
    let [c8, c9, c10, c11] = butterfly((b8, b9), (b10, b11));
    let [c12, c13, c14, c15] = combine_rotated([b12, b13, b14, b15], 24);

    // The sign is part of the rounding, therefore the factor is negative instead of the result.
    let half = |value: V| value.times(C[16]).round14();
    let minus_half = |value: V| value.times(-C[16]).round14();
    x[0] = c0;
    x[1] = c8.negated();
    x[2] = c12;
    x[3] = c4.negated();
    x[4] = half(c6.add(c7));
    x[5] = minus_half(c14.add(c15));
    x[6] = half(c10.add(c11));
    x[7] = minus_half(c2.add(c3));
    x[8] = half(c2.sub(c3));
    x[9] = half(c11.sub(c10));
    x[10] = half(c14.sub(c15));
    x[11] = half(c7.sub(c6));
    x[12] = c5;
    x[13] = c13.negated();
    x[14] = c9;
    x[15] = c1.negated();
}
