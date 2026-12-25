//! Trees of the syntax elements, section 9.3.1. Positive values are the index of the next node, others are the
//! negative result.

pub static PARTITION: [i8; 6] = [0, 2, -1, 4, -2, -3];
pub static INTRA_MODE: [i8; 18] = [0, 2, -9, 4, -1, 6, 8, 12, -2, 10, -4, -5, -3, 14, -8, 16, -6, -7];
pub static SEGMENT: [i8; 14] = [2, 4, 6, 8, 10, 12, 0, -1, -2, -3, -4, -5, -6, -7];
pub static TX_8: [i8; 2] = [0, -1];
pub static TX_16: [i8; 4] = [0, 2, -1, -2];
pub static TX_32: [i8; 6] = [0, 2, -1, 4, -2, -3];
/// Nearest, near, zero and new
pub static INTER_MODE: [i8; 6] = [-2, 2, 0, 4, -1, -3];
pub static FILTER: [i8; 4] = [0, 2, -1, -2];
pub static MV_JOINT: [i8; 6] = [0, 2, -1, 4, -2, -3];
pub static MV_CLASS: [i8; 20] = [0, 2, -1, 4, 6, 8, -2, -3, 10, 12, -4, -5, -6, 14, 16, 18, -7, -8, -9, -10];
pub static MV_FRACTION: [i8; 6] = [0, 2, -1, 4, -2, -3];
