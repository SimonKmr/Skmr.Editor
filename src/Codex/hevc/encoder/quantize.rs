//! Decides which levels the coefficients get. Every level is a compromise between its error and its length in bits.

use super::cabac::{length, BIT};
use super::coeffs::{last_contexts, last_prefix, remaining_length, significant_base};
use crate::contexts::{self as ctx, Contexts};
use crate::residual::ORDERED;
use crate::simd::wide;
use crate::tables::{groups, positions, Order};
use crate::transform::{self, Coeffs, Middle};

const LEVEL_SCALE: [i32; 6] = [40, 45, 51, 57, 64, 72];

/// Quantizer for one component
#[derive(Clone, Copy, Debug)]
pub struct Quantizer {
    /// With the offset for the bit depth
    qp: i32,
    bit_depth: u32,
    /// Price of a bit in squared errors of the samples, divided by the square of the quantizer step and by `BIT`
    price: f32,
    /// Square of the quantizer step
    pub square: f64,
}

/// Block of coefficients that has to be quantized
#[derive(Clone, Copy)]
pub struct Shape {
    pub log2: usize,
    pub is_chroma: bool,
    pub order: Order,
}

/// State of the contexts for the levels in a group
struct LevelLengths {
    greater1: [[u32; 2]; 4],
    greater2: [u32; 2],
}

impl LevelLengths {
    fn new(contexts: &Contexts, set: usize, is_chroma: bool) -> Self {
        let first = ctx::GREATER1 + set * 4 + if is_chroma { 16 } else { 0 };
        let second = ctx::GREATER2 + set + if is_chroma { 4 } else { 0 };
        LevelLengths {
            greater1: std::array::from_fn(|i| [false, true].map(|value| length(contexts, first + i, value))),
            greater2: [false, true].map(|value| length(contexts, second, value)),
        }
    }
}

/// Prices of the coefficients of a block, kept because it takes time to clear them
pub struct Prices {
    gains: [f32; 1024],
    flags: [f32; 1024],
}

impl Prices {
    pub fn new() -> Box<Self> {
        Box::new(Prices { gains: [0.0; 1024], flags: [0.0; 1024] })
    }
}

/// What was coded in a group so far
#[derive(Clone, Copy)]
struct Progress {
    count: usize,
    state: usize,
    has_greater: bool,
    rice: u32,
}

impl Progress {
    /// Length of a level that is not 0, with its sign
    #[inline]
    fn length(&self, lengths: &LevelLengths, level: u32) -> u32 {
        if self.count >= 8 {
            return (1 + remaining_length(level - 1, self.rice)) * BIT;
        }
        let bits = BIT + lengths.greater1[self.state][(level > 1) as usize];
        match level {
            1 => bits,
            2 if !self.has_greater => bits + lengths.greater2[0],
            _ if !self.has_greater => bits + lengths.greater2[1] + remaining_length(level - 3, self.rice) * BIT,
            _ => bits + remaining_length(level - 2, self.rice) * BIT,
        }
    }

    #[inline]
    fn add(&mut self, level: u32) {
        let limit = if self.count >= 8 { 1 } else if self.has_greater { 2 } else { 3 };
        if level >= limit && level > 3 << self.rice {
            self.rice = (self.rice + 1).min(4);
        }
        if self.count < 8 {
            if level > 1 {
                self.state = 0;
                self.has_greater = true;
            } else if self.state > 0 && self.state < 3 {
                self.state += 1;
            }
        }
        self.count += 1;
    }
}

impl Quantizer {
    /// `lambda` is the price of a bit in squared errors.
    pub fn new(qp: i32, bit_depth: u32, lambda: f64) -> Self {
        let qp = qp + 6 * (bit_depth as i32 - 8);
        let step = 2f64.powf((qp - 4) as f64 / 6.0);
        Quantizer { qp, bit_depth, price: (lambda / (step * step) / BIT as f64) as f32, square: step * step }
    }

    /// Distance of two levels in units of the coefficients
    fn step(&self, log2: usize) -> f32 {
        let scale = (LEVEL_SCALE[(self.qp % 6) as usize] << (self.qp / 6)) as f32;
        scale * 2f32.powi(9 - self.bit_depth as i32 - log2 as i32)
    }

