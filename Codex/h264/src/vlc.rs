//! Codes with variable length for coefficients, tables 9-5 and 9-7 to 9-10.

use crate::bits::Bits;
use codex_common::{Error, Result};

/// Value and length of a code. The first index is the number of zeros at its beginning, the second one the 3 bits after the first 1.
/// No code has more bits after that. A length of 0 is not a code.
pub struct Table([[(u8, u8); 8]; 16]);

impl Table {
    /// The values are the positions of the codes, where a length of 0 is a gap.
    const fn new<const N: usize>(lengths: &[u8; N], codes: &[u8; N]) -> Table {
        let mut out = [[(0, 0); 8]; 16];
        let mut value = 0;
        while value < N {
            let (length, code) = (lengths[value] as usize, codes[value] as usize);
            let entry = (value as u8, length as u8);
            if length > 0 && code == 0 {
                // Only zeros
                let mut i = length * 8;
                while i < 128 {
                    out[i / 8][i % 8] = entry;
                    i += 1;
                }
            } else if length > 0 {
                let size = 8 - (code as u8).leading_zeros() as usize;
                let free = 4 - size;
                let mut i = 0;
                while i < 1 << free {
                    out[length - size][((code << free) & 7) + i] = entry;
                    i += 1;
                }
            }
            value += 1;
        }
        Table(out)
    }

    #[inline]
    pub fn read(&self, bits: &mut Bits) -> Result<u32> {
        let word = bits.peek();
        let zeros = word.leading_zeros().min(15);
        let (value, length) = self.0[zeros as usize][(word << (zeros + 1) >> 29) as usize];
        if length == 0 {
            return Err(Error::Invalid("a code for coefficients does not exist"));
        }
        bits.skip(length as u32);
        Ok(value as u32)
    }
}

/// Number of coefficients * 4 + number of ones at the end. The table depends on the number of coefficients in the blocks around it.
#[rustfmt::skip]
pub static COUNTS: [Table; 3] = [
    Table::new(
        &[
            1, 0, 0, 0, 6, 2, 0, 0, 8, 6, 3, 0, 9, 8, 7, 5, 10, 9, 8, 6, 11, 10, 9, 7, 13, 11, 10, 8, 13, 13, 11, 9, 13, 13, 13, 10,
            14, 14, 13, 11, 14, 14, 14, 13, 15, 15, 14, 14, 15, 15, 15, 14, 16, 15, 15, 15, 16, 16, 16, 15, 16, 16, 16, 16, 16, 16, 16, 16,
        ],
        &[
            1, 0, 0, 0, 5, 1, 0, 0, 7, 4, 1, 0, 7, 6, 5, 3, 7, 6, 5, 3, 7, 6, 5, 4, 15, 6, 5, 4, 11, 14, 5, 4, 8, 10, 13, 4,
            15, 14, 9, 4, 11, 10, 13, 12, 15, 14, 9, 12, 11, 10, 13, 8, 15, 1, 9, 12, 11, 14, 13, 8, 7, 10, 9, 12, 4, 6, 5, 8,
        ],
    ),
    Table::new(
        &[
            2, 0, 0, 0, 6, 2, 0, 0, 6, 5, 3, 0, 7, 6, 6, 4, 8, 6, 6, 4, 8, 7, 7, 5, 9, 8, 8, 6, 11, 9, 9, 6, 11, 11, 11, 7,
            12, 11, 11, 9, 12, 12, 12, 11, 12, 12, 12, 11, 13, 13, 13, 12, 13, 13, 13, 13, 13, 14, 13, 13, 14, 14, 14, 13, 14, 14, 14, 14,
        ],
        &[
            3, 0, 0, 0, 11, 2, 0, 0, 7, 7, 3, 0, 7, 10, 9, 5, 7, 6, 5, 4, 4, 6, 5, 6, 7, 6, 5, 8, 15, 6, 5, 4, 11, 14, 13, 4,
            15, 10, 9, 4, 11, 14, 13, 12, 8, 10, 9, 8, 15, 14, 13, 12, 11, 10, 9, 12, 7, 11, 6, 8, 9, 8, 10, 1, 7, 6, 5, 4,
        ],
    ),
    Table::new(
        &[
            4, 0, 0, 0, 6, 4, 0, 0, 6, 5, 4, 0, 6, 5, 5, 4, 7, 5, 5, 4, 7, 5, 5, 4, 7, 6, 6, 4, 7, 6, 6, 4, 8, 7, 7, 5,
            8, 8, 7, 6, 9, 8, 8, 7, 9, 9, 8, 8, 9, 9, 9, 8, 10, 9, 9, 9, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10,
        ],
        &[
            15, 0, 0, 0, 15, 14, 0, 0, 11, 15, 13, 0, 8, 12, 14, 12, 15, 10, 11, 11, 11, 8, 9, 10, 9, 14, 13, 9, 8, 10, 9, 8, 15, 14, 13, 13,
            11, 14, 10, 12, 15, 10, 13, 12, 11, 14, 9, 12, 8, 10, 13, 8, 13, 7, 9, 12, 9, 12, 11, 10, 5, 8, 7, 6, 1, 4, 3, 2,
        ],
    ),
];

