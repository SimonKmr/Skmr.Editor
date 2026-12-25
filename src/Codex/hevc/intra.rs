//! Prediction from the samples around a block.

use crate::simd::wide;
use crate::ctu::SliceDecoder;
use crate::work::INTRA;

/// Direction for chroma with 4:2:2, where the samples are not square
pub static MODES_422: [u8; 35] = [
    0, 1, 2, 2, 2, 2, 3, 5, 7, 8, 10, 12, 13, 15, 17, 18, 19, 20, 21, 22, 23, 23, 24, 24, 25, 25, 26, 27, 27, 28, 28, 29, 29, 30, 31,
];

/// Movement per line for the modes from 2 on, in parts of 32
static ANGLES: [i32; 33] =
    [32, 26, 21, 17, 13, 9, 5, 2, 0, -2, -5, -9, -13, -17, -21, -26, -32, -26, -21, -17, -13, -9, -5, -2, 0, 2, 5, 9, 13, 17, 21, 26, 32];
/// 8192 divided by the angle, for the modes from 11 to 25
static INVERSE: [i32; 15] = [-4096, -1638, -910, -630, -482, -390, -315, -256, -315, -390, -482, -630, -910, -1638, -4096];

/// The samples around a block: from the lower left upwards to the corner, and then to the right. For a size of n the corner has the index 2n.
pub type Border = [u16; 129];

impl SliceDecoder<'_> {
    /// Predicts a block, the position is in samples of the component.
    pub fn intra(&mut self, component: usize, x: usize, y: usize, log2: u32, mode: u8) {
        let size = 1usize << log2;
        let bit_depth = self.sps.bit_depth;
        let mut border = [0; 129];
        self.border(component, x, y, size, &mut border);

        let is_like_luma = component == 0 || self.sps.shift[1] == (0, 0);
        let distance = (mode as i32 - 26).abs().min((mode as i32 - 10).abs());
        let is_smoothed = is_like_luma
            && mode != 1
            && match log2 {
                3 => distance > 7,
                4 => distance > 1,
                5 => distance > 0,
                _ => false,
            };
        if is_smoothed {
            smooth(&mut border, size, self.sps.strong_smoothing && component == 0 && size == 32, bit_depth);
        }
        let stride = self.work.stride[component];
        let out = &mut self.work.planes[component][y * stride + x..];
        let has_edge = component == 0 && size < 32;
        match mode {
            0 => planar(out, stride, &border, log2),
            1 => dc(out, stride, &border, log2, has_edge),
            _ => angular(out, stride, &border, size, mode as usize, has_edge, bit_depth),
        }
    }

    /// Collects the samples around the block, and replaces those that can not be used.
    fn border(&self, component: usize, x: usize, y: usize, size: usize, border: &mut Border) {
        let (sx, sy) = self.sps.shift[component];
        let (luma_x, luma_y) = (x << sx, y << sy);
        let (left, top) = (luma_x as isize - 1, luma_y as isize - 1);
        let (w, h) = self.sps.plane_size(component);
        let stride = self.work.stride[component];
        let plane = &self.work.planes[component];

        let is_available = |x, y| self.is_available(luma_x, luma_y, x, y);
        let has_left = is_available(left, luma_y as isize);
        let has_top = is_available(luma_x as isize, top);
        let below = if has_left && is_available(left, ((y + size) << sy) as isize) { size.min(h - y - size) } else { 0 };
        let right = if is_available(((x + size) << sx) as isize, top) { size.min(w - x - size) } else { 0 };
        let has_corner = is_available(left, top);

        // The usable part before the corner, the corner, and the one after it
        let lines = if has_left { size + below } else { 0 };
        let columns = if has_top || right > 0 { size + right } else { 0 };
        if has_left {
            for (i, sample) in border[2 * size - lines..2 * size].iter_mut().rev().enumerate() {
                *sample = plane[(y + i) * stride + x - 1];
            }
        }
        if columns > 0 || has_corner {
            // The line above a row of CTUs could already be filtered, therefore a copy of it is used.
            let line = if luma_y == self.ctb_y {
                &self.work.lines[component][((luma_y >> self.sps.log2_ctb) - 1) * stride..][..stride]
            } else {
                &plane[(y - 1) * stride..][..stride]
            };
            if has_corner {
                border[2 * size] = line[x - 1];
            }
            border[2 * size + 1..][..columns].copy_from_slice(&line[x..x + columns]);
        }

        let count = 4 * size + 1;
        // Only at the beginning of a slice the samples above right are usable without those above.
        if self.pps.constrained_intra || (right > 0 && !has_top) {
            let mut usable = [false; 129];
            let is_intra = |x: usize, y: usize| !self.pps.constrained_intra || self.work.info[(y >> 2) * self.work.units + (x >> 2)] & INTRA != 0;
            for i in 0..lines {
                usable[2 * size - 1 - i] = is_intra(luma_x - 1, (y + i) << sy);
            }
            usable[2 * size] = has_corner && is_intra(luma_x - 1, luma_y - 1);
            for i in if has_top { 0 } else { size }..columns {
                usable[2 * size + 1 + i] = is_intra((x + i) << sx, luma_y - 1);
            }
            let Some(first) = usable[..count].iter().position(|&usable| usable) else {
                border[..count].fill(1 << (self.sps.bit_depth - 1));
                return;
            };
            let mut last = border[first];
            for (sample, usable) in border[..count].iter_mut().zip(usable) {
                if usable {
                    last = *sample;
                } else {
                    *sample = last;
                }
            }
            return;
        }

        if lines == 0 && columns == 0 && !has_corner {
            border[..count].fill(1 << (self.sps.bit_depth - 1));
            return;
        }
        if lines > 0 {
            let value = border[2 * size - lines];
            border[..2 * size - lines].fill(value);
        } else {
            let value = border[if has_corner { 2 * size } else { 2 * size + 1 }];
            border[..2 * size].fill(value);
        }
        if !has_corner {
            border[2 * size] = if lines > 0 { border[2 * size - 1] } else { border[2 * size + 1] };
        }
        let value = border[2 * size + columns];
        border[2 * size + 1 + columns..count].fill(value);
    }
}

