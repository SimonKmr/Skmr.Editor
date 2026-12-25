//! Deblocking filter: decides which edges are filtered and how much, chapter 8.7.

use crate::picture::Mv;
use crate::smooth::{self, Limits};
use crate::work::*;
use codex_common::Chroma;

#[rustfmt::skip]
static ALPHA: [u8; 52] = [
    0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 4, 4, 5, 6, 7, 8, 9, 10, 12, 13, 15, 17, 20, 22, 25, 28, 32, 36, 40, 45, 50, 56,
    63, 71, 80, 90, 101, 113, 127, 144, 162, 182, 203, 226, 255, 255,
];
#[rustfmt::skip]
static BETA: [u8; 52] = [
    0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11,
    12, 12, 13, 13, 14, 14, 15, 15, 16, 16, 17, 17, 18, 18,
];
/// For the strengths 1 to 3, from the quantizer 17 on
#[rustfmt::skip]
static TC: [[u8; 35]; 3] = [
    [0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 4, 4, 4, 5, 6, 6, 7, 8, 9, 10, 11, 13],
    [0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 4, 4, 5, 5, 6, 7, 8, 8, 10, 11, 12, 13, 15, 17],
    [1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 4, 4, 4, 5, 6, 6, 7, 8, 9, 10, 11, 13, 14, 16, 18, 20, 23, 25],
];

/// How strong the 4 parts of an edge are filtered, from 0 for not at all to 4
type Strengths = [u8; 4];

/// Filters all edges of one or two lines of macroblocks, including the upper ones.
pub fn unit(work: &mut Work, job: &Job, unit: usize) {
    let width = job.picture.sps.width_mbs;
    if work.unit == 1 {
        for mb in unit * width..(unit + 1) * width {
            filter_mb(work, job, mb);
        }
    } else {
        for x in 0..width {
            for lower in 0..2 {
                filter_mb(work, job, (unit * 2 + lower) * width + x);
            }
        }
    }
}

/// An edge in all components
#[derive(Clone, Copy)]
struct Edge {
    mb: usize,
    /// Quantizer of the macroblock on the other side
    other_qp: i8,
    is_vertical: bool,
    /// 0 for the one of the macroblock, then every 4 samples
    number: usize,
    /// First line and distance of the lines, for the ones that are filtered. They are different in macroblocks with one field.
    first: usize,
    step: usize,
}

