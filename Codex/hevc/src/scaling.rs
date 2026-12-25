//! Scaling lists: how strong every frequency is quantized.

use crate::bits::Bits;
use crate::tables::DIAGONAL_8;
use codex_common::{Error, Result};

/// Tables 7-6 of the specification, in the order of the diagonal scan
const DEFAULT_INTRA: [u8; 64] = [
    16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 17, 16, 17, 16, 17, 18, 17, 18, 18, 17, 18, 21, 19, 20, 21, 20, 19, 21, 24, 22, 22, 24,
    24, 22, 22, 24, 25, 25, 27, 30, 27, 25, 25, 29, 31, 35, 35, 31, 29, 36, 41, 44, 41, 36, 47, 54, 54, 47, 65, 70, 65, 88, 88, 115,
];
const DEFAULT_INTER: [u8; 64] = [
    16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 17, 17, 17, 17, 17, 18, 18, 18, 18, 18, 18, 20, 20, 20, 20, 20, 20, 20, 24, 24, 24, 24,
    24, 24, 24, 24, 25, 25, 25, 25, 25, 25, 25, 28, 28, 28, 28, 28, 28, 33, 33, 33, 33, 33, 41, 41, 41, 41, 54, 54, 54, 71, 71, 91,
];

#[derive(Clone, Copy)]
struct List {
    /// In scan order, 4x4 uses only the first 16
    values: [u8; 64],
    dc: u8,
}

/// The factors for all sizes and components
#[derive(Clone)]
pub struct Scaling {
    /// First index is the logarithm of the size minus 2, second one the component, plus 3 for inter. The values are in raster order of the full size.
    factors: [[Vec<u8>; 6]; 4],
}

impl Scaling {
    pub fn standard() -> Self {
        Self::expand(&default_lists())
    }

    pub fn factors(&self, log2: usize, component: usize, is_inter: bool) -> &[u8] {
        &self.factors[log2 - 2][component + if is_inter { 3 } else { 0 }]
    }

    pub fn parse(bits: &mut Bits, is_444: bool) -> Result<Self> {
        let mut lists = default_lists();
        for size in 0..4 {
            let step = if size == 3 { 3 } else { 1 };
            for matrix in (0..6).step_by(step) {
                if !bits.flag()? {
                    let delta = bits.ue()? as usize * step;
                    if delta > matrix {
                        return Err(Error::Invalid("reference of a scaling list"));
                    }
                    if delta > 0 {
                        lists[size][matrix] = lists[size][matrix - delta];
                    } else {
                        lists[size][matrix] = default_list(size, matrix);
                    }
                    continue;
                }
                let list = &mut lists[size][matrix];
                let mut next = 8;
                if size > 1 {
                    next = bits.se_range(-7, 247)? + 8;
                    list.dc = next as u8;
                }
                for value in &mut list.values[..if size == 0 { 16 } else { 64 }] {
                    next = (next + bits.se_range(-128, 127)?) & 255;
                    *value = next as u8;
                }
            }
        }
        if is_444 {
            for matrix in [1, 2, 4, 5] {
                lists[3][matrix] = lists[2][matrix];
            }
        }
        Ok(Self::expand(&lists))
    }

    fn expand(lists: &[[List; 6]; 4]) -> Self {
        let factors = std::array::from_fn(|size| {
            std::array::from_fn(|matrix| {
                let list = &lists[size][matrix];
                let n = 4 << size;
                let mut out = vec![0; n * n];
                if size == 0 {
                    for (i, &(x, y)) in crate::tables::DIAGONAL_4.iter().enumerate() {
                        out[y as usize * 4 + x as usize] = list.values[i];
                    }
                    return out;
                }
                let mut grid = [0; 64];
                for (i, &(x, y)) in DIAGONAL_8.iter().enumerate() {
                    grid[y as usize * 8 + x as usize] = list.values[i];
                }
                let shift = size - 1;
                for y in 0..n {
                    for x in 0..n {
                        out[y * n + x] = grid[(y >> shift) * 8 + (x >> shift)];
                    }
                }
                if size > 1 {
                    out[0] = list.dc;
                }
                out
            })
        });
        Scaling { factors }
    }
}

fn default_list(size: usize, matrix: usize) -> List {
    let values = match (size, matrix) {
        (0, _) => [16; 64],
        (_, 0..=2) => DEFAULT_INTRA,
        _ => DEFAULT_INTER,
    };
    List { values, dc: 16 }
}

fn default_lists() -> [[List; 6]; 4] {
    std::array::from_fn(|size| std::array::from_fn(|matrix| default_list(size, matrix)))
}
