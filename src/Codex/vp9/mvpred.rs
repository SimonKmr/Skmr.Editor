//! Prediction of motion vectors from blocks around, and from the previous frame (section 6.5).

use crate::block::*;
use crate::tile::Tile;

/// Neighbors that are searched, as rows and columns relative to the block
static NEIGHBORS: [[(i8, i8); 8]; 13] = {
    const SMALL: [(i8, i8); 8] = [(-1, 0), (0, -1), (-1, -1), (-2, 0), (0, -2), (-2, -1), (-1, -2), (-2, -2)];
    [
        SMALL,
        SMALL,
        SMALL,
        SMALL,
        [(0, -1), (-1, 0), (1, -1), (-1, -1), (0, -2), (-2, 0), (-2, -1), (-1, -2)],
        [(-1, 0), (0, -1), (-1, 1), (-1, -1), (-2, 0), (0, -2), (-1, -2), (-2, -1)],
        [(-1, 0), (0, -1), (-1, 1), (1, -1), (-1, -1), (-3, 0), (0, -3), (-3, -3)],
        [(0, -1), (-1, 0), (2, -1), (-1, -1), (-1, 1), (0, -3), (-3, 0), (-3, -3)],
        [(-1, 0), (0, -1), (-1, 2), (-1, -1), (1, -1), (-3, 0), (0, -3), (-3, -3)],
        [(-1, 1), (1, -1), (-1, 2), (2, -1), (-1, -1), (-3, 0), (0, -3), (-3, -3)],
        [(0, -1), (-1, 0), (4, -1), (-1, 2), (-1, -1), (0, -3), (-3, 0), (2, -1)],
        [(-1, 0), (0, -1), (-1, 4), (2, -1), (-1, -1), (-3, 0), (0, -3), (-1, 2)],
        [(-1, 3), (3, -1), (-1, 4), (4, -1), (-1, -1), (-1, 0), (0, -1), (-1, 6)],
    ]
};

/// By the sum of the weights of the first two neighbors
static MODE_CONTEXTS: [u8; 19] = [2, 3, 4, 1, 3, 0, 0, 0, 0, 5, 5, 0, 5, 0, 0, 0, 0, 0, 6];

#[derive(Default)]
pub struct FoundMvs {
    mvs: [Mv; 2],
    count: usize,
    pub mode_context: usize,
}

impl FoundMvs {
    fn add(&mut self, mv: Mv) {
        if self.count == 0 || (self.count == 1 && mv != self.mvs[0]) {
            self.mvs[self.count] = mv;
            self.count += 1;
        }
    }

    fn add_same(&mut self, block: &ModeInfo, reference: i8) {
        if let Some(i) = block.references.iter().position(|&other| other == reference) {
            self.add(block.mvs[i][3]);
        }
    }

    /// Vectors for other references, mirrored if they are in the other direction of time
    fn add_different(&mut self, block: &ModeInfo, reference: i8, sign_bias: &[bool; 4]) {
        let mvs = [block.mvs[0][3], block.mvs[1][3]];
        for i in 0..2 {
            let other = block.references[i];
            if other <= 0 || other == reference || (i == 1 && mvs[0] == mvs[1]) {
                continue;
            }
            let Mv { row, col } = mvs[i];
            let is_mirrored = sign_bias[other as usize] != sign_bias[reference as usize];
            self.add(if is_mirrored { Mv { row: row.wrapping_neg(), col: col.wrapping_neg() } } else { mvs[i] });
        }
    }
}

#[derive(Clone, Copy, Default)]
pub struct BestMvs {
    pub nearest: Mv,
    pub near: Mv,
}

impl BestMvs {
    /// For a part of a block of 8x8, `mvs` are those of the parts before
    pub fn for_part(found: &FoundMvs, part: usize, mvs: &[Mv; 4]) -> Self {
        let candidates = match part {
            0 => return BestMvs { nearest: found.mvs[0], near: found.mvs[1] },
            3 => [mvs[2], mvs[1], mvs[0], found.mvs[0], found.mvs[1]],
            _ => [mvs[0], found.mvs[0], found.mvs[1], Mv::default(), Mv::default()],
        };
        let nearest = candidates[0];
        let near = candidates.into_iter().find(|&mv| mv != nearest).unwrap_or_default();
        BestMvs { nearest, near }
    }
}

/// Only small vectors have a precision of 1/8.
pub fn is_small(mv: Mv) -> bool {
    mv.row.unsigned_abs() >> 3 < 8 && mv.col.unsigned_abs() >> 3 < 8
}

impl Tile<'_, '_> {
    /// `part` is the index of a part of a block that is smaller than 8x8.
    pub fn find_mvs(&self, at: Position, reference: i8, part: Option<usize>) -> FoundMvs {
        let frame = self.frame;
        let sign_bias = &frame.header.sign_bias;
        let neighbors = NEIGHBORS[at.size].map(|(row, col)| {
            let (row, col) = (at.row as i32 + row as i32, at.col as i32 + col as i32);
            let cols = self.area.col as i32..self.area.col_end as i32;
            let is_inside = row >= 0 && row < frame.rows as i32 && cols.contains(&col);
            is_inside.then(|| &self.blocks[row as usize][col as usize - self.area.col])
        });
        let mut found = FoundMvs::default();
        let mut weight = 0;
        for (i, block) in neighbors[..2].iter().enumerate() {
            let Some(block) = block else { continue };
            weight += match block.mode {
                NEAREST | NEAR => 0,
                ZERO => 3,
                NEW => 1,
                _ => 9,
            };
            let is_beside = NEIGHBORS[at.size][i].1 != 0;
            let index = match part {
                None => 3,
                Some(part) if is_beside => part | 1,
                Some(part) => part | 2,
            };
            if let Some(i) = block.references.iter().position(|&other| other == reference) {
                found.add(block.mvs[i][index]);
            }
        }
        found.mode_context = MODE_CONTEXTS[weight] as usize;
        let previous = frame.previous.map(|blocks| &blocks[at.row * frame.cols + at.col]);
        for block in neighbors[2..].iter().flatten().copied().chain(previous) {
            if found.count == 2 {
                break;
            }
            found.add_same(block, reference);
        }
        for block in neighbors.iter().flatten().copied().chain(previous) {
            if found.count == 2 {
                break;
            }
            found.add_different(block, reference, sign_bias);
        }
        for mv in &mut found.mvs {
            *mv = self.clamp(at, *mv, 128);
        }
        found
    }

    /// Limits how far a vector points outside of the frame.
    fn clamp(&self, at: Position, mv: Mv, border: i32) -> Mv {
        let limit = |value: i16, position: usize, size: usize, end: usize| {
            let min = -(position as i32 * 64) - border;
            let max = (end as i32 - size as i32 - position as i32) * 64 + border;
            (value as i32).min(max).max(min) as i16
        };
        Mv {
            row: limit(mv.row, at.row, HEIGHT_8[at.size], self.frame.rows),
            col: limit(mv.col, at.col, WIDTH_8[at.size], self.frame.cols),
        }
    }

    pub fn best_mvs(&self, at: Position, found: &FoundMvs) -> BestMvs {
        let [nearest, near] = found.mvs.map(|mut mv| {
            if !self.frame.header.has_eighths || !is_small(mv) {
                // Odd values are rounded towards zero.
                mv.row -= (mv.row & 1) * mv.row.signum();
                mv.col -= (mv.col & 1) * mv.col.signum();
            }
            self.clamp(at, mv, (160 - 4) << 3)
        });
        BestMvs { nearest, near }
    }
}