    /// Writes the levels. Returns the squared error plus the price of the bits. It is calculated with the coefficients only, because the
    /// matrices are not exactly orthogonal, and compared with the error of the samples this would be a large difference.
    /// There is no result if all levels are 0.
    pub fn quantize(&self, contexts: &Contexts, values: &[i16; 1024], levels: &mut [i16], shape: Shape, memory: &mut Prices) -> Option<f64> {
        let Shape { log2, is_chroma, order } = shape;
        let size = 1usize << log2;
        let levels = &mut levels[..size * size];
        levels.fill(0);
        let step = self.step(log2);
        let inverse = 1.0 / step;
        let price = self.price;
        // Smaller coefficients always become 0
        let limit = (step * 0.5).ceil().min(32767.0) as i16;
        let scan = positions(order);
        let groups = groups(order, log2);
        let mut mask = 0;
        large_groups(values, size, limit, &mut mask);
        let is_empty = |&(x, y): &(u8, u8)| mask >> (y * 8 + x) & 1 == 0;
        let last_group = groups.iter().rposition(|group| !is_empty(group))?;

        let per_line = size / 4;
        let mut coded = 0u128;
        let base = significant_base(log2, is_chroma, order);
        let mut is_after_greater = false;
        // Price of everything compared to a block without coefficients
        let mut total = 0f32;
        // For every coefficient what it saves, without the flag that it exists, and the price of this flag
        let Prices { gains, flags } = memory;

        for index in (0..=last_group).rev() {
            let (group_x, group_y) = (groups[index].0 as usize, groups[index].1 as usize);
            let bit = group_y * (per_line + 1) + group_x;
            let around = (coded >> (bit + 1) & 1) as usize | ((coded >> (bit + per_line + 1) & 1) as usize * 2);
            let group_context = ctx::CODED_GROUP + (around > 0) as usize + if is_chroma { 2 } else { 0 };
            let is_inner = index > 0 && index < last_group;
            if is_inner && is_empty(&groups[index]) {
                gains[index * 16..][..16].fill(0.0);
                flags[index * 16..][..16].fill(0.0);
                total += price * length(contexts, group_context, false) as f32;
                continue;
            }
            let start = (group_y * size + group_x) * 4;
            let mut set = if index == 0 || is_chroma { 0 } else { 2 };
            if index != last_group && is_after_greater {
                set += 1;
            }
            let lengths = LevelLengths::new(contexts, set, is_chroma);
            let kind = if log2 == 2 { 4 } else { around };
            let offset = base + if !is_chroma && index > 0 { 3 } else { 0 };
            let table = &ORDERED[order as usize][kind];
            let mut progress = Progress { count: 0, state: 1, has_greater: false, rice: 0 };
            let mut group_total = 0f32;
            let gains = &mut gains[index * 16..][..16];
            let flags = &mut flags[index * 16..][..16];
            gains.fill(0.0);
            flags.fill(0.0);
            for i in (0..16).rev() {
                let place = start + scan[i].1 as usize * size + scan[i].0 as usize;
                let value = (values[place] as f32).abs() * inverse;
                let largest = (value + 0.5) as u32;
                let is_begun = index < last_group || progress.count > 0;
                if largest == 0 && !is_begun {
                    continue;
                }
                let context = if index == 0 && i == 0 { ctx::SIGNIFICANT + if is_chroma { 27 } else { 0 } } else { offset + table[i] as usize };
                let zero = price * length(contexts, context, false) as f32;
                if largest == 0 {
                    flags[i] = zero;
                    group_total += zero;
                    continue;
                }
                // The last coefficient has no flag
                let one = if is_begun { price * length(contexts, context, true) as f32 } else { 0.0 };
                let zero = if is_begun { zero } else { 0.0 };
                let mut best = (zero, 0, 0.0);
                for level in [largest, largest - 1] {
                    if level == 0 {
                        break;
                    }
                    let error = value - level as f32;
                    let gain = error * error - value * value + price * progress.length(&lengths, level) as f32;
                    if gain + one < best.0 {
                        best = (gain + one, level, gain);
                    }
                }
                group_total += best.0;
                if best.1 == 0 {
                    flags[i] = zero;
                    continue;
                }
                levels[place] = if values[place] < 0 { -(best.1.min(32768) as i32) as i16 } else { best.1.min(32767) as i16 };
                gains[i] = best.2;
                flags[i] = one;
                progress.add(best.1);
            }
            let has_levels = progress.count > 0;
            if is_inner {
                let flag = |value: bool| price * length(contexts, group_context, value) as f32;
                if !has_levels || flag(false) <= group_total + flag(true) {
                    total += flag(false);
                    gains.fill(0.0);
                    flags.fill(0.0);
                    for line in 0..4 {
                        levels[start + line * size..][..4].fill(0);
                    }
                    continue;
                }
                group_total += flag(true);
            }
            if has_levels || index == 0 {
                coded |= 1 << bit;
                is_after_greater = progress.state == 0;
            }
            total += group_total;
        }

        // Find the best place for the last coefficient. Those behind it are removed.
        let (last_offset, last_shift) = last_contexts(log2, is_chroma);
        let last_length = |mut x: usize, mut y: usize| {
            if order == Order::Vertical {
                std::mem::swap(&mut x, &mut y);
            }
            let mut bits = 0;
            for (start, value) in [(ctx::LAST_X, x), (ctx::LAST_Y, y)] {
                let (prefix, count) = last_prefix(value);
                bits += (0..prefix).map(|i| length(contexts, start + last_offset + (i >> last_shift), true)).sum::<u32>() + count * BIT;
                if prefix < 2 * log2 - 1 {
                    bits += length(contexts, start + last_offset + (prefix >> last_shift), false);
                }
            }
            price * bits as f32
        };
        let mut best = (0f32, None);
        'search: for index in (0..=last_group).rev() {
            let start = (groups[index].1 as usize * size + groups[index].0 as usize) * 4;
            for i in (0..16).rev() {
                let (x, y) = (scan[i].0 as usize, scan[i].1 as usize);
                let place = index * 16 + i;
                let level = levels[start + y * size + x];
                if level != 0 {
                    let price = total - flags[place] + last_length(groups[index].0 as usize * 4 + x, groups[index].1 as usize * 4 + y);
                    if price < best.0 {
                        best = (price, Some(place));
                    }
                    if level.unsigned_abs() > 1 {
                        break 'search;
                    }
                }
                total -= gains[place] + flags[place];
            }
        }
        let Some(last) = best.1 else {
            levels.fill(0);
            return None;
        };
        for place in last + 1..(last_group + 1) * 16 {
            let group = groups[place / 16];
            let (x, y) = scan[place % 16];
            levels[(group.1 as usize * 4 + y as usize) * size + group.0 as usize * 4 + x as usize] = 0;
        }
        let change = best.0 + self.hide_signs(values, levels, shape, last, inverse);
        let mut squares = 0;
        square_sum(&values[..size * size], &mut squares);
        Some((squares as f64 * (inverse as f64).powi(2) + change as f64) * self.square)
    }

    /// The sign of the first coefficient in a group is not coded, but it has to be the same as the parity of the sum.
    fn hide_signs(&self, values: &[i16; 1024], levels: &mut [i16], shape: Shape, last: usize, inverse: f32) -> f32 {
        let size = 1usize << shape.log2;
        let scan = positions(shape.order);
        let bit = self.price * BIT as f32;
        let mut total = 0.0;
        for (index, group) in groups(shape.order, shape.log2)[..=last / 16].iter().enumerate() {
            let start = (group.1 as usize * size + group.0 as usize) * 4;
            let places: [usize; 16] = std::array::from_fn(|i| start + scan[i].1 as usize * size + scan[i].0 as usize);
            let is_used = |&i: &usize| levels[places[i]] != 0;
            let Some(first) = (0..16).find(is_used) else { continue };
            let end = (0..16).rev().find(is_used).unwrap_or(first);
            let sum = places.iter().fold(0u32, |sum, &place| sum.wrapping_add(levels[place].unsigned_abs() as u32));
            if end - first <= 3 {
                continue;
            }
            total -= bit;
            if (sum & 1 != 0) == (levels[places[first]] < 0) {
                continue;
            }
            let mut best = (f32::MAX, first, 1);
            // Only what does not change which one is the first and the last
            for i in first..=if index == last / 16 { end } else { 15 } {
                let value = (values[places[i]] as f32).abs() * inverse;
                let level = levels[places[i]].unsigned_abs() as f32;
                let error = value - level;
                let up = 1.0 - 2.0 * error + if level == 0.0 { 5.0 * bit } else { bit };
                if up < best.0 && level < 32767.0 {
                    best = (up, i, 1);
                }
                let down = 1.0 + 2.0 * error - if level == 1.0 { 4.0 * bit } else { bit };
                if down < best.0 && level > if i == first || i == end { 1.0 } else { 0.0 } {
                    best = (down, i, -1);
                }
            }
            let place = places[best.1];
            let is_negative = if levels[place] != 0 { levels[place] < 0 } else { values[place] < 0 };
            levels[place] += if is_negative { -best.2 } else { best.2 };
            total += best.0;
        }
        total
    }

    #[allow(clippy::too_many_arguments)]
    /// Calculates the difference from the levels and adds it to the samples. `values` is only used as memory.
    pub fn restore(&self, levels: &[i16], shape: Shape, is_dst: bool, values: &mut [i16; 1024], middle: &mut Middle, plane: &mut [u16], stride: usize) {
        let log2 = shape.log2;
        let size = 1usize << log2;
        let scale = (LEVEL_SCALE[(self.qp % 6) as usize] as i64) << (self.qp / 6) << 4;
        let shift = self.bit_depth + log2 as u32 - 5;
        let round = 1i64 << (shift - 1);
        let (mut columns, mut rows) = (0, 0);
        for (y, line) in levels[..size * size].chunks_exact(size).enumerate() {
            let out = &mut values[y * size..][..size];
            out.fill(0);
            for (x, group) in line.chunks_exact(4).enumerate() {
                if *group == [0; 4] {
                    continue;
                }
                columns = columns.max(x * 4 + 4);
                rows = y + 1;
                for (out, &level) in out[x * 4..].iter_mut().zip(group) {
                    *out = ((level as i64 * scale + round) >> shift).clamp(-32768, 32767) as i16;
                }
            }
        }
        let bit_depth = self.bit_depth;
        if is_dst {
            transform::dst(&mut values[..16], bit_depth);
            transform::add(plane, stride, &values[..16], 4, bit_depth);
        } else if rows == 1 && columns == 4 && levels[1..4] == [0; 3] {
            transform::dc(values[0], plane, stride, size, bit_depth);
        } else {
            let coeffs = Coeffs { values, log2: log2 as u32, columns, rows: rows.next_multiple_of(4) };
            transform::dct(&coeffs, middle, plane, stride, bit_depth);
        }
    }
}

