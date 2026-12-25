//! Filters for positions between the samples, and the combination of two predictions. Everything works with at most 10 bits.

use crate::simd::wide;

/// Is added to the sums of the first filter, so that they are never negative. With that all values fit into 16 bits:
/// the smallest one is -10 * 1023, the largest one 42 * 1023.
const BIAS: u16 = 10240;

/// Distance of the lines in temporary blocks
pub const LINE: usize = 16;
pub type Block = [u16; 16 * LINE];

#[inline(always)]
fn filter(a: u16, b: u16, c: u16, d: u16, e: u16, f: u16) -> u16 {
    let middle = c.wrapping_add(d).wrapping_mul(20);
    middle.wrapping_add(a).wrapping_add(f).wrapping_add(BIAS).wrapping_sub(b.wrapping_add(e).wrapping_mul(5))
}

/// Rounds the result of `filter` to a sample.
#[inline(always)]
fn round(sum: u16, max: u16) -> u16 {
    // The bias is still there and has to be removed without going below 0
    (sum.wrapping_add(16) >> 5).max(BIAS / 32).wrapping_sub(BIAS / 32).min(max)
}

wide! {
    pub fn copy<const W: usize>(source: &[u16], stride: usize, out: &mut [u16], out_stride: usize, h: usize) {
        for (out, line) in out.chunks_mut(out_stride).zip(source.chunks(stride)).take(h) {
            out[..W].copy_from_slice(&line[..W]);
        }
    }
}

wide! {
    /// Between two samples in a line. `source` begins 2 samples before the block.
    pub fn horizontal<const W: usize>(source: &[u16], stride: usize, out: &mut [u16], out_stride: usize, h: usize, max: u16) {
        for (out, line) in out.chunks_mut(out_stride).zip(source.chunks(stride)).take(h) {
            let out: &mut [u16; W] = (&mut out[..W]).try_into().unwrap();
            let [a, b, c, d, e, f]: [&[u16; W]; 6] = std::array::from_fn(|i| line[i..i + W].try_into().unwrap());
            for x in 0..W {
                out[x] = round(filter(a[x], b[x], c[x], d[x], e[x], f[x]), max);
            }
        }
    }
}

wide! {
    /// Between two lines. `source` begins 2 lines before the block.
    pub fn vertical<const W: usize>(source: &[u16], stride: usize, out: &mut [u16], out_stride: usize, h: usize, max: u16) {
        for (y, out) in out.chunks_mut(out_stride).take(h).enumerate() {
            let out: &mut [u16; W] = (&mut out[..W]).try_into().unwrap();
            let [a, b, c, d, e, f]: [&[u16; W]; 6] = std::array::from_fn(|i| source[(y + i) * stride..][..W].try_into().unwrap());
            for x in 0..W {
                out[x] = round(filter(a[x], b[x], c[x], d[x], e[x], f[x]), max);
            }
        }
    }
}

wide! {
    /// Between four samples. `source` begins 2 lines and 2 samples before the block.
    pub fn center<const W: usize>(source: &[u16], stride: usize, out: &mut [u16], out_stride: usize, h: usize, max: u16) {
        let mut sums = [[0u16; W]; 21];
        for (sums, line) in sums.iter_mut().zip(source.chunks(stride)).take(h + 5) {
            let [a, b, c, d, e, f]: [&[u16; W]; 6] = std::array::from_fn(|i| line[i..i + W].try_into().unwrap());
            for x in 0..W {
                sums[x] = filter(a[x], b[x], c[x], d[x], e[x], f[x]);
            }
        }
        for (y, out) in out.chunks_mut(out_stride).take(h).enumerate() {
            let out: &mut [u16; W] = (&mut out[..W]).try_into().unwrap();
            let lines: &[[u16; W]; 6] = sums[y..y + 6].try_into().unwrap();
            for x in 0..W {
                let at = |i: usize| lines[i][x] as i32;
                let sum = at(0) + at(5) - 5 * (at(1) + at(4)) + 20 * (at(2) + at(3));
                out[x] = ((sum - 32 * BIAS as i32 + 512) >> 10).clamp(0, max as i32) as u16;
            }
        }
    }
}

