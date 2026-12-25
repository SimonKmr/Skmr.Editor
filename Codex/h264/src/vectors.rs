//! Prediction of motion vectors from the blocks around, chapter 8.4.1.

use crate::lists::RefId;
use crate::macroblock::SliceDecoder;
use crate::near::{Pairs, Place, NONE};
use crate::picture::Mv;
use crate::work::*;

/// There is no block, or it comes later.
const MISSING: i8 = -2;
/// The block does not use the list.
const UNUSED: i8 = -1;

/// Distance of the lines in the grid
const LINE: usize = 8;

/// References and vectors of the current macroblock and the blocks around it, for both lists. The first block of the macroblock
/// has the position `LINE + 1`.
#[derive(Clone)]
pub struct Grid {
    index: [[i8; 5 * LINE]; 2],
    mv: [[Mv; 5 * LINE]; 2],
}

impl Default for Grid {
    fn default() -> Self {
        Grid { index: [[MISSING; 5 * LINE]; 2], mv: [[Mv::default(); 5 * LINE]; 2] }
    }
}

fn place(block: usize) -> usize {
    (block / 4 + 1) * LINE + block % 4 + 1
}

fn median(a: i16, b: i16, c: i16) -> i32 {
    a.max(b).min(a.min(b).max(c)) as i32
}

/// Motion of a block in another macroblock. `field` says whether the current macroblock contains lines of one field, if that can be
/// different in the other one. Then the motion is converted.
#[inline]
fn near_motion(work: &Work, field: Option<bool>, list: usize, (mb, line): Place, x: usize) -> (i8, Mv) {
    if mb == NONE {
        return (MISSING, Mv::default());
    }
    let motion = &work.motion[mb];
    let mut index = motion.index[list][line / 8 * 2 + x / 2];
    let mut mv = motion.mv[list][line / 4 * 4 + x];
    if index >= 0 {
        match (field, work.mbs[mb].is(FIELD)) {
            (Some(true), false) => {
                index *= 2;
                mv.y /= 2;
            }
            (Some(false), true) => {
                index >>= 1;
                mv.y = mv.y.wrapping_mul(2);
            }
            _ => {}
        }
    }
    (index, mv)
}

