//! The filters for the edges of blocks, section 8.8.5 of the specification.

/// Up to how many samples a filter can change
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Size {
    Four,
    Eight,
    Sixteen,
}

impl Size {
    /// Number of samples on each side which are needed
    pub fn reach(self) -> usize {
        if self == Size::Sixteen {
            8
        } else {
            4
        }
    }
}

/// Differences between samples up to which an edge is filtered
#[derive(Clone, Copy)]
pub struct Limits {
    inner: i32,
    edge: i32,
    /// From this difference on only the samples directly at the edge are changed.
    variance: i32,
    flat: i32,
}

impl Limits {
    pub fn new(level: i32, sharpness: i32, bit_depth: u8) -> Self {
        let shift = match sharpness {
            0 => 0,
            1..=4 => 1,
            _ => 2,
        };
        let max = if sharpness > 0 { 9 - sharpness } else { 63 };
        let inner = (level >> shift).min(max).max(1);
        let scale = bit_depth - 8;
        Limits {
            inner: inner << scale,
            edge: (2 * (level + 2) + inner) << scale,
            variance: (level >> 4) << scale,
            flat: 1 << scale,
        }
    }
}

/// One sample of `L` lines, which are filtered in parallel. The compiler turns the loops into vector instructions.
#[derive(Clone, Copy)]
struct Samples<const L: usize>([i16; L]);

/// All bits are set for the lines where a condition is true.
type Mask<const L: usize> = Samples<L>;

impl<const L: usize> Samples<L> {
    #[inline(always)]
    fn all(value: i32) -> Self {
        Samples([value as i16; L])
    }

    #[inline(always)]
    fn zip(self, other: Self, operation: impl Fn(i16, i16) -> i16) -> Self {
        let mut result = [0; L];
        for i in 0..L {
            result[i] = operation(self.0[i], other.0[i]);
        }
        Samples(result)
    }

    #[inline(always)]
    fn add(self, other: Self) -> Self {
        self.zip(other, i16::wrapping_add)
    }

    #[inline(always)]
    fn sub(self, other: Self) -> Self {
        self.zip(other, i16::wrapping_sub)
    }

    #[inline(always)]
    fn min(self, other: Self) -> Self {
        self.zip(other, i16::min)
    }

    #[inline(always)]
    fn max(self, other: Self) -> Self {
        self.zip(other, i16::max)
    }

    #[inline(always)]
    fn and(self, other: Self) -> Self {
        self.zip(other, |a, b| a & b)
    }

    #[inline(always)]
    fn shifted(self, bits: u32) -> Self {
        self.zip(self, |value, _| value >> bits)
    }

    /// The sum of 16 samples needs all bits without a sign.
    #[inline(always)]
    fn shifted_unsigned(self, bits: u32) -> Self {
        self.zip(self, |value, _| (value as u16 >> bits) as i16)
    }

    #[inline(always)]
    fn distance(self, other: Self) -> Self {
        self.max(other).sub(self.min(other))
    }

    #[inline(always)]
    fn is_at_most(self, other: Self) -> Mask<L> {
        self.zip(other, |a, b| -((a <= b) as i16))
    }

    /// Takes the values of `self` where the mask is set.
    #[inline(always)]
    fn or(self, other: Self, mask: Mask<L>) -> Self {
        let chosen = self.and(mask);
        chosen.zip(mask.zip(other, |mask, value| !mask & value), |a, b| a | b)
    }

    #[inline(always)]
    fn count(mask: Mask<L>) -> i32 {
        -mask.0.iter().map(|&line| line as i32).sum::<i32>()
    }
}

/// Filters several lines in parallel, the edge is between `s[7]` and `s[8]`. Returns how many samples on each side of it
/// were changed.
#[inline(always)]
pub fn smooth<const L: usize>(s: &mut [[u16; L]; 16], size: Size, limits: &Limits, max: i32) -> usize {
    let mut line = [Samples::<L>::all(0); 16];
    for (line, samples) in line.iter_mut().zip(&*s) {
        for (to, &sample) in line.0.iter_mut().zip(samples) {
            *to = sample as i16;
        }
    }
    let [.., p3, p2, p1, p0, q0, q1, q2, q3, _, _, _, _] = line;

    let inner = p3.distance(p2).max(p2.distance(p1)).max(q2.distance(q1)).max(q3.distance(q2));
    let first = p1.distance(p0).max(q1.distance(q0));
    let edge = p0.distance(q0);
    let edge = edge.add(edge).add(p1.distance(q1).shifted(1));
    let mask = inner.max(first).is_at_most(Samples::all(limits.inner)).and(edge.is_at_most(Samples::all(limits.edge)));
    if Samples::count(mask) == 0 {
        return 0;
    }

    let limit = Samples::all(limits.flat);
    let flat = match size {
        Size::Four => Samples::all(0),
        _ => {
            let distance = first.max(p2.distance(p0)).max(q2.distance(q0)).max(p3.distance(p0)).max(q3.distance(q0));
            distance.is_at_most(limit).and(mask)
        }
    };
    let flat_count = Samples::count(flat);
    let mut result = line;
    let mut changed = 0;
    if flat_count < L as i32 {
        let filtered = narrow([p1, p0, q0, q1], first.is_at_most(Samples::all(limits.variance)), max);
        for (to, value) in result[6..10].iter_mut().zip(filtered) {
            *to = value.or(*to, mask);
        }
        changed = 2;
    }
    if flat_count > 0 {
        blend(&mut result, &wide::<L, 3, 3>(&line), 5, flat);
        changed = 3;
        if size == Size::Sixteen {
            let mut distance = Samples::all(0);
            for k in 0..4 {
                distance = distance.max(line[k].distance(p0)).max(line[15 - k].distance(q0));
            }
            let flat = distance.is_at_most(limit).and(flat);
            if Samples::count(flat) > 0 {
                blend(&mut result, &wide::<L, 7, 4>(&line), 1, flat);
                changed = 7;
            }
        }
    }
    for (samples, line) in s.iter_mut().zip(result) {
        for (to, sample) in samples.iter_mut().zip(line.0) {
            *to = sample as u16;
        }
    }
    changed
}

