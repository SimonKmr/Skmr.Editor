//! The loop filter, which smooths the edges of blocks.

use crate::header::{FilterDeltas, FilterHeader, Segmentation};
use crate::modes::{MacroblockModes, Motion};
use crate::picture::{Picture, Pixels};
use crate::tables::BLOCKS;

/// How strong a macroblock is filtered.
#[derive(Clone, Copy, Default)]
pub struct Strength {
    level: u8,
    /// Also between the blocks of the macroblock
    has_inner_edges: bool,
}

impl Strength {
    pub fn new(
        header: &FilterHeader,
        segmentation: &Segmentation,
        deltas: &FilterDeltas,
        modes: &MacroblockModes,
        has_coefficients: bool,
    ) -> Strength {
        let mut level = header.level;
        if segmentation.is_enabled {
            let value = segmentation.filter_level[modes.segment as usize];
            level = if segmentation.is_absolute { value } else { level + value }.clamp(0, 63);
        }
        if deltas.is_enabled {
            level += deltas.by_reference[modes.reference as usize];
            level += match modes.motion {
                Motion::None if modes.y_mode == BLOCKS => deltas.by_mode[0],
                Motion::None => 0,
                Motion::Zero => deltas.by_mode[1],
                Motion::Whole => deltas.by_mode[2],
                Motion::Split => deltas.by_mode[3],
            };
        }
        Strength { level: level.clamp(0, 63) as u8, has_inner_edges: has_coefficients || !modes.has_y2() }
    }
}

struct Limits {
    macroblock_edge: u8,
    block_edge: u8,
    inside: u8,
    /// From which difference on only the pixels directly at the edge are changed
    high_variance: u8,
}

impl Limits {
    fn new(level: u8, sharpness: i32, is_keyframe: bool) -> Limits {
        let sharpness = sharpness as u8;
        let mut inside = level >> ((sharpness > 0) as u8 + (sharpness > 4) as u8);
        if sharpness > 0 {
            inside = inside.min(9 - sharpness);
        }
        let inside = inside.max(1);
        let high_variance = match level {
            40.. => 3 - is_keyframe as u8,
            20.. => 2 - is_keyframe as u8,
            15.. => 1,
            _ => 0,
        };
        Limits { macroblock_edge: (level + 2) * 2 + inside, block_edge: level * 2 + inside, inside, high_variance }
    }
}

/// Filters one row of macroblocks, after the ones above it.
pub fn filter_row(picture: &mut Picture, row: usize, strengths: &[Strength], header: &FilterHeader, is_keyframe: bool) {
    let [y, u, v] = &mut picture.planes;
    filter_plane::<16>(y, row, strengths, header, is_keyframe);
    if !header.is_simple {
        filter_plane::<8>(u, row, strengths, header, is_keyframe);
        filter_plane::<8>(v, row, strengths, header, is_keyframe);
    }
}

/// The same for one plane, whose macroblocks have a size of N
pub fn filter_plane<const N: usize>(
    pixels: &mut Pixels,
    row: usize,
    strengths: &[Strength],
    header: &FilterHeader,
    is_keyframe: bool,
) {
    for (column, strength) in strengths.iter().enumerate().filter(|(_, strength)| strength.level > 0) {
        let limits = Limits::new(strength.level, header.sharpness, is_keyframe);
        let macroblock = if header.is_simple { simple_macroblock } else { normal_macroblock::<N> };
        macroblock(pixels, column * N, row * N, &limits, strength.has_inner_edges);
    }
}

fn normal_macroblock<const N: usize>(pixels: &mut Pixels, x: usize, y: usize, limits: &Limits, has_inner_edges: bool) {
    let stride = pixels.width;
    let data = &mut pixels.data[..];
    let start = y * stride + x;
    if x > 0 {
        filter_columns::<N>(data, start, stride, |lines| macroblock_edge(lines, limits));
    }
    if has_inner_edges {
        for x in (4..N).step_by(4) {
            filter_columns::<N>(data, start + x, stride, |lines| block_edge(lines, limits));
        }
    }
    if y > 0 {
        filter_rows::<N>(data, start, stride, |lines| macroblock_edge(lines, limits));
    }
    if has_inner_edges {
        for y in (4..N).step_by(4) {
            filter_rows::<N>(data, start + y * stride, stride, |lines| block_edge(lines, limits));
        }
    }
}

