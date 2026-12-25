//! Deblocking filter: smooths the borders of the blocks.

use crate::picture::Mv;
use crate::residual::chroma_qp;
use crate::work::*;
use codex_common::Chroma;

#[rustfmt::skip]
static BETA: [u8; 52] = [
    0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 20, 22, 24, 26, 28, 30, 32, 34, 36,
    38, 40, 42, 44, 46, 48, 50, 52, 54, 56, 58, 60, 62, 64,
];
#[rustfmt::skip]
static TC: [u8; 54] = [
    0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 5, 5, 6, 6, 7, 8,
    9, 10, 11, 13, 14, 16, 18, 20, 22, 24,
];

/// One side of an edge must not be changed
type Kept = [bool; 2];

impl Work {
    /// Filters all edges of a row of CTUs, including its upper border. That changes also the last lines of the row above.
    pub fn deblock_row(&mut self, job: &Job, row: usize) {
        let sps = &*job.params.sps;
        let units_per_ctb = 1usize << (sps.log2_ctb - 2);
        let top = row * units_per_ctb;
        let bottom = (top + units_per_ctb).min(sps.height / 4);
        if self.info[top * self.units..bottom * self.units].iter().all(|info| info & (LEFT_TU | LEFT_PU | TOP_TU | TOP_PU) == 0) {
            return;
        }
        // All vertical edges have to be finished before the horizontal ones
        for is_vertical in [true, false] {
            let mask = if is_vertical { LEFT_TU | LEFT_PU } else { TOP_TU | TOP_PU };
            for y in (top..bottom).step_by(if is_vertical { 1 } else { 2 }) {
                for x in (0..self.units).step_by(if is_vertical { 2 } else { 1 }) {
                    if self.info[y * self.units + x] & mask != 0 {
                        self.edge(job, x, y, is_vertical);
                    }
                }
            }
        }
    }

    /// Filters an edge of 4 samples. The position is in units of 4x4.
    fn edge(&mut self, job: &Job, x: usize, y: usize, is_vertical: bool) {
        let sps = &*job.params.sps;
        let q = y * self.units + x;
        let p = if is_vertical { q - 1 } else { q - self.units };
        let strength = self.strength(p, q, if is_vertical { LEFT_TU } else { TOP_TU });
        if strength == 0 {
            return;
        }
        let kept = [self.info[p] & KEEP != 0, self.info[q] & KEEP != 0];
        let (px, py) = if is_vertical { (x - 1, y) } else { (x, y - 1) };
        let shift = sps.log2_min_cb - 2;
        let qp_at = |x: usize, y: usize| self.qp[(y >> shift) * self.blocks + (x >> shift)] as i32;
        let qp = (qp_at(px, py) + qp_at(x, y) + 1) >> 1;
        let log2 = sps.log2_ctb - 2;
        let ctb = &self.ctbs[(y >> log2) * sps.width_ctb + (x >> log2)];
        let header = &job.segments[ctb.segment as usize - 1].header;
        let scale = sps.bit_depth - 8;
        let max = (1 << sps.bit_depth) - 1;

        let beta = (BETA[(qp + header.beta_offset).clamp(0, 51) as usize] as i32) << scale;
        let tc = (TC[(qp + 2 * (strength - 1) + header.tc_offset).clamp(0, 53) as usize] as i32) << scale;
        let stride = self.stride[0];
        let position = y * 4 * stride + x * 4;
        let (across, along) = if is_vertical { (1, stride) } else { (stride, 1) };
        filter_luma(&mut self.planes[0], position, across, along, beta, tc, max, kept);

        if strength < 2 || sps.chroma == Chroma::Monochrome {
            return;
        }
        // Chroma has only edges with a distance of 8 of its own samples
        let (sx, sy) = sps.shift[1];
        let (distance, along_shift) = if is_vertical { ((x * 4) >> sx, sy) } else { ((y * 4) >> sy, sx) };
        if distance % 8 != 0 {
            return;
        }
        for i in 1..3 {
            let qp = chroma_qp(qp + job.params.pps.chroma_qp[i - 1], sps.chroma);
            let tc = (TC[(qp + 2 + header.tc_offset).clamp(0, 53) as usize] as i32) << scale;
            let stride = self.stride[i];
            let position = ((y * 4) >> sy) * stride + ((x * 4) >> sx);
            let (across, along) = if is_vertical { (1, stride) } else { (stride, 1) };
            filter_chroma(&mut self.planes[i], position, across, along, 4 >> along_shift, tc, max, kept);
        }
    }

    /// 2 with intra prediction, 1 for coefficients or different motion, 0 if there is nothing to filter
    fn strength(&self, p: usize, q: usize, transform_edge: u8) -> i32 {
        let either = self.info[p] | self.info[q];
        if either & INTRA != 0 {
            return 2;
        }
        if self.info[q] & transform_edge != 0 && either & CODED != 0 {
            return 1;
        }
        is_motion_different(&self.motion[p], &self.motion[q]) as i32
    }
}