/// The same for the DC coefficients of chroma, for 4:2:0 and 4:2:2
pub static CHROMA_COUNTS: [Table; 2] = [
    Table::new(
        &[2, 0, 0, 0, 6, 1, 0, 0, 6, 6, 3, 0, 6, 7, 7, 6, 6, 8, 8, 7],
        &[1, 0, 0, 0, 7, 1, 0, 0, 4, 6, 1, 0, 3, 3, 2, 5, 2, 3, 2, 0],
    ),
    Table::new(
        &[1, 0, 0, 0, 7, 2, 0, 0, 7, 7, 3, 0, 9, 7, 7, 5, 9, 9, 7, 6, 10, 10, 9, 7, 11, 11, 10, 7, 12, 12, 11, 10, 13, 12, 12, 11],
        &[1, 0, 0, 0, 15, 1, 0, 0, 14, 13, 1, 0, 7, 12, 11, 1, 6, 5, 10, 1, 7, 6, 4, 9, 7, 6, 5, 8, 7, 6, 5, 4, 7, 5, 4, 4],
    ),
];

/// Number of zeros before the last coefficient, by the number of coefficients minus 1
pub static ZEROS: [Table; 15] = [
    Table::new(&[1, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 9], &[1, 3, 2, 3, 2, 3, 2, 3, 2, 3, 2, 3, 2, 3, 2, 1]),
    Table::new(&[3, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 6, 6, 6, 6], &[7, 6, 5, 4, 3, 5, 4, 3, 2, 3, 2, 3, 2, 1, 0]),
    Table::new(&[4, 3, 3, 3, 4, 4, 3, 3, 4, 5, 5, 6, 5, 6], &[5, 7, 6, 5, 4, 3, 4, 3, 2, 3, 2, 1, 1, 0]),
    Table::new(&[5, 3, 4, 4, 3, 3, 3, 4, 3, 4, 5, 5, 5], &[3, 7, 5, 4, 6, 5, 4, 3, 3, 2, 2, 1, 0]),
    Table::new(&[4, 4, 4, 3, 3, 3, 3, 3, 4, 5, 4, 5], &[5, 4, 3, 7, 6, 5, 4, 3, 2, 1, 1, 0]),
    Table::new(&[6, 5, 3, 3, 3, 3, 3, 3, 4, 3, 6], &[1, 1, 7, 6, 5, 4, 3, 2, 1, 1, 0]),
    Table::new(&[6, 5, 3, 3, 3, 2, 3, 4, 3, 6], &[1, 1, 5, 4, 3, 3, 2, 1, 1, 0]),
    Table::new(&[6, 4, 5, 3, 2, 2, 3, 3, 6], &[1, 1, 1, 3, 3, 2, 2, 1, 0]),
    Table::new(&[6, 6, 4, 2, 2, 3, 2, 5], &[1, 0, 1, 3, 2, 1, 1, 1]),
    Table::new(&[5, 5, 3, 2, 2, 2, 4], &[1, 0, 1, 3, 2, 1, 1]),
    Table::new(&[4, 4, 3, 3, 1, 3], &[0, 1, 1, 2, 1, 3]),
    Table::new(&[4, 4, 2, 1, 3], &[0, 1, 1, 1, 1]),
    Table::new(&[3, 3, 1, 2], &[0, 1, 1, 1]),
    Table::new(&[2, 2, 1], &[0, 1, 1]),
    Table::new(&[1, 1], &[0, 1]),
];

