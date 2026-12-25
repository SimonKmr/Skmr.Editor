//! How every macroblock is predicted: modes, reference frames and motion vectors.

use crate::bits::BoolReader;
use crate::header::{FrameHeader, Persistent};
use crate::tables::*;

/// In quarters of a pixel
#[derive(Clone, Copy, Default, PartialEq, Eq, Debug)]
pub struct Mv {
    pub y: i32,
    pub x: i32,
}

impl Mv {
    pub const ZERO: Mv = Mv { y: 0, x: 0 };

    pub fn plus(self, other: Mv) -> Mv {
        Mv { y: self.y + other.y, x: self.x + other.x }
    }

    pub fn minus(self, other: Mv) -> Mv {
        Mv { y: self.y - other.y, x: self.x - other.x }
    }
}

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum Motion {
    /// Not predicted from another frame
    None,
    Zero,
    /// One vector for the whole macroblock
    Whole,
    /// Several vectors
    Split,
}

#[derive(Clone)]
pub struct MacroblockModes {
    pub segment: u8,
    /// No coefficients are stored.
    pub is_skipped: bool,
    pub y_mode: u8,
    pub uv_mode: u8,
    pub b_modes: [u8; 16],
    /// 0 for intra, 1 for last, 2 for golden, 3 for altref
    pub reference: u8,
    pub motion: Motion,
    pub mvs: [Mv; 16],
    /// Which of the `SPLITS` is used
    pub split: u8,
}

impl MacroblockModes {
    pub fn new(segment: u8) -> Self {
        MacroblockModes {
            segment,
            is_skipped: false,
            y_mode: DC,
            uv_mode: DC,
            b_modes: [B_DC; 16],
            reference: 0,
            motion: Motion::None,
            mvs: [Mv::ZERO; 16],
            split: 0,
        }
    }

    /// What neighbors get as mode of the 4x4 blocks if the whole macroblock has one mode
    pub fn same_b_mode(&self) -> u8 {
        [B_DC, B_VERTICAL, B_HORIZONTAL, B_TRUE_MOTION][self.y_mode as usize]
    }

    /// Whether the DC coefficients are in a block of their own.
    pub fn has_y2(&self) -> bool {
        self.y_mode != BLOCKS && self.motion != Motion::Split
    }
}

/// What the macroblocks right of it and below need to know.
#[derive(Clone)]
pub struct Neighbor {
    reference: u8,
    is_split: bool,
    mv: Mv,
    mvs: [Mv; 4],
    b_modes: [u8; 4],
}

const OUTSIDE: Neighbor = Neighbor { reference: 0, is_split: false, mv: Mv::ZERO, mvs: [Mv::ZERO; 4], b_modes: [B_DC; 4] };

/// The macroblocks around the current one, from which its modes and vectors are predicted
pub struct Surroundings {
    columns: usize,
    rows: usize,
    above: Vec<Neighbor>,
    left: Neighbor,
    above_left: Neighbor,
}

/// Vectors that are predicted for a macroblock.
pub struct Candidates {
    /// What new vectors are relative to
    pub best: Mv,
    pub nearest: Mv,
    pub near: Mv,
    /// For the branches of the tree: not zero, not nearest, not near, split
    pub probs: [u8; 4],
}

impl Surroundings {
    pub fn new(columns: usize, rows: usize) -> Self {
        Surroundings { columns, rows, above: vec![OUTSIDE; columns], left: OUTSIDE, above_left: OUTSIDE }
    }

    pub fn start_row(&mut self) {
        self.left = OUTSIDE;
        self.above_left = OUTSIDE;
    }

    pub fn remember(&mut self, column: usize, modes: &MacroblockModes) {
        let side = |blocks: [usize; 4]| Neighbor {
            reference: modes.reference,
            is_split: modes.motion == Motion::Split,
            mv: modes.mvs[15],
            mvs: blocks.map(|i| modes.mvs[i]),
            b_modes: blocks.map(|i| modes.b_modes[i]),
        };
        self.left = side([3, 7, 11, 15]);
        self.above_left = std::mem::replace(&mut self.above[column], side([12, 13, 14, 15]));
    }

    pub fn above(&self, column: usize) -> &Neighbor {
        &self.above[column]
    }