fn is_motion_different(p: &Motion, q: &Motion) -> bool {
    if p == q {
        return false;
    }
    let is_far = |a: Mv, b: Mv| (a.x as i32 - b.x as i32).abs() >= 4 || (a.y as i32 - b.y as i32).abs() >= 4;
    match (p.is_used(0) && p.is_used(1), q.is_used(0) && q.is_used(1)) {
        (false, false) => {
            let single = |motion: &Motion| if motion.is_used(0) { (motion.picture[0], motion.mv[0]) } else { (motion.picture[1], motion.mv[1]) };
            let ((p_picture, p_mv), (q_picture, q_mv)) = (single(p), single(q));
            p_picture != q_picture || is_far(p_mv, q_mv)
        }
        (true, true) => {
            let is_straight = p.picture == q.picture;
            let is_crossed = p.picture[0] == q.picture[1] && p.picture[1] == q.picture[0];
            let is_straight_far = is_far(p.mv[0], q.mv[0]) || is_far(p.mv[1], q.mv[1]);
            let is_crossed_far = is_far(p.mv[0], q.mv[1]) || is_far(p.mv[1], q.mv[0]);
            !(is_straight && !is_straight_far || is_crossed && !is_crossed_far)
        }
        _ => true,
    }
}

/// `position` is the first sample after the edge.
#[allow(clippy::too_many_arguments)]
#[inline]
fn filter_luma(plane: &mut [u16], position: usize, across: usize, along: usize, beta: i32, tc: i32, max: i32, kept: Kept) {
    let start = position - 4 * across;
    let plane = &mut plane[start..start + 7 * across + 3 * along + 1];
    // Samples p3 to q3 of a line
    let read = |plane: &[u16], line: usize| -> [i32; 8] { std::array::from_fn(|i| plane[line * along + i * across] as i32) };
    let bend = |a: i32, b: i32, c: i32| (a - 2 * b + c).abs();
    let (first, last) = (read(plane, 0), read(plane, 3));
    let (p_first, p_last) = (bend(first[1], first[2], first[3]), bend(last[1], last[2], last[3]));
    let (q_first, q_last) = (bend(first[6], first[5], first[4]), bend(last[6], last[5], last[4]));
    let (d_first, d_last) = (p_first + q_first, p_last + q_last);
    if d_first + d_last >= beta {
        return;
    }
    let is_smooth = |s: &[i32; 8], d: i32| {
        2 * d < beta >> 2 && (s[0] - s[3]).abs() + (s[4] - s[7]).abs() < beta >> 3 && (s[3] - s[4]).abs() < (5 * tc + 1) >> 1
    };
    let is_strong = is_smooth(&first, d_first) && is_smooth(&last, d_last);
    let side_limit = (beta + (beta >> 1)) >> 3;
    let (change_p, change_q) = (p_first + p_last < side_limit, q_first + q_last < side_limit);

    for line in 0..4 {
        let [p3, p2, p1, p0, q0, q1, q2, q3] = read(plane, line);
        let mut write = |index: usize, value: i32| {
            if !kept[index / 4] {
                plane[line * along + index * across] = value as u16;
            }
        };
        if is_strong {
            let limit = |value: i32, old: i32| value.clamp(old - 2 * tc, old + 2 * tc);
            write(1, limit((2 * p3 + 3 * p2 + p1 + p0 + q0 + 4) >> 3, p2));
            write(2, limit((p2 + p1 + p0 + q0 + 2) >> 2, p1));
            write(3, limit((p2 + 2 * p1 + 2 * p0 + 2 * q0 + q1 + 4) >> 3, p0));
            write(4, limit((p1 + 2 * p0 + 2 * q0 + 2 * q1 + q2 + 4) >> 3, q0));
            write(5, limit((p0 + q0 + q1 + q2 + 2) >> 2, q1));
            write(6, limit((p0 + q0 + q1 + 3 * q2 + 2 * q3 + 4) >> 3, q2));
            continue;
        }
        let delta = (9 * (q0 - p0) - 3 * (q1 - p1) + 8) >> 4;
        if delta.abs() >= 10 * tc {
            continue;
        }
        let delta = delta.clamp(-tc, tc);
        write(3, (p0 + delta).clamp(0, max));
        write(4, (q0 - delta).clamp(0, max));
        let half = tc >> 1;
        if change_p {
            write(2, (p1 + ((((p2 + p0 + 1) >> 1) - p1 + delta) >> 1).clamp(-half, half)).clamp(0, max));
        }
        if change_q {
            write(5, (q1 + ((((q2 + q0 + 1) >> 1) - q1 - delta) >> 1).clamp(-half, half)).clamp(0, max));
        }
    }
}

#[allow(clippy::too_many_arguments)]
#[inline]
fn filter_chroma(plane: &mut [u16], position: usize, across: usize, along: usize, count: usize, tc: i32, max: i32, kept: Kept) {
    for line in 0..count {
        let index = position + line * along;
        let at = |offset: usize| plane[index + offset * across - 2 * across] as i32;
        let [p1, p0, q0, q1] = [at(0), at(1), at(2), at(3)];
        let delta = ((((q0 - p0) << 2) + p1 - q1 + 4) >> 3).clamp(-tc, tc);
        if !kept[0] {
            plane[index - across] = (p0 + delta).clamp(0, max) as u16;
        }
        if !kept[1] {
            plane[index] = (q0 - delta).clamp(0, max) as u16;
        }
    }
}