fn simple_macroblock(pixels: &mut Pixels, x: usize, y: usize, limits: &Limits, has_inner_edges: bool) {
    let stride = pixels.width;
    let data = &mut pixels.data[..];
    let start = y * stride + x;
    if x > 0 {
        filter_columns::<16>(data, start, stride, |lines| simple_edge(lines, limits.macroblock_edge));
    }
    if has_inner_edges {
        for x in [4, 8, 12] {
            filter_columns::<16>(data, start + x, stride, |lines| simple_edge(lines, limits.block_edge));
        }
    }
    if y > 0 {
        filter_rows::<16>(data, start, stride, |lines| simple_edge(lines, limits.macroblock_edge));
    }
    if has_inner_edges {
        for y in [4, 8, 12] {
            filter_rows::<16>(data, start + y * stride, stride, |lines| simple_edge(lines, limits.block_edge));
        }
    }
}

/// 4 lines of pixels before the edge and 4 after it, always parallel to the edge
type Lines<const N: usize> = [[u8; N]; 8];

/// The filter returns false if it changed nothing.
#[inline(always)]
fn filter_rows<const N: usize>(data: &mut [u8], start: usize, stride: usize, filter: impl Fn(&mut Lines<N>) -> bool) {
    let data = &mut data[start - 4 * stride..start + 3 * stride + N];
    let mut lines = [[0; N]; 8];
    for (line, row) in lines.iter_mut().zip(data.chunks(stride)) {
        line.copy_from_slice(&row[..N]);
    }
    if filter(&mut lines) {
        for (line, row) in lines.iter().zip(data.chunks_mut(stride)).skip(1).take(6) {
            row[..N].copy_from_slice(line);
        }
    }
}

#[inline(always)]
fn filter_columns<const N: usize>(data: &mut [u8], start: usize, stride: usize, filter: impl Fn(&mut Lines<N>) -> bool) {
    let data = &mut data[start - 4..start + (N - 1) * stride + 4];
    let mut lines = [[0; N]; 8];
    for part in (0..N).step_by(8) {
        let rows = std::array::from_fn(|y| {
            let start = (part + y) * stride;
            u64::from_le_bytes(data[start..start + 8].try_into().expect("8 bytes"))
        });
        for (line, column) in lines.iter_mut().zip(transpose(rows)) {
            line[part..part + 8].copy_from_slice(&column.to_le_bytes());
        }
    }
    if filter(&mut lines) {
        for part in (0..N).step_by(8) {
            let columns = std::array::from_fn(|x| u64::from_le_bytes(lines[x][part..part + 8].try_into().expect("8 bytes")));
            for (y, row) in transpose(columns).iter().enumerate() {
                let start = (part + y) * stride;
                data[start..start + 8].copy_from_slice(&row.to_le_bytes());
            }
        }
    }
}

/// Exchanges rows and columns of 8x8 bytes, by swapping halves, quarters and single bytes. That is faster than moving every byte.
#[inline(always)]
fn transpose(mut rows: [u64; 8]) -> [u64; 8] {
    for (distance, mask) in [(4, 0x0000_0000_ffff_ffff), (2, 0x0000_ffff_0000_ffff), (1, 0x00ff_00ff_00ff_00ff)] {
        for i in (0..8).filter(|i| i & distance == 0) {
            let swapped = (rows[i] >> (distance * 8) ^ rows[i + distance]) & mask;
            rows[i + distance] ^= swapped;
            rows[i] ^= swapped << (distance * 8);
        }
    }
    rows
}

/// Whether the difference at the edge is small enough to be caused by the compression
#[inline(always)]
fn is_edge_flat(p1: u8, p0: u8, q0: u8, q1: u8, limit: u8) -> bool {
    p0.abs_diff(q0).saturating_mul(2).saturating_add(p1.abs_diff(q1) / 2) <= limit
}

/// 255 for all positions which have to be filtered, or nothing if there are none
#[inline(always)]
fn normal_mask<const N: usize>(lines: &Lines<N>, edge: u8, inside: u8) -> Option<[u8; N]> {
    let [p3, p2, p1, p0, q0, q1, q2, q3] = lines;
    let mut mask = [0; N];
    let mut any = 0;
    for i in 0..N {
        let largest = (p3[i].abs_diff(p2[i]))
            .max(p2[i].abs_diff(p1[i]))
            .max(p1[i].abs_diff(p0[i]))
            .max(q1[i].abs_diff(q0[i]))
            .max(q2[i].abs_diff(q1[i]))
            .max(q3[i].abs_diff(q2[i]));
        let is_filtered = (largest <= inside) & is_edge_flat(p1[i], p0[i], q0[i], q1[i], edge);
        mask[i] = if is_filtered { 255 } else { 0 };
        any |= mask[i];
    }
    (any > 0).then_some(mask)
}