#[inline(always)]
fn blend<const L: usize>(to: &mut [Samples<L>; 16], values: &[Samples<L>; 16], start: usize, mask: Mask<L>) {
    for i in start..16 - start {
        to[i] = values[i].or(to[i], mask);
    }
}

/// Changes only two samples on each side.
#[inline(always)]
fn narrow<const L: usize>([p1, p0, q0, q1]: [Samples<L>; 4], is_even: Mask<L>, max: i32) -> [Samples<L>; 4] {
    let middle = Samples::all((max + 1) / 2);
    let (low, high) = (Samples::all(-(max + 1) / 2), Samples::all((max - 1) / 2));
    let clamp = |value: Samples<L>| value.max(low).min(high);
    let [p1, p0, q0, q1] = [p1.sub(middle), p0.sub(middle), q0.sub(middle), q1.sub(middle)];
    let difference = q0.sub(p0);
    let outer = Samples::all(0).or(clamp(p1.sub(q1)), is_even);
    let base = clamp(outer.add(difference).add(difference).add(difference));
    let change_q = clamp(base.add(Samples::all(4))).shifted(3);
    let change_p = clamp(base.add(Samples::all(3))).shifted(3);
    let change = change_q.add(Samples::all(1)).shifted(1).and(is_even);
    let finish = |value: Samples<L>| clamp(value).add(middle);
    [finish(p1.add(change)), finish(p0.add(change_p)), finish(q0.sub(change_q)), finish(q1.sub(change))]
}

/// Average of `2 * N + 1` samples around each one, which counts twice. The last sample on each side is repeated.
/// The sum of the factors is `1 << SHIFT`.
#[inline(always)]
fn wide<const L: usize, const N: usize, const SHIFT: u32>(line: &[Samples<L>; 16]) -> [Samples<L>; 16] {
    let (first, last) = (7 - N, 8 + N);
    let mut sum = Samples::all(1 << (SHIFT - 1));
    for k in 0..=2 * N {
        sum = sum.add(line[(first + 1 + k).saturating_sub(N).max(first)]);
    }
    let mut result = *line;
    for k in first + 1..last {
        result[k] = sum.add(line[k]).shifted_unsigned(SHIFT);
        sum = sum.add(line[(k + N + 1).min(last)]).sub(line[k.saturating_sub(N).max(first)]);
    }
    result
}

/// Swaps the rows and columns of 8x8 samples.
#[cfg(target_arch = "x86_64")]
#[inline(always)]
pub fn transpose(rows: &[[u16; 8]; 8]) -> [[u16; 8]; 8] {
    use std::arch::x86_64::*;
    let mut result = [[0; 8]; 8];
    // SAFETY: SSE2 is part of every processor with 64 bits, and all loads and stores are whole rows of 16 bytes. The
    // compiler moves every sample on its own without this, which makes the loop filter slower by a third.
    unsafe {
        let mut lines = [_mm_setzero_si128(); 8];
        for (line, row) in lines.iter_mut().zip(rows) {
            *line = _mm_loadu_si128(row.as_ptr().cast());
        }
        for _ in 0..3 {
            let [a, b, c, d, e, f, g, h] = lines;
            lines = [
                _mm_unpacklo_epi16(a, e),
                _mm_unpackhi_epi16(a, e),
                _mm_unpacklo_epi16(b, f),
                _mm_unpackhi_epi16(b, f),
                _mm_unpacklo_epi16(c, g),
                _mm_unpackhi_epi16(c, g),
                _mm_unpacklo_epi16(d, h),
                _mm_unpackhi_epi16(d, h),
            ];
        }
        for (row, line) in result.iter_mut().zip(lines) {
            _mm_storeu_si128(row.as_mut_ptr().cast(), line);
        }
    }
    result
}

/// Swaps the rows and columns of 8x8 samples.
#[cfg(not(target_arch = "x86_64"))]
pub fn transpose(rows: &[[u16; 8]; 8]) -> [[u16; 8]; 8] {
    std::array::from_fn(|y| std::array::from_fn(|x| rows[x][y]))
}