    pub fn set_above(&mut self, column: usize, neighbor: Neighbor) {
        self.above[column] = neighbor;
    }

    /// Modes of the 4x4 blocks above and on the left of block `i`
    pub fn b_modes(&self, column: usize, modes: &MacroblockModes, i: usize) -> (u8, u8) {
        let above = if i < 4 { self.above[column].b_modes[i] } else { modes.b_modes[i - 4] };
        let left = if i % 4 == 0 { self.left.b_modes[i / 4] } else { modes.b_modes[i - 1] };
        (above, left)
    }

    /// Vectors on the left and above of block `i`, and the probabilities that follow from them
    pub fn part_mvs(&self, column: usize, mvs: &[Mv; 16], i: usize) -> (Mv, Mv, &'static [u8; 3]) {
        let left = if i % 4 == 0 { self.left.mvs[i / 4] } else { mvs[i - 1] };
        let above = if i < 4 { self.above[column].mvs[i] } else { mvs[i - 4] };
        let probs = &PART_MOTION_PROBS[match () {
            _ if left == above => 3 + (above == Mv::ZERO) as usize,
            _ if above == Mv::ZERO => 2,
            _ if left == Mv::ZERO => 1,
            _ => 0,
        }];
        (left, above, probs)
    }

    /// `bias` tells which reference frames have vectors to the other direction.
    pub fn candidates(&self, column: usize, row: usize, reference: u8, bias: &[bool; 4]) -> Candidates {
        let above = &self.above[column];
        // Different vectors around the macroblock after a zero, and how much weight they have
        let mut near = [Mv::ZERO; 4];
        let mut weights = [0usize; 4];
        let mut last = 0;
        for (neighbor, weight) in [(above, 2), (&self.left, 2), (&self.above_left, 1)] {
            if neighbor.reference == 0 {
                continue;
            }
            if neighbor.mv == Mv::ZERO {
                weights[0] += weight;
                continue;
            }
            let mut mv = neighbor.mv;
            if bias[neighbor.reference as usize] != bias[reference as usize] {
                mv = Mv { y: -mv.y, x: -mv.x };
            }
            if last == 0 || mv != near[last] {
                last += 1;
                near[last] = mv;
            }
            weights[last] += weight;
        }
        if weights[3] > 0 && near[3] == near[1] {
            weights[1] += 1;
        }
        weights[3] = (above.is_split as usize + self.left.is_split as usize) * 2 + self.above_left.is_split as usize;
        if weights[2] > weights[1] {
            weights.swap(1, 2);
            near.swap(1, 2);
        }
        if weights[1] >= weights[0] {
            near[0] = near[1];
        }

        Candidates {
            best: self.clamp(near[0], column, row),
            nearest: self.clamp(near[1], column, row),
            near: self.clamp(near[2], column, row),
            probs: std::array::from_fn(|i| MOTION_MODE_PROBS[weights[i]][i]),
        }
    }

    /// At most one macroblock outside of the picture
    pub fn clamp(&self, mv: Mv, column: usize, row: usize) -> Mv {
        let limit = |value: i32, position: usize, count: usize| {
            value.clamp(-(position as i32 * 64) - 64, (count - 1 - position) as i32 * 64 + 64)
        };
        Mv { y: limit(mv.y, row, self.rows), x: limit(mv.x, column, self.columns) }
    }
}

pub struct ModeReader<'a> {
    header: &'a FrameHeader,
    state: &'a Persistent,
    is_keyframe: bool,
    surroundings: Surroundings,
}

impl<'a> ModeReader<'a> {
    pub fn new(header: &'a FrameHeader, state: &'a Persistent, is_keyframe: bool, columns: usize, rows: usize) -> Self {
        ModeReader { header, state, is_keyframe, surroundings: Surroundings::new(columns, rows) }
    }

    pub fn start_row(&mut self) {
        self.surroundings.start_row();
    }