wide! {
    /// Average of the block and another one
    pub fn average<const W: usize>(out: &mut [u16], out_stride: usize, other: &[u16], stride: usize, h: usize) {
        for (out, line) in out.chunks_mut(out_stride).zip(other.chunks(stride)).take(h) {
            let out: &mut [u16; W] = (&mut out[..W]).try_into().unwrap();
            let line: &[u16; W] = line[..W].try_into().unwrap();
            for x in 0..W {
                out[x] = (out[x] + line[x] + 1) >> 1;
            }
        }
    }
}

/// Predicts a block at a position in quarters of a sample. `source` begins with the first sample of the block if both parts are 0,
/// otherwise 2 lines and 2 samples before.
pub fn luma<const W: usize>(source: &[u16], stride: usize, out: &mut [u16], out_stride: usize, h: usize, (fx, fy): (usize, usize), max: u16) {
    if (fx, fy) == (0, 0) {
        return copy::<W>(source, stride, out, out_stride, h);
    }
    let first = 2 * stride + 2;
    let mut other: Block = [0; 16 * LINE];
    // The sample or half position on the right or below is closer for the last quarter.
    let (right, below) = (fx / 3, fy / 3 * stride);
    match (fx, fy) {
        (_, 0) => {
            horizontal::<W>(&source[2 * stride..], stride, out, out_stride, h, max);
            if fx != 2 {
                average::<W>(out, out_stride, &source[first + right..], stride, h);
            }
        }
        (0, _) => {
            vertical::<W>(&source[2..], stride, out, out_stride, h, max);
            if fy != 2 {
                average::<W>(out, out_stride, &source[first + below..], stride, h);
            }
        }
        (2, 2) => center::<W>(source, stride, out, out_stride, h, max),
        (2, _) => {
            center::<W>(source, stride, out, out_stride, h, max);
            horizontal::<W>(&source[2 * stride + below..], stride, &mut other, LINE, h, max);
            average::<W>(out, out_stride, &other, LINE, h);
        }
        (_, 2) => {
            center::<W>(source, stride, out, out_stride, h, max);
            vertical::<W>(&source[2 + right..], stride, &mut other, LINE, h, max);
            average::<W>(out, out_stride, &other, LINE, h);
        }
        _ => {
            horizontal::<W>(&source[2 * stride + below..], stride, out, out_stride, h, max);
            vertical::<W>(&source[2 + right..], stride, &mut other, LINE, h, max);
            average::<W>(out, out_stride, &other, LINE, h);
        }
    }
}

wide! {
    /// Position in eighths of a sample. `source` contains one more line and sample than the block.
    pub fn chroma<const W: usize>(source: &[u16], stride: usize, out: &mut [u16], out_stride: usize, h: usize, fraction: (usize, usize)) {
        let (fx, fy) = (fraction.0 as u16, fraction.1 as u16);
        let factors = [(8 - fx) * (8 - fy), fx * (8 - fy), (8 - fx) * fy, fx * fy];
        for (y, out) in out.chunks_mut(out_stride).take(h).enumerate() {
            let out: &mut [u16; W] = (&mut out[..W]).try_into().unwrap();
            let part = |start: usize| -> &[u16; W] { source[start..start + W].try_into().unwrap() };
            let (a, b, c, d) = (part(y * stride), part(y * stride + 1), part((y + 1) * stride), part((y + 1) * stride + 1));
            for x in 0..W {
                // 64 * 1023 + 32 is the largest possible value
                let sum = (a[x] * factors[0]).wrapping_add(b[x] * factors[1]).wrapping_add(c[x] * factors[2]).wrapping_add(d[x] * factors[3]);
                out[x] = sum.wrapping_add(32) >> 6;
            }
        }
    }
}

/// Factors for one or two predictions, and what is added to the result
#[derive(Clone, Copy)]
pub struct Factors {
    pub factors: [i32; 2],
    pub offset: i32,
    /// The sum is divided by 2 to the power of this.
    pub shift: u32,
}

wide! {
    /// Weighted prediction from one picture
    pub fn weight<const W: usize>(out: &mut [u16], out_stride: usize, h: usize, by: Factors, max: u16) {
        let round = 1 << by.shift >> 1;
        for out in out.chunks_mut(out_stride).take(h) {
            for out in &mut out[..W] {
                *out = (((*out as i32 * by.factors[0] + round) >> by.shift) + by.offset).clamp(0, max as i32) as u16;
            }
        }
    }
}