fn filter_mb(work: &mut Work, job: &Job, index: usize) {
    let mb = &work.mbs[index];
    let Some(slice) = job.slices.get(mb.slice.wrapping_sub(1) as usize) else {
        return;
    };
    let header = &slice.header;
    if header.deblocking == 1 {
        return;
    }
    let width = job.picture.sps.width_mbs;
    let (x, y) = (index % width, index / width);
    let is_pairs = work.unit == 2;
    let is_field = mb.is(FIELD);
    let is_field_like = is_field || job.picture.structure.is_field();
    let (first, step) = if is_field { ((y & !1) * 16 + (y & 1), 2) } else { (y * 16, 1) };
    let edge = Edge { mb: index, other_qp: mb.qp, is_vertical: true, number: 0, first, step };
    let is_allowed = |other: usize| header.deblocking == 0 || work.mbs[other].slice == mb.slice;
    let is_intra = mb.is(INTRA);
    let is_large = mb.is(TRANSFORM_8X8);
    let chroma = job.picture.sps.chroma;

    let upper = index - if is_pairs { y % 2 * width } else { 0 };
    let has_left = x > 0 && is_allowed(upper - 1);
    // The macroblock above, or the upper one of the pair above
    let distance = if is_pairs && (is_field || y % 2 == 0) { upper.checked_sub(2 * width) } else { index.checked_sub(width) };
    let top = distance.filter(|&top| is_allowed(top));
    let (mv_limit, top_intra) = if is_field_like { (2, 3) } else { (4, 4) };

    if has_left {
        if is_pairs && work.mbs[upper - 1].is(FIELD) != is_field {
            mixed_left(work, slice, index);
        } else {
            let strengths = outer_strengths(work, index - 1, index, true, 4, mv_limit);
            let edge = Edge { other_qp: work.mbs[index - 1].qp, ..edge };
            filter_edge(work, slice, edge, strengths, true);
        }
    }
    let inner = |work: &Work, number: usize, is_vertical: bool| {
        if is_intra { [3; 4] } else { inner_strengths(&work.mbs[index], &work.motion[index], number, is_vertical, mv_limit) }
    };
    for number in 1..4 {
        if !is_large || number == 2 {
            let strengths = inner(work, number, true);
            filter_edge(work, slice, Edge { number, ..edge }, strengths, true);
        }
    }

    let edge = Edge { is_vertical: false, ..edge };
    if let Some(top) = top {
        if is_pairs && (is_field || y % 2 == 0) {
            let is_top_field = work.mbs[top].is(FIELD);
            if !is_field && is_top_field {
                // Both fields of the pair above are filtered on their own.
                for parity in 0..2 {
                    let other = top + parity * width;
                    let strengths = mixed_strengths(work, other, index, 3);
                    let edge = Edge { other_qp: work.mbs[other].qp, first: first + parity, step: 2, ..edge };
                    filter_edge(work, slice, edge, strengths, true);
                }
            } else {
                // In a pair without fields the last lines belong to the lower macroblock.
                let other = if is_top_field { top + y % 2 * width } else { top + width };
                let strengths = if is_top_field == is_field {
                    outer_strengths(work, other, index, false, top_intra, mv_limit)
                } else {
                    mixed_strengths(work, other, index, 3)
                };
                filter_edge(work, slice, Edge { other_qp: work.mbs[other].qp, ..edge }, strengths, true);
            }
        } else {
            let strengths = outer_strengths(work, top, index, false, top_intra, mv_limit);
            filter_edge(work, slice, Edge { other_qp: work.mbs[top].qp, ..edge }, strengths, true);
        }
    }
    for number in 1..4 {
        let has_luma = !is_large || number == 2;
        // With 4:2:2 the color has more edges, which do not depend on the transform of luma.
        if has_luma || chroma == Chroma::Yuv422 {
            let strengths = inner(work, number, false);
            filter_edge(work, slice, Edge { number, ..edge }, strengths, has_luma);
        }
    }
}

/// Bits of `Mb::coded` for the blocks at an edge
#[inline]
fn coded_line(coded: u16, number: usize, is_vertical: bool) -> [bool; 4] {
    std::array::from_fn(|i| coded >> if is_vertical { i * 4 + number } else { number * 4 + i } & 1 != 0)
}

/// Edge between two macroblocks of the same kind
fn outer_strengths(work: &Work, other: usize, index: usize, is_vertical: bool, intra: u8, mv_limit: i32) -> Strengths {
    let (p, q) = (&work.mbs[other], &work.mbs[index]);
    if (p.flags | q.flags) & INTRA != 0 {
        return [intra; 4];
    }
    let coded = [coded_line(p.coded, 3, is_vertical), coded_line(q.coded, 0, is_vertical)];
    let motion = [&work.motion[other], &work.motion[index]];
    std::array::from_fn(|i| {
        let (a, b) = if is_vertical { (i * 4 + 3, i * 4) } else { (12 + i, i) };
        if coded[0][i] || coded[1][i] { 2 } else { is_different(motion[0], a, motion[1], b, mv_limit) as u8 }
    })
}

/// Edge between a macroblock with one field and one with both
fn mixed_strengths(work: &Work, other: usize, index: usize, intra: u8) -> Strengths {
    let (p, q) = (&work.mbs[other], &work.mbs[index]);
    if (p.flags | q.flags) & INTRA != 0 {
        return [intra; 4];
    }
    let coded = [coded_line(p.coded, 3, false), coded_line(q.coded, 0, false)];
    std::array::from_fn(|i| 1 + (coded[0][i] || coded[1][i]) as u8)
}