    /// `segment` is the one of the previous frame.
    pub fn read(&mut self, reader: &mut BoolReader, column: usize, row: usize, segment: u8) -> MacroblockModes {
        let segment = match self.header.segment_probs {
            Some(probs) if reader.read(probs[0]) => 2 + reader.read(probs[2]) as u8,
            Some(probs) => reader.read(probs[1]) as u8,
            None if self.is_keyframe => 0,
            None => segment,
        };
        let mut modes = MacroblockModes::new(segment);
        modes.is_skipped = self.header.skip_prob.is_some_and(|prob| reader.read(prob));
        if self.is_keyframe {
            self.read_key_modes(reader, column, &mut modes);
        } else if reader.read(self.header.inter_prob) {
            modes.reference = match reader.read(self.header.last_prob) {
                false => 1,
                true => 2 + reader.read(self.header.golden_prob) as u8,
            };
            self.read_motion(reader, column, row, &mut modes);
        } else {
            modes.y_mode = reader.tree(&Y_MODE_TREE, &self.state.probs.y_mode);
            if modes.y_mode == BLOCKS {
                modes.b_modes = std::array::from_fn(|_| reader.tree(&B_MODE_TREE, &B_MODE_PROBS));
            }
            modes.uv_mode = reader.tree(&UV_MODE_TREE, &self.state.probs.uv_mode);
        }
        self.surroundings.remember(column, &modes);
        modes
    }

    fn read_key_modes(&self, reader: &mut BoolReader, column: usize, modes: &mut MacroblockModes) {
        modes.y_mode = reader.tree(&KEY_Y_MODE_TREE, &KEY_Y_MODE_PROBS);
        if modes.y_mode == BLOCKS {
            for i in 0..16 {
                let (above, left) = self.surroundings.b_modes(column, modes, i);
                modes.b_modes[i] = reader.tree(&B_MODE_TREE, &KEY_B_MODE_PROBS[above as usize][left as usize]);
            }
        } else {
            modes.b_modes = [modes.same_b_mode(); 16];
        }
        modes.uv_mode = reader.tree(&UV_MODE_TREE, &KEY_UV_MODE_PROBS);
    }

    fn read_motion(&self, reader: &mut BoolReader, column: usize, row: usize, modes: &mut MacroblockModes) {
        let near = self.surroundings.candidates(column, row, modes.reference, &self.state.sign_bias);
        let probs = near.probs;
        modes.motion = Motion::Whole;
        let mv = if !reader.read(probs[0]) {
            modes.motion = Motion::Zero;
            Mv::ZERO
        } else if !reader.read(probs[1]) {
            near.nearest
        } else if !reader.read(probs[2]) {
            near.near
        } else if !reader.read(probs[3]) {
            near.best.plus(self.read_mv(reader))
        } else {
            modes.motion = Motion::Split;
            return self.read_split(reader, column, near.best, modes);
        };
        modes.mvs = [mv; 16];
    }

    fn read_split(&self, reader: &mut BoolReader, column: usize, best: Mv, modes: &mut MacroblockModes) {
        modes.split = reader.tree(&SPLIT_TREE, &SPLIT_PROBS);
        let parts = &SPLITS[modes.split as usize];
        for part in 0..=parts[15] {
            let first = parts.iter().position(|&p| p == part).unwrap_or(0);
            let (left, above, probs) = self.surroundings.part_mvs(column, &modes.mvs, first);
            let mv = if !reader.read(probs[0]) {
                left
            } else if !reader.read(probs[1]) {
                above
            } else if !reader.read(probs[2]) {
                Mv::ZERO
            } else {
                best.plus(self.read_mv(reader))
            };
            for (target, _) in modes.mvs.iter_mut().zip(parts).filter(|(_, &p)| p == part) {
                *target = mv;
            }
        }
    }

    fn read_mv(&self, reader: &mut BoolReader) -> Mv {
        let [y, x] = &self.state.probs.mv;
        let y = read_mv_component(reader, y);
        Mv { y, x: read_mv_component(reader, x) }
    }
}

fn read_mv_component(reader: &mut BoolReader, probs: &[u8; 19]) -> i32 {
    let bits = &probs[9..];
    let mut value = 0;
    if reader.read(probs[0]) {
        for i in [0, 1, 2, 9, 8, 7, 6, 5, 4] {
            value |= (reader.read(bits[i]) as i32) << i;
        }
        // Without any higher bit it must be set, otherwise the short form would have been used
        if value < 16 || reader.read(bits[3]) {
            value |= 8;
        }
    } else {
        value = reader.tree(&MV_SHORT_TREE, &probs[2..9]) as i32;
    }
    if value != 0 && reader.read(probs[1]) { -value } else { value }
}