pub static CHROMA_ZEROS_420: [Table; 3] =
    [Table::new(&[1, 2, 3, 3], &[1, 1, 1, 0]), Table::new(&[1, 2, 2], &[1, 1, 0]), Table::new(&[1, 1], &[1, 0])];

pub static CHROMA_ZEROS_422: [Table; 7] = [
    Table::new(&[1, 3, 3, 4, 4, 4, 5, 5], &[1, 2, 3, 2, 3, 1, 1, 0]),
    Table::new(&[3, 2, 3, 3, 3, 3, 3], &[0, 1, 1, 4, 5, 6, 7]),
    Table::new(&[3, 3, 2, 2, 3, 3], &[0, 1, 1, 2, 6, 7]),
    Table::new(&[3, 2, 2, 2, 3], &[6, 0, 1, 2, 7]),
    Table::new(&[2, 2, 2, 2], &[0, 1, 2, 3]),
    Table::new(&[2, 2, 1], &[0, 1, 1]),
    Table::new(&[1, 1], &[0, 1]),
];

/// Number of zeros before a coefficient, by the number of zeros that are left minus 1
pub static RUNS: [Table; 7] = [
    Table::new(&[1, 1], &[1, 0]),
    Table::new(&[1, 2, 2], &[1, 1, 0]),
    Table::new(&[2, 2, 2, 2], &[3, 2, 1, 0]),
    Table::new(&[2, 2, 2, 3, 3], &[3, 2, 1, 1, 0]),
    Table::new(&[2, 2, 3, 3, 3, 3], &[3, 2, 3, 2, 1, 0]),
    Table::new(&[2, 3, 3, 3, 3, 3, 3], &[3, 0, 1, 3, 2, 5, 4]),
    Table::new(&[3, 3, 3, 3, 3, 3, 3, 4, 5, 6, 7, 8, 9, 10, 11], &[7, 6, 5, 4, 3, 2, 1, 1, 1, 1, 1, 1, 1, 1, 1]),
];

#[cfg(test)]
mod tests {
    use super::*;

    /// If two codes had the same beginning, one of them would replace the other in the table.
    #[test]
    fn no_code_hides_another() {
        let check = |table: &Table, count: usize| {
            let mut sizes = [0; 256];
            for (value, length) in table.0.iter().flatten().filter(|entry| entry.1 > 0) {
                sizes[*value as usize] = *length;
            }
            assert_eq!(sizes.iter().filter(|&&size| size > 0).count(), count);
            for zeros in 0..16 {
                for rest in 0..8 {
                    let (value, length) = table.0[zeros][rest];
                    if length > 0 {
                        let word = if zeros < 15 { (8 | rest as u32) << (28 - zeros) } else { 0 };
                        assert_eq!(table.read(&mut Bits::new(&word.to_be_bytes())).unwrap(), value as u32);
                    }
                }
            }
        };
        COUNTS.iter().for_each(|table| check(table, 62));
        check(&CHROMA_COUNTS[0], 14);
        check(&CHROMA_COUNTS[1], 30);
        ZEROS.iter().enumerate().for_each(|(i, table)| check(table, 16 - i));
        CHROMA_ZEROS_420.iter().enumerate().for_each(|(i, table)| check(table, 4 - i));
        CHROMA_ZEROS_422.iter().enumerate().for_each(|(i, table)| check(table, 8 - i));
        RUNS.iter().take(6).enumerate().for_each(|(i, table)| check(table, i + 2));
        check(&RUNS[6], 15);
    }
}
