//! The filters for the edges of blocks, section 8.8.5 of the specification.

use crate::samples::{Block, Samples};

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

/// Filters several lines in parallel, the edge is between `s[7]` and `s[8]`. Returns how many samples on each side of
/// it were changed.
#[inline(always)]
pub fn smooth<V: Samples>(s: &mut [V; 16], size: Size, limits: &Limits, max: i32) -> usize {
    let line = *s;
    let [.., p3, p2, p1, p0, q0, q1, q2, q3, _, _, _, _] = line;

    let inner = p3.distance(p2).max(p2.distance(p1)).max(q2.distance(q1)).max(q3.distance(q2));
    let first = p1.distance(p0).max(q1.distance(q0));
    let edge = p0.distance(q0);
    let edge = edge.add(edge).add(p1.distance(q1).shifted::<1>());
    let is_filtered = V::all(limits.inner + 1).is_above(inner.max(first)).and(V::all(limits.edge + 1).is_above(edge));
    if !V::has_any(is_filtered) {
        return 0;
    }

    let limit = V::all(limits.flat + 1);
    let mut flat = V::all(0);
    if size != Size::Four {
        let distance = first.max(p2.distance(p0)).max(q2.distance(q0)).max(p3.distance(p0)).max(q3.distance(q0));
        flat = limit.is_above(distance).and(is_filtered);
    }
    let mut changed = 0;
    if !V::has_all(flat) {
        let filtered = narrow([p1, p0, q0, q1], first.is_above(V::all(limits.variance)), max);
        for (i, value) in filtered.into_iter().enumerate() {
            s[6 + i] = value.or(line[6 + i], is_filtered);
        }
        changed = 2;
    }
    if V::has_any(flat) {
        changed = 3;
        let mut is_far_flat = flat;
        if size == Size::Sixteen {
            let mut distance = V::all(0);
            for k in 0..4 {
                distance = distance.max(line[k].distance(p0)).max(line[15 - k].distance(q0));
            }
            is_far_flat = limit.is_above(distance).and(flat);
        }
        if size != Size::Sixteen || !V::has_all(is_far_flat) {
            wide::<V, 3, 3>(s, &line, flat);
        }
        if size == Size::Sixteen && V::has_any(is_far_flat) {
            wide::<V, 7, 4>(s, &line, is_far_flat);
            changed = 7;
        }
    }
    changed
}

/// Changes only two samples on each side.
#[inline(always)]
fn narrow<V: Samples>([p1, p0, q0, q1]: [V; 4], has_variance: V, max: i32) -> [V; 4] {
    let middle = V::all((max + 1) / 2);
    let (low, high) = (V::all(-(max + 1) / 2), V::all((max - 1) / 2));
    let clamp = |value: V| value.max(low).min(high);
    let [p1, p0, q0, q1] = [p1.sub(middle), p0.sub(middle), q0.sub(middle), q1.sub(middle)];
    let difference = q0.sub(p0);
    let outer = clamp(p1.sub(q1)).and(has_variance);
    let base = clamp(outer.add(difference).add(difference).add(difference));
    let change_q = clamp(base.add(V::all(4))).shifted::<3>();
    let change_p = clamp(base.add(V::all(3))).shifted::<3>();
    let change = V::all(0).or(change_q.add(V::all(1)).shifted::<1>(), has_variance);
    let finish = |value: V| clamp(value).add(middle);
    [finish(p1.add(change)), finish(p0.add(change_p)), finish(q0.sub(change_q)), finish(q1.sub(change))]
}

/// Average of `2 * N + 1` samples around each one, which counts twice. The last sample on each side is repeated.
/// The sum of the factors is `1 << SHIFT`.
#[inline(always)]
fn wide<V: Samples, const N: usize, const SHIFT: i32>(s: &mut [V; 16], line: &[V; 16], mask: V) {
    let (first, last) = (7 - N, 8 + N);
    let mut sum = V::all(1 << (SHIFT - 1));
    for k in 0..=2 * N {
        sum = sum.add(line[(first + 1 + k).saturating_sub(N).max(first)]);
    }
    for k in first + 1..last {
        s[k] = sum.add(line[k]).shifted_unsigned::<SHIFT>().or(s[k], mask);
        sum = sum.add(line[(k + N + 1).min(last)]).sub(line[k.saturating_sub(N).max(first)]);
    }
}

/// Swaps the rows and columns of 8x8 samples.
#[cfg(target_arch = "x86_64")]
#[inline(always)]
pub fn transpose(rows: &Block) -> Block {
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
pub fn transpose(rows: &Block) -> Block {
    std::array::from_fn(|y| std::array::from_fn(|x| rows[x][y]))
}

#[cfg(all(test, target_arch = "x86_64"))]
mod tests {
    use super::*;
    use crate::samples::{avx2::*, Portable};

    #[test]
    fn same_result_with_avx2() {
        fn filter<V: Samples>(samples: &[[u16; 16]; 16], size: Size, limits: &Limits, max: i32) -> [[u16; 16]; 16] {
            let mut result = *samples;
            for start in (0..16).step_by(V::LINES) {
                let mut lines = samples.map(|line| V::load(&line[start..]));
                smooth(&mut lines, size, limits, max);
                for (line, to) in lines.into_iter().zip(&mut result) {
                    line.store(&mut to[start..]);
                }
            }
            result
        }

        if !is_x86_feature_detected!("avx2") {
            return;
        }
        let mut random = 1u32;
        let mut next = |end: i32| {
            random = random.wrapping_mul(1664525).wrapping_add(1013904223);
            (random >> 16) as i32 % end
        };
        for round in 0..2000 {
            let bit_depth = [8, 10, 12][round % 3];
            let max = (1 << bit_depth) - 1;
            let limits = Limits::new(next(64), next(8), bit_depth);
            let size = [Size::Four, Size::Eight, Size::Sixteen][round / 3 % 3];
            let (base, noise) = ([next(max), next(max)], 1 + next(6) * next(6));
            let line = |k: usize| std::array::from_fn(|_| (base[k / 8 * (round & 1)] + next(noise)).min(max) as u16);
            let samples: [_; 16] = std::array::from_fn(line);
            let expected = filter::<Portable<8>>(&samples, size, &limits, max);
            assert_eq!(filter::<Portable<16>>(&samples, size, &limits, max), expected);
            assert_eq!(filter::<Half>(&samples, size, &limits, max), expected);
            assert_eq!(filter::<Whole>(&samples, size, &limits, max), expected);
        }
    }

    #[test]
    fn transposed() {
        let rows = std::array::from_fn(|y| std::array::from_fn(|x| (y * 8 + x) as u16));
        let columns = transpose(&rows);
        assert!((0..64).all(|i| columns[i & 7][i >> 3] == i as u16));
    }
}