wide! {
    /// Weighted prediction from two pictures
    pub fn weight_two<const W: usize>(out: &mut [u16], out_stride: usize, other: &Block, h: usize, by: Factors, max: u16) {
        let round = 1 << by.shift >> 1;
        for (out, other) in out.chunks_mut(out_stride).zip(other.chunks_exact(LINE)).take(h) {
            for (out, &other) in out[..W].iter_mut().zip(other) {
                let sum = *out as i32 * by.factors[0] + other as i32 * by.factors[1];
                *out = (((sum + round) >> by.shift) + by.offset).clamp(0, max as i32) as u16;
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    /// The formulas of the specification with single samples
    fn simple(source: &[u16], stride: usize, x: usize, y: usize, fx: usize, fy: usize, max: i32) -> i32 {
        const TAPS: [i32; 6] = [1, -5, 20, 20, -5, 1];
        let at = |x: usize, y: usize| source[y * stride + x] as i32;
        let clip = |value: i32| value.clamp(0, max);
        let row = |x: usize, y: usize| (0..6).map(|i| TAPS[i] * at(x + i - 2, y)).sum::<i32>();
        let b = |x: usize, y: usize| clip((row(x, y) + 16) >> 5);
        let h = |x: usize, y: usize| clip(((0..6).map(|i| TAPS[i] * at(x, y + i - 2)).sum::<i32>() + 16) >> 5);
        let j = clip(((0..6).map(|i| TAPS[i] * row(x, y + i - 2)).sum::<i32>() + 512) >> 10);
        let mean = |a: i32, b: i32| (a + b + 1) >> 1;
        match (fx, fy) {
            (0, 0) => at(x, y),
            (0, 1) => mean(at(x, y), h(x, y)),
            (0, 2) => h(x, y),
            (0, 3) => mean(at(x, y + 1), h(x, y)),
            (1, 0) => mean(at(x, y), b(x, y)),
            (2, 0) => b(x, y),
            (3, 0) => mean(at(x + 1, y), b(x, y)),
            (1, 1) => mean(b(x, y), h(x, y)),
            (1, 2) => mean(h(x, y), j),
            (1, 3) => mean(h(x, y), b(x, y + 1)),
            (2, 1) => mean(b(x, y), j),
            (2, 2) => j,
            (2, 3) => mean(j, b(x, y + 1)),
            (3, 1) => mean(b(x, y), h(x + 1, y)),
            (3, 2) => mean(j, h(x + 1, y)),
            _ => mean(h(x + 1, y), b(x, y + 1)),
        }
    }

    fn check<const W: usize>() {
        const STRIDE: usize = 24;
        for (max, kind) in [(255, 0), (1023, 0), (1023, 1), (1023, 2)] {
            // The last kinds have the largest and smallest sums.
            let source: Vec<u16> = (0..STRIDE * 21u16 as usize)
                .map(|i| match kind {
                    0 => (i * 7919 % 1031) as u16 % (max + 1),
                    _ => if (matches!(i % STRIDE % 6, 1 | 4) != matches!(i / STRIDE % 6, 1 | 4)) == (kind == 1) { max } else { 0 },
                })
                .collect();
            for i in 0..16 {
                let (fx, fy) = (i % 4, i / 4);
                let mut out = [0; 16 * LINE];
                let start = if i == 0 { 2 * STRIDE + 2 } else { 0 };
                luma::<W>(&source[start..], STRIDE, &mut out, LINE, 16, (fx, fy), max);
                for y in 0..16 {
                    for x in 0..W {
                        assert_eq!(out[y * LINE + x] as i32, simple(&source, STRIDE, x + 2, y + 2, fx, fy, max as i32), "{W} {max} {kind} {fx} {fy} {x} {y}");
                    }
                }
            }
        }
    }

    #[test]
    fn luma_is_exact() {
        check::<4>();
        check::<8>();
        check::<16>();
    }

    #[test]
    fn chroma_does_not_overflow() {
        let mut out = [0; 16 * LINE];
        for i in 0..64 {
            chroma::<8>(&[1023; 9 * 9], 9, &mut out, LINE, 8, (i % 8, i / 8));
            assert_eq!(out[7 * LINE + 7], 1023);
        }
    }
}
