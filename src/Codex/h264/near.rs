//! Which macroblocks are next to the current one. In frames where pairs of macroblocks can contain fields that needs some calculation.

use crate::work::{Mb, FIELD};

/// There is no macroblock, or it belongs to another slice.
pub const NONE: usize = usize::MAX;

/// Position in another macroblock: its index and the line
pub type Place = (usize, usize);

#[derive(Clone, Copy)]
pub struct Near {
    /// Next to the lines 0, 4, 8 and 12
    pub left: [Place; 4],
    pub top: usize,
    pub top_right: usize,
    pub top_left: Place,
}

impl Near {
    pub const EMPTY: Near = Near { left: [(NONE, 0); 4], top: NONE, top_right: NONE, top_left: (NONE, 0) };

    /// For pictures without pairs. `slice` is the number that the macroblocks need to be available.
    #[inline]
    pub fn new(mbs: &[Mb], width: usize, mb: usize, slice: u32) -> Self {
        let x = mb % width;
        let get = |is_inside: bool, distance: usize| {
            if is_inside && mb >= distance && mbs[mb - distance].slice == slice { mb - distance } else { NONE }
        };
        let left = get(x > 0, 1);
        Near {
            left: [(left, 0), (left, 4), (left, 8), (left, 12)],
            top: get(true, width),
            top_right: get(x + 1 < width, width - 1),
            top_left: (get(x > 0, width + 1), 15),
        }
    }

    /// The same where every second line of macroblocks belongs to the one before it.
    pub fn in_pairs(mbs: &[Mb], width: usize, mb: usize, slice: u32, is_field: bool) -> Self {
        let pairs = Pairs::new(mbs, width, mb, slice);
        let lower = (mb / width) & 1;
        // Line of the pair above, which has the same parity in fields
        let above = if is_field { 30 + lower } else { 31 };
        let mut near = Near { left: [0, 4, 8, 12].map(|line| pairs.left(line, is_field)), ..Near::EMPTY };
        if lower == 1 && !is_field {
            near.top = mb - width;
            near.top_left = pairs.locate(pairs.left, 15);
        } else {
            near.top = pairs.locate(pairs.top, above).0;
            near.top_right = pairs.locate(pairs.top_right, above).0;
            near.top_left = pairs.locate(pairs.top_left, above);
        }
        near
    }
}

/// Upper macroblocks of the pairs around the current one
pub struct Pairs<'a> {
    mbs: &'a [Mb],
    width: usize,
    lower: usize,
    pub left: usize,
    pub top: usize,
    top_right: usize,
    top_left: usize,
}

impl<'a> Pairs<'a> {
    pub fn new(mbs: &'a [Mb], width: usize, mb: usize, slice: u32) -> Self {
        let x = mb % width;
        let lower = (mb / width) & 1;
        let pair = mb - lower * width;
        let get = |is_inside: bool, distance: usize| {
            if is_inside && pair >= distance && mbs[pair - distance].slice == slice { pair - distance } else { NONE }
        };
        Pairs {
            mbs,
            width,
            lower,
            left: get(x > 0, 1),
            top: get(true, 2 * width),
            top_right: get(x + 1 < width, 2 * width - 1),
            top_left: get(x > 0, 2 * width + 1),
        }
    }

    /// Macroblock and line for one of the 32 lines of a pair as they are shown
    pub fn locate(&self, pair: usize, line: usize) -> Place {
        if pair == NONE {
            (NONE, 0)
        } else if self.mbs[pair].is(FIELD) {
            (pair + self.width * (line & 1), line >> 1)
        } else {
            (pair + self.width * (line >> 4), line & 15)
        }
    }

    /// What is to the left of a line of the current macroblock
    pub fn left(&self, line: usize, is_field: bool) -> Place {
        self.locate(self.left, if is_field { 2 * line + self.lower } else { line + 16 * self.lower })
    }

    /// Whether the pair is assumed to contain fields if the video does not say it
    pub fn guess_field(&self) -> bool {
        let pair = if self.left != NONE { self.left } else { self.top };
        pair != NONE && self.mbs[pair].is(FIELD)
    }
}
