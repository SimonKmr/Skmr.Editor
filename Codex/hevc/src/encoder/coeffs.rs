//! Coding of coefficients, the counterpart to `crate::residual`.

use super::cabac::Sink;
use crate::contexts as ctx;
use crate::residual::ORDERED;
use crate::tables::{groups, positions, Order};

/// The order of the coefficients depends on the direction of the intra prediction in small blocks.
pub fn order(mode: Option<u8>, log2: usize, is_chroma: bool) -> Order {
    match mode {
        Some(6..=14) if log2 == 2 || (log2 == 3 && !is_chroma) => Order::Vertical,
        Some(22..=30) if log2 == 2 || (log2 == 3 && !is_chroma) => Order::Horizontal,
        _ => Order::Diagonal,
    }
}

/// First context for the flags whether coefficients are 0, for a block
#[inline]
pub fn significant_base(log2: usize, is_chroma: bool, order: Order) -> usize {
    let offset = match (is_chroma, log2) {
        (_, 2) => 0,
        (false, 3) => if order == Order::Diagonal { 9 } else { 15 },
        (false, _) => 21,
        (true, 3) => 9,
        (true, _) => 12,
    };
    ctx::SIGNIFICANT + offset + if is_chroma { 27 } else { 0 }
}

/// Prefix and number of bits after it, for one coordinate of the last coefficient
#[inline]
pub fn last_prefix(value: usize) -> (usize, u32) {
    if value < 4 {
        return (value, 0);
    }
    let log2 = value.ilog2();
    let half = value >> (log2 - 1) & 1;
    (2 * log2 as usize + half, log2 - 1)
}

/// Offset and shift of the contexts for the position of the last coefficient
#[inline]
pub fn last_contexts(log2: usize, is_chroma: bool) -> (usize, usize) {
    if is_chroma { (15, log2 - 2) } else { (3 * (log2 - 2) + ((log2 - 1) >> 2), (log2 + 1) >> 2) }
}

fn write_last(sink: &mut impl Sink, x: usize, y: usize, log2: usize, is_chroma: bool) {
    let (offset, shift) = last_contexts(log2, is_chroma);
    let parts = [last_prefix(x), last_prefix(y)];
    for (start, (prefix, _)) in [ctx::LAST_X, ctx::LAST_Y].into_iter().zip(parts) {
        for i in 0..prefix {
            sink.bin(start + offset + (i >> shift), true);
        }
        if prefix < 2 * log2 - 1 {
            sink.bin(start + offset + (prefix >> shift), false);
        }
    }
    for (value, (_, count)) in [x, y].into_iter().zip(parts) {
        if count > 0 {
            sink.bypass((value & ((1 << count) - 1)) as u32, count);
        }
    }
}

/// The part of a coefficient that is coded without contexts
#[inline]
fn write_remaining(sink: &mut impl Sink, value: u32, rice: u32) {
    let prefix = value >> rice;
    if prefix <= 3 {
        sink.bypass((1 << (prefix + 1)) - 2, prefix + 1);
        sink.bypass(value & ((1 << rice) - 1), rice);
        return;
    }
    let value = value - (2 << rice);
    let count = (value >> rice).ilog2();
    let prefix = count + 3;
    let rest = value - (1 << (count + rice));
    let (ones, length) = ((1u32 << (prefix + 1)) - 2, prefix + 1);
    if length > 16 {
        sink.bypass(ones >> 16, length - 16);
    }
    sink.bypass(ones & 0xffff, length.min(16));
    let length = count + rice;
    if length > 16 {
        sink.bypass(rest >> 16, length - 16);
    }
    sink.bypass(rest & 0xffff, length.min(16));
}

/// Length of what `write_remaining` writes, in bits
#[inline]
pub fn remaining_length(value: u32, rice: u32) -> u32 {
    let prefix = value >> rice;
    if prefix <= 3 {
        return prefix + 1 + rice;
    }
    2 * (prefix - 2).ilog2() + 4 + rice
}

