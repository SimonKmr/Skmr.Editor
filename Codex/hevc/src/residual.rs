//! Coefficients of the transform blocks.

use crate::contexts as ctx;
use crate::ctu::{Block, SliceDecoder};
use crate::tables::{groups, positions, Order, DIAGONAL_4, HORIZONTAL_4, VERTICAL_4};
use crate::transform;
use codex_common::Chroma;

/// QP of the chroma components for the one that was calculated from luma
pub fn chroma_qp(index: i32, chroma: Chroma) -> i32 {
    const TABLE: [i32; 14] = [29, 30, 31, 32, 33, 33, 34, 34, 35, 35, 36, 36, 37, 37];
    if chroma != Chroma::Yuv420 {
        return index.min(51);
    }
    match index {
        ..30 => index,
        30..=43 => TABLE[index as usize - 30],
        _ => index - 6,
    }
}

/// Contexts for `sig_coeff_flag` in a block of 4x4, by `y * 4 + x`
pub const CONTEXTS_4: [u8; 16] = [0, 1, 4, 5, 2, 3, 4, 5, 6, 6, 8, 8, 7, 7, 8, 8];

/// The same for larger blocks. First index is whether the groups to the right (1) and below (2) have coefficients.
const CONTEXTS: [[u8; 16]; 4] = [
    [2, 1, 1, 0, 1, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0],
    [2, 2, 2, 2, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0],
    [2, 1, 0, 0, 2, 1, 0, 0, 2, 1, 0, 0, 2, 1, 0, 0],
    [2; 16],
];

/// All of them by `Order` and the index in this order. The last of the five is for blocks of 4x4.
pub static ORDERED: [[[u8; 16]; 5]; 3] = {
    let scans = [&DIAGONAL_4, &HORIZONTAL_4, &VERTICAL_4];
    let mut out = [[[0; 16]; 5]; 3];
    let mut i = 0;
    while i < 3 * 5 * 16 {
        let (order, kind, index) = (i / 80, i / 16 % 5, i % 16);
        let (x, y) = scans[order][index];
        let place = y as usize * 4 + x as usize;
        out[order][kind][index] = if kind == 4 { CONTEXTS_4[place] } else { CONTEXTS[kind][place] };
        i += 1;
    }
    out
};

const LEVEL_SCALE: [i64; 6] = [40, 45, 51, 57, 64, 72];

