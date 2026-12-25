//! Sizes and properties of blocks.

pub const BLOCK_8X8: usize = 3;
pub const BLOCK_16X16: usize = 6;
pub const BLOCK_64X64: usize = 12;
const INVALID: usize = 13;

// By the size of a block: 4x4, 4x8, 8x4, 8x8, ... 64x64, as width x height
pub static WIDTH_4: [usize; 13] = [1, 1, 2, 2, 2, 4, 4, 4, 8, 8, 8, 16, 16];
pub static HEIGHT_4: [usize; 13] = [1, 2, 1, 2, 4, 2, 4, 8, 4, 8, 16, 8, 16];
pub static WIDTH_8: [usize; 13] = [1, 1, 1, 1, 1, 2, 2, 2, 4, 4, 4, 8, 8];
pub static HEIGHT_8: [usize; 13] = [1, 1, 1, 1, 2, 1, 2, 4, 2, 4, 8, 4, 8];
/// Largest transform, as logarithm of the width in units of 4 samples
pub static MAX_TX: [u8; 13] = [0, 0, 0, 1, 1, 1, 2, 2, 2, 3, 3, 3, 3];

pub const PARTITION_NONE: usize = 0;
pub const PARTITION_HORIZONTAL: usize = 1;
pub const PARTITION_VERTICAL: usize = 2;
pub const PARTITION_SPLIT: usize = 3;

/// Size of the parts of a square block
pub static PARTITIONS: [[usize; 13]; 4] = [
    [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12],
    square_parts([2, 5, 8, 11]),
    square_parts([1, 4, 7, 10]),
    square_parts([0, 3, 6, 9]),
];

const fn square_parts(parts: [usize; 4]) -> [usize; 13] {
    let mut all = [INVALID; 13];
    let mut i = 0;
    while i < 4 {
        all[3 + 3 * i] = parts[i];
        i += 1;
    }
    all
}

pub const DC: u8 = 0;
pub const V: u8 = 1;
pub const H: u8 = 2;
pub const D45: u8 = 3;
pub const D135: u8 = 4;
pub const D117: u8 = 5;
pub const D153: u8 = 6;
pub const D207: u8 = 7;
pub const D63: u8 = 8;
pub const TM: u8 = 9;
/// Inter prediction with the motion vector of a neighbor
pub const NEAREST: u8 = 10;
pub const NEAR: u8 = 11;
pub const ZERO: u8 = 12;
pub const NEW: u8 = 13;

/// In units of 1/8 of a sample
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct Mv {
    pub row: i16,
    pub col: i16,
}

/// Properties of a block, stored for every 8x8 samples
#[derive(Clone, Copy, Debug, Default)]
pub struct ModeInfo {
    /// For both references, and each 4x4 samples of a block of 8x8
    pub mvs: [[Mv; 4]; 2],
    /// 0 stands for intra prediction in the first and for nothing in the second one
    pub references: [i8; 2],
    pub sub_modes: [u8; 4],
    pub mode: u8,
    pub uv_mode: u8,
    pub size: u8,
    pub tx: u8,
    pub segment: u8,
    pub filter: u8,
    pub is_skipped: bool,
}

impl ModeInfo {
    pub fn is_inter(&self) -> bool {
        self.references[0] > 0
    }

    pub fn is_compound(&self) -> bool {
        self.references[1] > 0
    }

    pub fn uses(&self, reference: i8) -> bool {
        self.references[0] == reference || self.references[1] == reference
    }

    /// Transform of the color planes
    pub fn uv_tx(&self, shift_x: u32, shift_y: u32) -> u8 {
        if (self.size as usize) < BLOCK_8X8 {
            return 0;
        }
        let width = WIDTH_4[self.size as usize] >> shift_x;
        let height = HEIGHT_4[self.size as usize] >> shift_y;
        self.tx.min(width.min(height).ilog2() as u8)
    }
}

/// Where a block is, in units of 8 samples
#[derive(Clone, Copy)]
pub struct Position {
    pub row: usize,
    pub col: usize,
    pub size: usize,
    pub has_above: bool,
    pub has_left: bool,
}
