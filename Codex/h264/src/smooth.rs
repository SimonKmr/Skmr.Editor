//! The filters of the deblocking. They work on both sides of an edge, for several lines at once.

use crate::simd::wide;

/// How strong an edge is filtered
#[derive(Clone, Copy)]
pub struct Limits {
    pub alpha: i16,
    pub beta: i16,
    /// Largest value of a sample
    pub max: i16,
}

/// The samples of `N` lines, from the last one of the eight on one side to the last one on the other
type Lines<const N: usize> = [[i16; N]; 8];

#[inline(always)]
fn load<const N: usize>(plane: &[u16], pos: usize, across: usize, along: usize, reach: usize) -> Lines<N> {
    let mut lines = [[0; N]; 8];
    if across == 1 {
        for n in 0..N {
            let start = pos + n * along - 4;
            let line: &[u16; 8] = plane[start..start + 8].try_into().unwrap();
            for i in 0..8 {
                lines[i][n] = line[i] as i16;
            }
        }
    } else {
        for i in 4 - reach..4 + reach {
            let start = pos + i * across - 4 * across;
            let line: &[u16; N] = plane[start..start + N].try_into().unwrap();
            for n in 0..N {
                lines[i][n] = line[n] as i16;
            }
        }
    }
    lines
}

/// Writes `reach` samples on both sides.
#[inline(always)]
fn store<const N: usize>(plane: &mut [u16], pos: usize, across: usize, along: usize, lines: &Lines<N>, reach: usize) {
    if across == 1 {
        for n in 0..N {
            let start = pos + n * along - 4;
            let line: &mut [u16; 8] = (&mut plane[start..start + 8]).try_into().unwrap();
            for i in 4 - reach..4 + reach {
                line[i] = lines[i][n] as u16;
            }
        }
    } else {
        for i in 4 - reach..4 + reach {
            let start = pos + i * across - 4 * across;
            let line: &mut [u16; N] = (&mut plane[start..start + N]).try_into().unwrap();
            for n in 0..N {
                line[n] = lines[i][n] as u16;
            }
        }
    }
}

/// Whether the samples of a line are so similar that the edge between them must come from the coding
#[inline(always)]
fn is_flat(lines: [i16; 4], limits: Limits) -> bool {
    let [p1, p0, q0, q1] = lines;
    ((p0 - q0).abs() < limits.alpha) & ((p1 - p0).abs() < limits.beta) & ((q1 - q0).abs() < limits.beta)
}

wide! {
    /// Normal filter for luma. `strength` is negative for lines that are not filtered.
    pub fn luma<const N: usize>(plane: &mut [u16], pos: usize, across: usize, along: usize, strength: &[i16; N], limits: Limits) {
        let mut lines = load::<N>(plane, pos, across, along, 3);
        let [_, p2, p1, p0, q0, q1, q2, _] = lines;
        let mut is_any = false;
        for n in 0..N {
            is_any |= (strength[n] >= 0) & is_flat([p1[n], p0[n], q0[n], q1[n]], limits);
        }
        if !is_any {
            return;
        }
        for n in 0..N {
            let (p2, p1, p0, q0, q1, q2) = (p2[n], p1[n], p0[n], q0[n], q1[n], q2[n]);
            let limit = strength[n];
            let is_used = (limit >= 0) & is_flat([p1, p0, q0, q1], limits);
            let is_p = is_used & ((p2 - p0).abs() < limits.beta);
            let is_q = is_used & ((q2 - q0).abs() < limits.beta);
            let tc = limit + is_p as i16 + is_q as i16;
            let delta = ((((q0 - p0) << 2) + (p1 - q1) + 4) >> 3).max(-tc).min(tc);
            let delta = if is_used { delta } else { 0 };
            let middle = (p0 + q0 + 1) >> 1;
            let change_p = ((p2 + middle - 2 * p1) >> 1).max(-limit).min(limit);
            let change_q = ((q2 + middle - 2 * q1) >> 1).max(-limit).min(limit);
            lines[2][n] = p1 + if is_p { change_p } else { 0 };
            lines[3][n] = (p0 + delta).max(0).min(limits.max);
            lines[4][n] = (q0 - delta).max(0).min(limits.max);
            lines[5][n] = q1 + if is_q { change_q } else { 0 };
        }
        store(plane, pos, across, along, &lines, 2);
    }
}