#[inline(always)]
fn signed(value: u8) -> i8 {
    (value ^ 128) as i8
}

#[inline(always)]
fn unsigned(value: i8) -> u8 {
    value as u8 ^ 128
}

/// `outer` plus three times the difference at the edge, limited after every step
#[inline(always)]
fn common_adjust(outer: i8, p0: i8, q0: i8) -> i8 {
    let step = q0 as i16 - p0 as i16;
    (outer as i16 + 3 * step).clamp(-128, 127) as i8
}

#[inline(always)]
fn block_edge<const N: usize>(lines: &mut Lines<N>, limits: &Limits) -> bool {
    let Some(mask) = normal_mask(lines, limits.block_edge, limits.inside) else { return false };
    let [_, _, p1s, p0s, q0s, q1s, _, _] = lines;
    for i in 0..N {
        let is_high = (p1s[i].abs_diff(p0s[i]) > limits.high_variance) | (q1s[i].abs_diff(q0s[i]) > limits.high_variance);
        let high = if is_high { -1i8 } else { 0 };
        let (p1, p0, q0, q1) = (signed(p1s[i]), signed(p0s[i]), signed(q0s[i]), signed(q1s[i]));
        let a = common_adjust(p1.saturating_sub(q1) & high, p0, q0) & mask[i] as i8;
        let f1 = a.saturating_add(4) >> 3;
        let f2 = a.saturating_add(3) >> 3;
        q0s[i] = unsigned(q0.saturating_sub(f1));
        p0s[i] = unsigned(p0.saturating_add(f2));
        let half = ((f1 + 1) >> 1) & !high;
        q1s[i] = unsigned(q1.saturating_sub(half));
        p1s[i] = unsigned(p1.saturating_add(half));
    }
    true
}

#[inline(always)]
fn macroblock_edge<const N: usize>(lines: &mut Lines<N>, limits: &Limits) -> bool {
    let Some(mask) = normal_mask(lines, limits.macroblock_edge, limits.inside) else { return false };
    let [_, p2s, p1s, p0s, q0s, q1s, q2s, _] = lines;
    for i in 0..N {
        let is_high = (p1s[i].abs_diff(p0s[i]) > limits.high_variance) | (q1s[i].abs_diff(q0s[i]) > limits.high_variance);
        let high = if is_high { -1i8 } else { 0 };
        let (p2, p1, p0) = (signed(p2s[i]), signed(p1s[i]), signed(p0s[i]));
        let (q0, q1, q2) = (signed(q0s[i]), signed(q1s[i]), signed(q2s[i]));
        let w = common_adjust(p1.saturating_sub(q1), p0, q0) & mask[i] as i8;
        // Either only the two pixels at the edge are changed or three on each side
        let f1 = (w & high).saturating_add(4) >> 3;
        let f2 = (w & high).saturating_add(3) >> 3;
        let w = (w & !high) as i16;
        let part = |factor: i16| ((w * factor + 63) >> 7) as i8;
        q0s[i] = unsigned(q0.saturating_sub(f1).saturating_sub(part(27)));
        p0s[i] = unsigned(p0.saturating_add(f2).saturating_add(part(27)));
        q1s[i] = unsigned(q1.saturating_sub(part(18)));
        p1s[i] = unsigned(p1.saturating_add(part(18)));
        q2s[i] = unsigned(q2.saturating_sub(part(9)));
        p2s[i] = unsigned(p2.saturating_add(part(9)));
    }
    true
}

#[inline(always)]
fn simple_edge<const N: usize>(lines: &mut Lines<N>, limit: u8) -> bool {
    let [_, _, p1s, p0s, q0s, q1s, _, _] = lines;
    for i in 0..N {
        let mask = if is_edge_flat(p1s[i], p0s[i], q0s[i], q1s[i], limit) { -1i8 } else { 0 };
        let (p0, q0) = (signed(p0s[i]), signed(q0s[i]));
        let a = common_adjust(signed(p1s[i]).saturating_sub(signed(q1s[i])), p0, q0) & mask;
        q0s[i] = unsigned(q0.saturating_sub(a.saturating_add(4) >> 3));
        p0s[i] = unsigned(p0.saturating_add(a.saturating_add(3) >> 3));
    }
    true
}