/// Edge inside of a macroblock with inter prediction
fn inner_strengths(mb: &Mb, motion: &Motion, number: usize, is_vertical: bool, mv_limit: i32) -> Strengths {
    if mb.coded == 0 && mb.is(WHOLE) {
        return [0; 4];
    }
    let coded = [coded_line(mb.coded, number - 1, is_vertical), coded_line(mb.coded, number, is_vertical)];
    let is_uniform = mb.is(WHOLE) || mb.is(QUARTERS) && number != 2;
    std::array::from_fn(|i| {
        let (a, b) = if is_vertical { (i * 4 + number - 1, i * 4 + number) } else { (number * 4 - 4 + i, number * 4 + i) };
        if coded[0][i] || coded[1][i] { 2 } else { (!is_uniform && is_different(motion, a, motion, b, mv_limit)) as u8 }
    })
}

/// Whether two blocks have different reference pictures or vectors
#[inline]
fn is_different(p: &Motion, a: usize, q: &Motion, b: usize, mv_limit: i32) -> bool {
    let (qa, qb) = (a / 8 * 2 + a % 4 / 2, b / 8 * 2 + b % 4 / 2);
    let pictures = [[p.picture[0][qa], p.picture[1][qa]], [q.picture[0][qb], q.picture[1][qb]]];
    let is_far = |i: usize, j: usize| {
        let (a, b): (Mv, Mv) = (p.mv[i][a], q.mv[j][b]);
        (a.x as i32 - b.x as i32).abs() >= 4 || (a.y as i32 - b.y as i32).abs() >= mv_limit
    };
    let is_straight = pictures[0] == pictures[1] && !is_far(0, 0) && !is_far(1, 1);
    let is_crossed = pictures[0][0] == pictures[1][1] && pictures[0][1] == pictures[1][0] && !is_far(0, 1) && !is_far(1, 0);
    !is_straight && !is_crossed
}

/// Left edge if only one of both pairs contains fields. Then every macroblock is next to two others.
fn mixed_left(work: &mut Work, slice: &Slice, index: usize) {
    let sps = &*slice.params.sps;
    let width = sps.width_mbs;
    let is_field = work.mbs[index].is(FIELD);
    let (x, y) = (index % width, index / width);
    let lower = y % 2;
    let left = index - lower * width - 1;
    let strengths: [u8; 16] = std::array::from_fn(|line| {
        let (other, other_line) = if is_field {
            let line = 2 * line + lower;
            (left + line / 16 * width, line % 16)
        } else {
            let line = 16 * lower + line;
            (left + line % 2 * width, line / 2)
        };
        let (p, q) = (&work.mbs[other], &work.mbs[index]);
        if (p.flags | q.flags) & INTRA != 0 {
            return 4;
        }
        1 + (p.coded >> (other_line / 4 * 4 + 3) & 1 != 0 || q.coded >> (line / 4 * 4) & 1 != 0) as u8
    });
    // Next to a macroblock with one field are the upper and the lower one of the other pair, otherwise the lines alternate.
    for part in 0..2 {
        let other_qp = work.mbs[left + part * width].qp;
        for component in 0..sps.components() {
            let (sx, sy) = sps.shift(component);
            let is_luma = component == 0 || sps.chroma == Chroma::Yuv444;
            let count = 8 >> sy;
            let line = if is_field { ((y - lower) * 16) >> sy | lower } else { (y * 16) >> sy } + if is_field { 2 * count * part } else { part };
            let stride = work.stride[component];
            let pos = line * stride + ((x * 16) >> sx);
            let limits = limits(slice, component, work.mbs[index].qp, other_qp);
            // The strength for a line of the filter, where smaller planes have fewer lines
            let strength = |i: usize| match (is_field, sy) {
                (true, _) => strengths[(count * part + i) << sy],
                (false, 0) => strengths[2 * i + part],
                (false, _) => strengths[4 * i + part],
            };
            let plane = &mut work.planes[component];
            if count == 8 {
                filter::<8>(plane, pos, 1, 2 * stride, std::array::from_fn(strength), limits, is_luma);
            } else {
                filter::<4>(plane, pos, 1, 2 * stride, std::array::from_fn(strength), limits, is_luma);
            }
        }
    }
}