/// Writes a block that has at least one coefficient.
pub fn write(sink: &mut impl Sink, coeffs: &[i16], log2: usize, is_chroma: bool, order: Order) {
    let size = 1usize << log2;
    let coeffs = &coeffs[..size * size];
    let scan = positions(order);
    let groups = groups(order, log2);
    // Which groups have coefficients, by their place with a gap after every line
    let per_line = size / 4;
    let mut coded = 0u128;
    let mut last_group = 0;
    for (index, &(x, y)) in groups.iter().enumerate() {
        let start = (y as usize * size + x as usize) * 4;
        if (0..4).any(|line| coeffs[start + line * size..][..4] != [0; 4]) {
            coded |= 1 << (y as usize * (per_line + 1) + x as usize);
            last_group = index;
        }
    }
    let base = significant_base(log2, is_chroma, order);
    let mut is_after_greater = false;
    for index in (0..=last_group).rev() {
        let (group_x, group_y) = (groups[index].0 as usize, groups[index].1 as usize);
        let bit = group_y * (per_line + 1) + group_x;
        let around = (coded >> (bit + 1) & 1) as usize | ((coded >> (bit + per_line + 1) & 1) as usize * 2);
        let is_coded = coded >> bit & 1 != 0;
        let is_inner = index > 0 && index < last_group;
        if is_inner {
            sink.bin(ctx::CODED_GROUP + (around > 0) as usize + if is_chroma { 2 } else { 0 }, is_coded);
            if !is_coded {
                continue;
            }
        }
        coded |= 1 << bit;

        let start = (group_y * size + group_x) * 4;
        let values: [i16; 16] = std::array::from_fn(|i| coeffs[start + scan[i].1 as usize * size + scan[i].0 as usize]);
        let mut next = 16;
        if index == last_group {
            next = values.iter().rposition(|&value| value != 0).unwrap_or(0);
            let (mut x, mut y) = (group_x * 4 + scan[next].0 as usize, group_y * 4 + scan[next].1 as usize);
            if order == Order::Vertical {
                std::mem::swap(&mut x, &mut y);
            }
            write_last(sink, x, y, log2, is_chroma);
        }
        let kind = if log2 == 2 { 4 } else { around };
        let offset = base + if !is_chroma && index > 0 { 3 } else { 0 };
        let table = &ORDERED[order as usize][kind];
        for i in (1..next).rev() {
            sink.bin(offset + table[i] as usize, values[i] != 0);
        }
        if next > 0 && !(is_inner && values[1..].iter().all(|&value| value == 0)) {
            let context = if index == 0 { ctx::SIGNIFICANT + if is_chroma { 27 } else { 0 } } else { offset + table[0] as usize };
            sink.bin(context, values[0] != 0);
        }

        // The other coefficients, the last one first
        let mut found = [(0usize, 0i32); 16];
        let mut count = 0;
        for i in (0..16).rev() {
            if values[i] != 0 {
                found[count] = (i, values[i] as i32);
                count += 1;
            }
        }
        if count == 0 {
            continue;
        }
        let found = &found[..count];
        let mut set = if index == 0 || is_chroma { 0 } else { 2 };
        if index != last_group && is_after_greater {
            set += 1;
        }
        let greater1 = ctx::GREATER1 + set * 4 + if is_chroma { 16 } else { 0 };
        let mut state = 1;
        let mut first_greater = None;
        for (i, &(_, value)) in found.iter().take(8).enumerate() {
            let is_greater = value.abs() > 1;
            sink.bin(greater1 + state, is_greater);
            if is_greater {
                state = 0;
                first_greater = first_greater.or(Some(i));
            } else if state > 0 && state < 3 {
                state += 1;
            }
        }
        is_after_greater = state == 0;
        if let Some(i) = first_greater {
            sink.bin(ctx::GREATER2 + set + if is_chroma { 4 } else { 0 }, found[i].1.abs() > 2);
        }
        let is_sign_hidden = found[0].0 - found[count - 1].0 > 3;
        let sign_count = count - is_sign_hidden as usize;
        let signs = found[..sign_count].iter().fold(0, |signs, &(_, value)| signs << 1 | (value < 0) as u32);
        sink.bypass(signs, sign_count as u32);
        let mut rice = 0;
        for (i, &(_, value)) in found.iter().enumerate() {
            let level = value.unsigned_abs();
            // The largest level that the flags can not express
            let limit = if i >= 8 { 1 } else if first_greater == Some(i) { 3 } else { 2 };
            if level >= limit {
                write_remaining(sink, level - limit, rice);
                if level > 3 << rice {
                    rice = (rice + 1).min(4);
                }
            }
        }
    }
}