wide! {
    pub fn square_sum(values: &[i16], out: &mut u64) {
        *out = values.iter().map(|&value| (value as i32 * value as i32) as u32 as u64).sum();
    }
}

wide! {
    /// One bit for every group of 4x4, whether one of its coefficients is large enough
    pub fn large_groups(values: &[i16; 1024], size: usize, limit: i16, out: &mut u64) {
        for (y, lines) in values[..size * size].chunks_exact(4 * size).enumerate() {
            let mut largest = [0i16; 32];
            for line in lines.chunks_exact(size) {
                for (largest, &value) in largest.iter_mut().zip(line) {
                    *largest = (*largest).max(value.saturating_abs());
                }
            }
            for (x, group) in largest[..size].chunks_exact(4).enumerate() {
                let is_large = group[0].max(group[1]).max(group[2]).max(group[3]) >= limit;
                *out |= (is_large as u64) << (y * 8 + x);
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::super::cabac::{Estimate, Writer};
    use super::super::coeffs;
    use super::*;
    use crate::slice::SliceType;

    #[test]
    fn signs_are_hidden() {
        let contexts = Contexts::new(SliceType::I, false, 30);
        for (log2, order) in [(2, Order::Horizontal), (3, Order::Vertical), (4, Order::Diagonal), (5, Order::Diagonal)] {
            let size = 1usize << log2;
            for amplitude in [100, 1000, 20000] {
                let mut values = [0i16; 1024];
                for (i, value) in values[..size * size].iter_mut().enumerate() {
                    let distance = (i % size + i / size + 1) as i32;
                    *value = ((i as i32 * 7919 % (2 * amplitude + 1) - amplitude) / distance) as i16;
                }
                let mut levels = [0; 1024];
                let shape = Shape { log2, is_chroma: false, order };
                assert!(Quantizer::new(10, 8, 0.3).quantize(&contexts, &values, &mut levels, shape, &mut Prices::new()).is_some());
                for (group_x, group_y) in groups(order, log2) {
                    let level = |&(x, y): &(u8, u8)| levels[(group_y * 4 + y) as usize * size + (group_x * 4 + x) as usize] as i32;
                    let group: Vec<i32> = positions(order).iter().map(level).collect();
                    let Some(first) = group.iter().position(|&level| level != 0) else { continue };
                    let last = group.iter().rposition(|&level| level != 0).unwrap();
                    let sum: i32 = group.iter().map(|level| level.abs()).sum();
                    assert!(last - first <= 3 || (sum % 2 == 1) == (group[first] < 0));
                }
                let mut estimate = Estimate::new(&contexts);
                coeffs::write(&mut estimate, &levels, log2, false, order);
                let mut writer = Writer::new(contexts.clone());
                coeffs::write(&mut writer, &levels, log2, false, order);
                let bits = writer.finish().len() as f32 * 8.0;
                let estimate = estimate.bits as f32 / BIT as f32;
                assert!((estimate - bits).abs() < bits * 0.25 + 16.0, "{estimate} {bits}");
            }
        }
    }
}