impl SliceDecoder<'_> {
    /// Reads the coefficients of a transform block and adds the result to the picture. The position is in samples of the component.
    pub fn residual(&mut self, block: &Block, component: usize, x: usize, y: usize, log2: u32, mode: u8) {
        let is_chroma = component > 0;
        let bit_depth = self.sps.bit_depth;
        let is_skipped = self.pps.transform_skip && !block.is_lossless && log2 == 2 && self.cabac.bin(ctx::TRANSFORM_SKIP + is_chroma as usize);
        let mut order = Order::Diagonal;
        if block.is_intra && (log2 == 2 || (log2 == 3 && (!is_chroma || self.sps.chroma == Chroma::Yuv444))) {
            order = match mode {
                6..=14 => Order::Vertical,
                22..=30 => Order::Horizontal,
                _ => Order::Diagonal,
            };
        }
        let (mut last_x, mut last_y) = self.last_position(log2, is_chroma);
        if order == Order::Vertical {
            std::mem::swap(&mut last_x, &mut last_y);
        }

        let qp = if is_chroma { self.chroma_qp[component - 1] } else { self.qp + 6 * (bit_depth as i32 - 8) };
        let scale = LEVEL_SCALE[(qp % 6) as usize] << (qp / 6);
        let shift = bit_depth + log2 - 5;
        let round = 1i64 << (shift - 1);
        let factors = self.scaling.map(|scaling| scaling.factors(log2 as usize, component, !block.is_intra));

        let scan = positions(order);
        let groups = groups(order, log2 as usize);
        let last_group = groups.iter().position(|&group| group == ((last_x >> 2) as u8, (last_y >> 2) as u8)).unwrap_or(0);
        let last_index = scan.iter().position(|&position| position == ((last_x & 3) as u8, (last_y & 3) as u8)).unwrap_or(0);

        let groups_per_line = 1usize << (log2 - 2);
        // One bit for every group that has coefficients, with a gap after every line
        let mut coded_groups = 0u128;
        let significant = ctx::SIGNIFICANT + if is_chroma { 27 } else { 0 };
        let mut is_after_greater = false;
        let contexts = &mut self.cabac.contexts.0;
        let mut engine = self.cabac.engine;
        let (mut columns, mut rows) = (0, 0);

        for index in (0..=last_group).rev() {
            let (group_x, group_y) = (groups[index].0 as usize, groups[index].1 as usize);
            let bit = group_y * (groups_per_line + 1) + group_x;
            let around = (coded_groups >> (bit + 1) & 1) as usize | ((coded_groups >> (bit + groups_per_line + 1) & 1) as usize * 2);
            let is_inner = index > 0 && index < last_group;
            if is_inner && !engine.bin(&mut contexts[ctx::CODED_GROUP + (around > 0) as usize + if is_chroma { 2 } else { 0 }]) {
                continue;
            }
            coded_groups |= 1 << bit;

            // Which coefficients are not 0
            let mut found = [0u8; 16];
            let mut count = 0;
            let mut next = 16;
            if index == last_group {
                found[0] = last_index as u8;
                count = 1;
                next = last_index;
            }
            let kind = if log2 == 2 { 4 } else { around };
            let offset = match (is_chroma, log2) {
                (_, 2) => 0,
                (false, 3) => if order == Order::Diagonal { 9 } else { 15 },
                (false, _) => 21,
                (true, 3) => 9,
                (true, _) => 12,
            };
            let offset = significant + offset + if !is_chroma && index > 0 { 3 } else { 0 };
            let table = &ORDERED[order as usize][kind];
            let group_contexts: &mut [u8; 16] = (&mut contexts[offset..offset + 16]).try_into().unwrap();
            for i in (1..next).rev() {
                let is_found = engine.bin(&mut group_contexts[table[i & 15] as usize & 15]);
                found[count & 15] = i as u8;
                count += is_found as usize;
            }
            if next > 0 {
                let context = if index == 0 { significant } else { offset + table[0] as usize };
                if (is_inner && count == 0) || engine.bin(&mut contexts[context]) {
                    found[count & 15] = 0;
                    count += 1;
                }
            }
            if count == 0 {
                continue;
            }
            let found = &found[..count.min(16)];
            let count = found.len();

            // How large they are
            let mut levels = [1i32; 16];
            let mut set = if index == 0 || is_chroma { 0 } else { 2 };
            if index != last_group && is_after_greater {
                set += 1;
            }
            let greater1 = ctx::GREATER1 + set * 4 + if is_chroma { 16 } else { 0 };
            let mut state = 1;
            let mut first_greater = None;
            let greater1: &mut [u8; 4] = (&mut contexts[greater1..greater1 + 4]).try_into().unwrap();
            for (i, level) in levels[..count.min(8)].iter_mut().enumerate() {
                if engine.bin(&mut greater1[state & 3]) {
                    *level = 2;
                    state = 0;
                    if first_greater.is_none() {
                        first_greater = Some(i);
                    }
                } else if state > 0 && state < 3 {
                    state += 1;
                }
            }
            is_after_greater = state == 0;
            if let Some(i) = first_greater {
                levels[i] += engine.bin(&mut contexts[ctx::GREATER2 + set + if is_chroma { 4 } else { 0 }]) as i32;
            }
            let is_sign_hidden = self.pps.sign_hiding && !block.is_lossless && found[0] - found[count - 1] > 3;
            let sign_count = count - is_sign_hidden as usize;
            let signs = engine.bypass_bits(sign_count as u32) << (32 - sign_count);

            let mut rice = 0;
            let mut sum = 0;
            for (i, level) in levels[..count].iter_mut().enumerate() {
                // The largest value that could be reached without the remaining part
                let limit = if i >= 8 { 1 } else if first_greater == Some(i) { 3 } else { 2 };
                if *level == limit {
                    let rest = engine.remaining(rice);
                    *level = level.saturating_add(rest);
                    if *level > 3 << rice {
                        rice = (rice + 1).min(4);
                    }
                }
                sum ^= *level;
            }
            if is_sign_hidden && sum & 1 != 0 {
                levels[count - 1] = -levels[count - 1];
            }

            for (i, (&position, &level)) in found.iter().zip(&levels).enumerate() {
                let level = if signs << i >> 31 != 0 { -level } else { level };
                let (px, py) = scan[position as usize & 15];
                let (cx, cy) = (group_x * 4 + px as usize, group_y * 4 + py as usize);
                let place = (cy << log2) + cx;
                let value = if block.is_lossless {
                    level as i64
                } else {
                    let factor = factors.map_or(16, |factors| factors[place] as i64);
                    (level as i64 * factor * scale + round) >> shift
                };
                self.coeffs[place & 1023] = value.clamp(-32768, 32767) as i16;
            }
            columns = columns.max(group_x * 4 + 4);
            rows = rows.max(group_y * 4 + 4);
        }

        self.cabac.engine = engine;
        self.is_damaged |= engine.is_damaged;

        let size = 1usize << log2;
        let stride = self.work.stride[component];
        let plane = &mut self.work.planes[component][y * stride + x..];
        let is_dst = log2 == 2 && block.is_intra && !is_chroma;
        if block.is_lossless || is_skipped || is_dst {
            let coeffs = &mut self.coeffs[..size * size];
            if is_skipped {
                transform::skip(coeffs, bit_depth);
            } else if !block.is_lossless {
                transform::dst(coeffs, bit_depth);
            }
            transform::add(plane, stride, coeffs, size, bit_depth);
            coeffs.fill(0);
        } else if last_x == 0 && last_y == 0 {
            transform::dc(self.coeffs[0], plane, stride, size, bit_depth);
            self.coeffs[0] = 0;
        } else {
            let coeffs = transform::Coeffs { values: &self.coeffs, log2, columns, rows };
            transform::dct(&coeffs, &mut self.middle, plane, stride, bit_depth);
            for line in self.coeffs.chunks_exact_mut(size).take(rows) {
                line[..columns].chunks_exact_mut(4).for_each(|part| part.fill(0));
            }
        }
    }

    fn last_position(&mut self, log2: u32, is_chroma: bool) -> (u32, u32) {
        let (offset, shift) = if is_chroma { (15, log2 - 2) } else { (3 * (log2 - 2) + ((log2 - 1) >> 2), (log2 + 1) >> 2) };
        let mut prefix = |start: usize| {
            let mut value = 0;
            while value < 2 * log2 - 1 && self.cabac.bin(start + (offset + (value >> shift)) as usize) {
                value += 1;
            }
            value
        };
        let prefixes = [prefix(ctx::LAST_X), prefix(ctx::LAST_Y)];
        let [x, y] = prefixes.map(|prefix| {
            if prefix < 4 {
                return prefix;
            }
            let count = (prefix >> 1) - 1;
            ((2 + (prefix & 1)) << count) + self.cabac.bypass_bits(count)
        });
        (x, y)
    }
}