pub fn smooth(border: &mut Border, size: usize, can_be_strong: bool, bit_depth: u32) {
    let last = 4 * size;
    let (start, corner, end) = (border[0] as i32, border[2 * size] as i32, border[last] as i32);
    if can_be_strong {
        let limit = 1 << (bit_depth - 5);
        let is_flat = |middle: usize, end: i32| (corner + end - 2 * border[middle] as i32).abs() < limit;
        if is_flat(size, start) && is_flat(3 * size, end) {
            for i in 1..64 {
                border[i as usize] = (((64 - i) * start + i * corner + 32) >> 6) as u16;
                border[64 + i as usize] = (((64 - i) * corner + i * end + 32) >> 6) as u16;
            }
            return;
        }
    }
    let old = *border;
    for (out, old) in border[1..last].iter_mut().zip(old.windows(3)) {
        *out = (old[0] + 2 * old[1] + old[2] + 2) >> 2;
    }
}

pub fn planar(out: &mut [u16], stride: usize, border: &Border, log2: u32) {
    let size = 1usize << log2;
    let top = &border[2 * size + 1..][..size];
    let (right, below) = (border[3 * size + 1] as u32, border[size - 1] as u32);
    for (y, line) in out.chunks_mut(stride).take(size).enumerate() {
        let left = border[2 * size - 1 - y] as u32;
        let y = y as u32;
        for (x, (sample, &top)) in line.iter_mut().zip(top).enumerate() {
            let x = x as u32;
            let n = size as u32;
            let sum = (n - 1 - x) * left + (x + 1) * right + (n - 1 - y) * top as u32 + (y + 1) * below;
            *sample = ((sum + n) >> (log2 + 1)) as u16;
        }
    }
}