impl SliceDecoder<'_> {
    fn near_motion(&self, list: usize, place: Place, x: usize) -> (i8, Mv) {
        near_motion(self.work, self.is_mbaff.then_some(self.is_field_mb), list, place, x)
    }

    /// Loads what is around the current macroblock.
    pub fn load_grid(&mut self) {
        let near = self.near;
        let field = self.is_mbaff.then_some(self.is_field_mb);
        for list in 0..if self.slice.is_b() { 2 } else { 1 } {
            let mut set = |position: usize, (index, mv): (i8, Mv)| {
                self.grid.index[list][position] = index;
                self.grid.mv[list][position] = mv;
            };
            for y in 0..4 {
                set((y + 1) * LINE, near_motion(self.work, field, list, near.left[y], 3));
                set(y + 1, near_motion(self.work, field, list, (near.top, 15), y));
            }
            set(0, near_motion(self.work, field, list, near.top_left, 3));
            set(5, near_motion(self.work, field, list, (near.top_right, 15), 0));
            for y in 1..5 {
                self.grid.index[list][y * LINE + 1..y * LINE + 5].fill(MISSING);
            }
        }
    }

    /// The blocks to the left, above, and above to the right of a block. Instead of the last one the one above to the left is used
    /// if it does not exist.
    fn around(&self, list: usize, block: usize, w: usize) -> [(i8, Mv); 3] {
        let position = place(block);
        let get = |position: usize| (self.grid.index[list][position], self.grid.mv[list][position]);
        let mut corner = get(position - LINE + w);
        if corner.0 == MISSING {
            corner = if self.is_mbaff && block.is_multiple_of(4) && block > 0 {
                let pairs = Pairs::new(&self.work.mbs, self.width, self.index, self.mb.slice);
                self.near_motion(list, pairs.left(block - 1, self.is_field_mb), 3)
            } else {
                get(position - LINE - 1)
            };
        }
        [get(position - 1), get(position - LINE), corner]
    }

    /// Expected vector of a block that is `w` blocks wide
    pub fn expect(&self, list: usize, block: usize, w: usize, index: i8) -> Mv {
        select(self.around(list, block, w), index)
    }

    /// Expected vector of a part of a macroblock. If there are two parts, each one prefers another block.
    pub fn expect_part(&self, list: usize, shape: u8, part: usize, index: i8) -> Mv {
        let (block, w) = [[(0, 4), (0, 4)], [(0, 4), (8, 4)], [(0, 2), (2, 2)]][shape as usize][part];
        let around = self.around(list, block, w);
        let preferred = match (shape, part) {
            (1, 0) => around[1],
            (1, _) | (2, 0) => around[0],
            (2, _) => around[2],
            _ => return select(around, index),
        };
        if preferred.0 == index { preferred.1 } else { select(around, index) }
    }

    /// Motion of the whole macroblock, for the first list
    pub fn predict_skipped(&mut self) {
        let around = self.around(0, 0, 4);
        let is_still = |(index, mv): (i8, Mv)| index == MISSING || index == 0 && mv == Mv::default();
        let mv = if is_still(around[0]) || is_still(around[1]) { Mv::default() } else { select(around, 0) };
        self.set_motion(0, 0, 4, 4, 0, mv);
    }

    /// References of the blocks around the macroblock with the expected vectors for both lists, as the spatial direct prediction needs it
    pub fn expect_direct(&self) -> [(i8, Mv); 2] {
        [0, 1].map(|list| {
            let around = self.around(list, 0, 4);
            // The smallest one that is not negative
            let index = around.iter().map(|(index, _)| *index as u8).min().unwrap() as i8;
            if index < 0 { (UNUSED, Mv::default()) } else { (index, select(around, index)) }
        })
    }

    /// Picture for an index in the list. In a macroblock with one field of a frame every frame of the list has two numbers.
    pub fn picture(&self, list: usize, index: i8) -> RefId {
        let entries = &self.slice.lists[list];
        if self.is_mbaff && self.is_field_mb {
            let parity = (self.y & 1) ^ (index as usize & 1);
            entries.get(index as usize >> 1).map_or(RefId::NONE, |entry| entry.field(parity))
        } else {
            entries.get(index as usize).copied().unwrap_or(RefId::NONE)
        }
    }

    /// Sets the motion of `w` * `h` blocks.
    pub fn set_motion(&mut self, list: usize, block: usize, w: usize, h: usize, index: i8, mv: Mv) {
        let picture = self.picture(list, index);
        for y in 0..h {
            let start = place(block) + y * LINE;
            self.grid.index[list][start..start + w].fill(index);
            self.grid.mv[list][start..start + w].fill(mv);
            self.motion.mv[list][block + y * 4..][..w].fill(mv);
        }
        for y in (0..h).step_by(2) {
            for x in (0..w).step_by(2) {
                let quarter = (block / 4 + y) / 2 * 2 + (block % 4 + x) / 2;
                self.motion.index[list][quarter] = index;
                self.motion.picture[list][quarter] = picture;
            }
        }
    }

    pub fn set_unused(&mut self, list: usize, block: usize, w: usize, h: usize) {
        for y in 0..h {
            let start = place(block) + y * LINE;
            self.grid.index[list][start..start + w].fill(UNUSED);
            self.grid.mv[list][start..start + w].fill(Mv::default());
        }
    }

    /// Makes the direct motion of an 8x8 block visible for the blocks after it.
    pub fn show_direct(&mut self, list: usize, quarter: usize) {
        let block = quarter / 2 * 8 + quarter % 2 * 2;
        for block in [block, block + 1, block + 4, block + 5] {
            self.grid.index[list][place(block)] = self.motion.index[list][quarter];
            self.grid.mv[list][place(block)] = self.motion.mv[list][block];
        }
    }
}

fn select(around: [(i8, Mv); 3], index: i8) -> Mv {
    let [a, b, c] = around;
    if b.0 == MISSING && c.0 == MISSING && a.0 != MISSING {
        return a.1;
    }
    let mut same = around.iter().filter(|(other, _)| *other == index);
    match (same.next(), same.next()) {
        (Some((_, mv)), None) => *mv,
        _ => Mv { x: median(a.1.x, b.1.x, c.1.x) as i16, y: median(a.1.y, b.1.y, c.1.y) as i16 },
    }
}