/// Filters an edge with a length of 16 luma samples in all components.
fn filter_edge(work: &mut Work, slice: &Slice, edge: Edge, strengths: Strengths, has_luma: bool) {
    if strengths == [0; 4] {
        return;
    }
    let sps = &*slice.params.sps;
    let width = sps.width_mbs;
    let qp = work.mbs[edge.mb].qp;
    for component in 0..sps.components() {
        let (sx, sy) = sps.shift(component);
        let is_luma = component == 0 || sps.chroma == Chroma::Yuv444;
        if is_luma && !has_luma {
            continue;
        }
        let shift = if edge.is_vertical { sx } else { sy };
        // In smaller planes only every second edge is one between blocks.
        if !(edge.number * 4).is_multiple_of(4 << shift) {
            continue;
        }
        let offset = (edge.number * 4) >> shift;
        let stride = work.stride[component];
        // First line of the macroblock, where the second field begins one line later
        let line = if edge.step == 2 { ((edge.first & !15) >> sy) + (edge.first & 15) } else { edge.first >> sy };
        let start = line * stride + ((edge.mb % width * 16) >> sx);
        let step = edge.step * stride;
        let limits = limits(slice, component, qp, edge.other_qp);
        let plane = &mut work.planes[component];
        let (pos, across, along, length) =
            if edge.is_vertical { (start + offset, 1, step, 16 >> sy) } else { (start + offset * step, step, 1, 16 >> sx) };
        if length == 16 {
            filter::<16>(plane, pos, across, along, std::array::from_fn(|i| strengths[i / 4]), limits, is_luma);
        } else {
            filter::<8>(plane, pos, across, along, std::array::from_fn(|i| strengths[i / 2]), limits, is_luma);
        }
    }
}

/// Limits, and the strongest changes for the strengths 0 to 3
type AllLimits = (Limits, [i16; 4]);

fn limits(slice: &Slice, component: usize, qp: i8, other_qp: i8) -> AllLimits {
    let header = &slice.header;
    let of = |qp: i8| if component == 0 { qp as i32 } else { slice.params.chroma_qp(component, qp as i32) };
    let qp = (of(qp) + of(other_qp) + 1) >> 1;
    let shift = slice.params.sps.bit_depth - 8;
    let a = (qp + header.alpha_offset).clamp(0, 51) as usize;
    let b = (qp + header.beta_offset).clamp(0, 51) as usize;
    let limits = Limits { alpha: (ALPHA[a] as i16) << shift, beta: (BETA[b] as i16) << shift, max: (1 << (8 + shift)) - 1 };
    let tc = |strength: usize| if a < 17 { 0 } else { (TC[strength][a - 17] as i16) << shift };
    (limits, [-1, tc(0), tc(1), tc(2)])
}

#[inline]
fn filter<const N: usize>(plane: &mut [u16], pos: usize, across: usize, along: usize, strengths: [u8; N], (limits, changes): AllLimits, is_luma: bool) {
    if limits.alpha == 0 || limits.beta == 0 {
        return;
    }
    if strengths[0] == 4 {
        if is_luma {
            smooth::strong_luma::<N>(plane, pos, across, along, limits);
        } else {
            smooth::strong_chroma::<N>(plane, pos, across, along, limits);
        }
        return;
    }
    let changes = strengths.map(|strength| changes[strength as usize & 3]);
    if is_luma {
        smooth::luma::<N>(plane, pos, across, along, &changes, limits);
    } else {
        smooth::chroma::<N>(plane, pos, across, along, &changes, limits);
    }
}