pub fn dc(out: &mut [u16], stride: usize, border: &Border, log2: u32, has_edge: bool) {
    let size = 1usize << log2;
    let left = &border[size..2 * size];
    let top = &border[2 * size + 1..][..size];
    let sum: u32 = left.iter().chain(top).map(|&sample| sample as u32).sum();
    let value = (sum + size as u32) >> (log2 + 1);
    for line in out.chunks_mut(stride).take(size) {
        line[..size].fill(value as u16);
    }
    if has_edge {
        for x in 1..size {
            out[x] = ((top[x] as u32 + 3 * value + 2) >> 2) as u16;
            out[x * stride] = ((left[size - 1 - x] as u32 + 3 * value + 2) >> 2) as u16;
        }
        out[0] = ((left[size - 1] as u32 + 2 * value + top[0] as u32 + 2) >> 2) as u16;
    }
}

wide! {
    /// Exchanges the lines and columns of a block.
    pub fn turn(out: &mut [u16], stride: usize, block: &[u16], size: usize) {
        for y in (0..size).step_by(4) {
            for x in (0..size).step_by(4) {
                let lines: [[u16; 4]; 4] = std::array::from_fn(|i| std::array::from_fn(|k| block[(x + i) * size + y + k]));
                for i in 0..4 {
                    out[(y + i) * stride + x..][..4].copy_from_slice(&[lines[0][i], lines[1][i], lines[2][i], lines[3][i]]);
                }
            }
        }
    }
}

wide! {
    /// Weighted average of neighbours. The samples have at most 10 bits, so the sums fit.
    pub fn mix(to: &mut [u16], from: &[u16], part: u16) {
        for (to, pair) in to.iter_mut().zip(from.windows(2)) {
            *to = ((32 - part) * pair[0] + part * pair[1] + 16) >> 5;
        }
    }
}

pub fn angular(out: &mut [u16], stride: usize, border: &Border, size: usize, mode: usize, has_edge: bool, bit_depth: u32) {
    let angle = ANGLES[mode - 2];
    let is_vertical = mode >= 18;
    // `line[size]` is the corner, after it the samples along the main direction follow, before it those from the other side.
    let mut line = [0u16; 97];
    let corner = 2 * size;
    let side = |i: usize| if is_vertical { border[corner - i] } else { border[corner + i] };
    if is_vertical {
        line[size..=3 * size].copy_from_slice(&border[corner..=corner + 2 * size]);
    } else {
        for (to, from) in line[size..=3 * size].iter_mut().zip(border[..=corner].iter().rev()) {
            *to = *from;
        }
    }
    if angle < 0 {
        let inverse = INVERSE[mode - 11];
        for i in 1..=(size as i32 * -angle) >> 5 {
            line[size - i as usize] = side(((-i * inverse + 128) >> 8) as usize);
        }
    }

    let mut block = [0u16; 32 * 32];
    for (y, to) in block.chunks_exact_mut(size).take(size).enumerate() {
        let position = (y as i32 + 1) * angle;
        let from = &line[(size as i32 + 1 + (position >> 5)) as usize..];
        let part = (position & 31) as u32;
        if part == 0 {
            to.copy_from_slice(&from[..size]);
        } else if bit_depth <= 10 {
            mix(to, from, part as u16);
        } else {
            for (to, pair) in to.iter_mut().zip(from.windows(2)) {
                *to = (((32 - part) * pair[0] as u32 + part * pair[1] as u32 + 16) >> 5) as u16;
            }
        }
    }
    if angle == 0 && has_edge {
        let max = (1 << bit_depth) - 1;
        for y in 0..size {
            let change = (side(y + 1) as i32 - border[corner] as i32) >> 1;
            block[y * size] = (line[size + 1] as i32 + change).clamp(0, max) as u16;
        }
    }
    if is_vertical {
        for (to, from) in out.chunks_mut(stride).zip(block.chunks_exact(size)).take(size) {
            to[..size].copy_from_slice(from);
        }
    } else {
        turn(out, stride, &block, size);
    }
}
