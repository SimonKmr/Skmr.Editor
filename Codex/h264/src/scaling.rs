//! Scaling matrices, with which the coefficients are multiplied.

use crate::bits::Bits;
use crate::tables::{ZIGZAG_4X4, ZIGZAG_8X8};

/// Matrices in the order of the specification: Y, Cb and Cr for intra, then for inter, and with 8x8 always intra and inter for Y, Cb and Cr.
/// The values are stored line by line.
#[derive(Clone)]
pub struct Lists {
    pub four: [[u8; 16]; 6],
    pub eight: [[u8; 64]; 6],
}

pub static FLAT: Lists = Lists { four: [[16; 16]; 6], eight: [[16; 64]; 6] };

/// Used where the video says so, or when a list is missing in the first set
pub static DEFAULT: Lists = Lists {
    four: [INTRA_4X4, INTRA_4X4, INTRA_4X4, INTER_4X4, INTER_4X4, INTER_4X4],
    eight: [INTRA_8X8, INTER_8X8, INTRA_8X8, INTER_8X8, INTRA_8X8, INTER_8X8],
};

const INTRA_4X4: [u8; 16] = [6, 13, 20, 28, 13, 20, 28, 32, 20, 28, 32, 37, 28, 32, 37, 42];
const INTER_4X4: [u8; 16] = [10, 14, 20, 24, 14, 20, 24, 27, 20, 24, 27, 30, 24, 27, 30, 34];
#[rustfmt::skip]
const INTRA_8X8: [u8; 64] = [
    6, 10, 13, 16, 18, 23, 25, 27, 10, 11, 16, 18, 23, 25, 27, 29, 13, 16, 18, 23, 25, 27, 29, 31, 16, 18, 23, 25, 27, 29, 31, 33,
    18, 23, 25, 27, 29, 31, 33, 36, 23, 25, 27, 29, 31, 33, 36, 38, 25, 27, 29, 31, 33, 36, 38, 40, 27, 29, 31, 33, 36, 38, 40, 42,
];
#[rustfmt::skip]
const INTER_8X8: [u8; 64] = [
    9, 13, 15, 17, 19, 21, 22, 24, 13, 13, 17, 19, 21, 22, 24, 25, 15, 17, 19, 21, 22, 24, 25, 27, 17, 19, 21, 22, 24, 25, 27, 28,
    19, 21, 22, 24, 25, 27, 28, 30, 21, 22, 24, 25, 27, 28, 30, 32, 22, 24, 25, 27, 28, 30, 32, 33, 24, 25, 27, 28, 30, 32, 33, 35,
];

/// Reads `count` lists. The first one of every kind is taken from `fallback` if it is missing, the others from the one before.
pub fn parse(bits: &mut Bits, count: usize, fallback: &Lists) -> Lists {
    let mut lists = fallback.clone();
    for i in 0..6 {
        if i < count && bits.flag() {
            lists.four[i] = list(bits, &ZIGZAG_4X4).unwrap_or(DEFAULT.four[i]);
        } else if i % 3 != 0 {
            lists.four[i] = lists.four[i - 1];
        }
    }
    for i in 0..6 {
        if i + 6 < count && bits.flag() {
            lists.eight[i] = list(bits, &ZIGZAG_8X8).unwrap_or(DEFAULT.eight[i]);
        } else if i > 1 {
            lists.eight[i] = lists.eight[i - 2];
        }
    }
    lists
}

/// None for the default list
fn list<const N: usize>(bits: &mut Bits, scan: &[u8; N]) -> Option<[u8; N]> {
    let mut out = [0; N];
    let (mut last, mut next) = (8, 8);
    for (i, &position) in scan.iter().enumerate() {
        if next != 0 {
            next = bits.se().wrapping_add(last) & 255;
            if i == 0 && next == 0 {
                return None;
            }
        }
        if next != 0 {
            last = next;
        }
        out[position as usize] = last as u8;
    }
    Some(out)
}

/// Factors for all quantizers, already shifted by the part of the quantizer that doubles the result every 6 steps.
pub struct Factors {
    /// By list and quantizer
    pub four: [Vec<[i32; 16]>; 6],
    pub eight: [Vec<[i32; 64]>; 6],
}

impl Factors {
    pub fn new(lists: &Lists, bit_depth: u32) -> Self {
        let count = 52 + 6 * (bit_depth as usize - 8);
        Factors {
            four: std::array::from_fn(|list| {
                (0..count).map(|qp| std::array::from_fn(|i| (lists.four[list][i] as i32 * normal_4x4(qp % 6, i)) << (qp / 6))).collect()
            }),
            eight: std::array::from_fn(|list| {
                (0..count).map(|qp| std::array::from_fn(|i| (lists.eight[list][i] as i32 * normal_8x8(qp % 6, i)) << (qp / 6))).collect()
            }),
        }
    }
}

fn normal_4x4(remainder: usize, i: usize) -> i32 {
    const FACTORS: [[i32; 3]; 6] = [[10, 16, 13], [11, 18, 14], [13, 20, 16], [14, 23, 18], [16, 25, 20], [18, 29, 23]];
    let (x, y) = (i % 4, i / 4);
    FACTORS[remainder][match (x % 2, y % 2) {
        (0, 0) => 0,
        (1, 1) => 1,
        _ => 2,
    }]
}

fn normal_8x8(remainder: usize, i: usize) -> i32 {
    const FACTORS: [[i32; 6]; 6] = [
        [20, 18, 32, 19, 25, 24],
        [22, 19, 35, 21, 28, 26],
        [26, 23, 42, 24, 33, 31],
        [28, 25, 45, 26, 35, 33],
        [32, 28, 51, 30, 40, 38],
        [36, 32, 58, 34, 46, 43],
    ];
    let (x, y) = (i % 8, i / 8);
    FACTORS[remainder][match (x % 4, y % 4) {
        (0, 0) => 0,
        (1 | 3, 1 | 3) => 1,
        (2, 2) => 2,
        (0, 1 | 3) | (1 | 3, 0) => 3,
        (0, 2) | (2, 0) => 4,
        _ => 5,
    }]
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn missing_lists() {
        // Only the first list is there and uses the default, then one with the value 9 everywhere: 1 000010001, 1 010 followed by 1 for no change
        let mut bits = Bits::new(&[0b1000_0100, 0b0110_1011, 0xff, 0xff, 0xff, 0, 0, 0, 0]);
        let lists = parse(&mut bits, 6, &FLAT);
        assert_eq!(lists.four[0], INTRA_4X4);
        assert_eq!(lists.four[1], [9; 16]);
        assert_eq!(lists.eight[0], [16; 64]);
    }
}
