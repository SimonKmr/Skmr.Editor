//! Small tables of the specification.

/// Position of the 4x4 blocks in a macroblock in the order in which they are coded, line by line
pub static BLOCKS: [usize; 16] = [0, 1, 4, 5, 2, 3, 6, 7, 8, 9, 12, 13, 10, 11, 14, 15];

pub static ZIGZAG_4X4: [u8; 16] = [0, 1, 4, 8, 5, 2, 3, 6, 9, 12, 13, 10, 7, 11, 14, 15];

pub static FIELD_4X4: [u8; 16] = [0, 4, 1, 8, 12, 5, 9, 13, 2, 6, 10, 14, 3, 7, 11, 15];

#[rustfmt::skip]
pub static ZIGZAG_8X8: [u8; 64] = [
    0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5, 12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
    35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51, 58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63,
];

#[rustfmt::skip]
pub static FIELD_8X8: [u8; 64] = [
    0, 8, 16, 1, 9, 24, 32, 17, 2, 25, 40, 48, 56, 33, 10, 3, 18, 41, 49, 57, 26, 11, 4, 19, 34, 42, 50, 58, 27, 12, 5, 20,
    35, 43, 51, 59, 28, 13, 6, 21, 36, 44, 52, 60, 29, 14, 22, 37, 45, 53, 61, 30, 7, 15, 38, 46, 54, 62, 23, 31, 39, 47, 55, 63,
];

/// Every fourth position, for 8x8 blocks that are coded like four blocks of 4x4
pub const fn split_scan(scan: &[u8; 64]) -> [[u8; 16]; 4] {
    let mut out = [[0; 16]; 4];
    let mut i = 0;
    while i < 64 {
        out[i % 4][i / 4] = scan[i];
        i += 1;
    }
    out
}

pub static ZIGZAG_SPLIT: [[u8; 16]; 4] = split_scan(&ZIGZAG_8X8);
pub static FIELD_SPLIT: [[u8; 16]; 4] = split_scan(&FIELD_8X8);

/// Coded DC coefficients of chroma: position in lines of 2
pub static CHROMA_DC_420: [u8; 4] = [0, 1, 2, 3];
pub static CHROMA_DC_422: [u8; 8] = [0, 2, 1, 4, 6, 3, 5, 7];

/// Shape and used lists of both parts for the types 1 to 21 in B slices. The shapes are 16x16, 16x8 and 8x16, bit 0 is the first list.
pub static B_TYPES: [(u8, [u8; 2]); 21] = [
    (0, [1, 0]),
    (0, [2, 0]),
    (0, [3, 0]),
    (1, [1, 1]),
    (2, [1, 1]),
    (1, [2, 2]),
    (2, [2, 2]),
    (1, [1, 2]),
    (2, [1, 2]),
    (1, [2, 1]),
    (2, [2, 1]),
    (1, [1, 3]),
    (2, [1, 3]),
    (1, [2, 3]),
    (2, [2, 3]),
    (1, [3, 1]),
    (2, [3, 1]),
    (1, [3, 2]),
    (2, [3, 2]),
    (1, [3, 3]),
    (2, [3, 3]),
];

/// The same for the types 1 to 12 of a block of 8x8. The shapes are 8x8, 8x4, 4x8 and 4x4.
pub static B_SUB_TYPES: [(u8, u8); 12] = [(0, 1), (0, 2), (0, 3), (1, 1), (2, 1), (1, 2), (2, 2), (1, 3), (2, 3), (3, 1), (3, 2), (3, 3)];

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn scans_are_complete() {
        for scan in [ZIGZAG_8X8, FIELD_8X8] {
            let mut scan = scan;
            scan.sort();
            assert!((0..64).eq(scan));
        }
        for scan in [ZIGZAG_4X4, FIELD_4X4] {
            let mut scan = scan;
            scan.sort();
            assert!((0..16).eq(scan));
        }
    }
}