wide! {
    /// Filter for luma at the edges of macroblocks with intra prediction
    pub fn strong_luma<const N: usize>(plane: &mut [u16], pos: usize, across: usize, along: usize, limits: Limits) {
        let mut lines = load::<N>(plane, pos, across, along, 4);
        let [p3, p2, p1, p0, q0, q1, q2, q3] = lines;
        let small = (limits.alpha >> 2) + 2;
        for n in 0..N {
            let (p3, p2, p1, p0, q0, q1, q2, q3) = (p3[n], p2[n], p1[n], p0[n], q0[n], q1[n], q2[n], q3[n]);
            let is_used = is_flat([p1, p0, q0, q1], limits);
            let is_small = is_used & ((p0 - q0).abs() < small);
            let is_p = is_small & ((p2 - p0).abs() < limits.beta);
            let is_q = is_small & ((q2 - q0).abs() < limits.beta);
            let weak = |a: i16, b: i16, c: i16| if is_used { (2 * a + b + c + 2) >> 2 } else { b };
            lines[1][n] = if is_p { (2 * p3 + 3 * p2 + p1 + p0 + q0 + 4) >> 3 } else { p2 };
            lines[2][n] = if is_p { (p2 + p1 + p0 + q0 + 2) >> 2 } else { p1 };
            lines[3][n] = if is_p { (p2 + 2 * p1 + 2 * p0 + 2 * q0 + q1 + 4) >> 3 } else { weak(p1, p0, q1) };
            lines[4][n] = if is_q { (p1 + 2 * p0 + 2 * q0 + 2 * q1 + q2 + 4) >> 3 } else { weak(q1, q0, p1) };
            lines[5][n] = if is_q { (p0 + q0 + q1 + q2 + 2) >> 2 } else { q1 };
            lines[6][n] = if is_q { (2 * q3 + 3 * q2 + q1 + q0 + p0 + 4) >> 3 } else { q2 };
        }
        store(plane, pos, across, along, &lines, 3);
    }
}

wide! {
    /// Normal filter for chroma
    pub fn chroma<const N: usize>(plane: &mut [u16], pos: usize, across: usize, along: usize, strength: &[i16; N], limits: Limits) {
        let mut lines = load::<N>(plane, pos, across, along, 2);
        let [_, _, p1, p0, q0, q1, _, _] = lines;
        for n in 0..N {
            let (p1, p0, q0, q1) = (p1[n], p0[n], q0[n], q1[n]);
            let is_used = (strength[n] >= 0) & is_flat([p1, p0, q0, q1], limits);
            let tc = strength[n] + 1;
            let delta = ((((q0 - p0) << 2) + (p1 - q1) + 4) >> 3).max(-tc).min(tc);
            let delta = if is_used { delta } else { 0 };
            lines[3][n] = (p0 + delta).max(0).min(limits.max);
            lines[4][n] = (q0 - delta).max(0).min(limits.max);
        }
        store(plane, pos, across, along, &lines, 1);
    }
}

wide! {
    /// Filter for chroma at the edges of macroblocks with intra prediction
    pub fn strong_chroma<const N: usize>(plane: &mut [u16], pos: usize, across: usize, along: usize, limits: Limits) {
        let mut lines = load::<N>(plane, pos, across, along, 2);
        let [_, _, p1, p0, q0, q1, _, _] = lines;
        for n in 0..N {
            let (p1, p0, q0, q1) = (p1[n], p0[n], q0[n], q1[n]);
            let is_used = is_flat([p1, p0, q0, q1], limits);
            lines[3][n] = if is_used { (2 * p1 + p0 + q1 + 2) >> 2 } else { p0 };
            lines[4][n] = if is_used { (2 * q1 + q0 + p1 + 2) >> 2 } else { q0 };
        }
        store(plane, pos, across, along, &lines, 1);
    }
}
