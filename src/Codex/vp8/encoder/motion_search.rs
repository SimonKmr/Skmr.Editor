//! Finds motion vectors.

use crate::inter::{area, Interpolation};
use crate::modes::Mv;
use crate::picture::{Pixels, PixelsMut};

use super::cost::MvCosts;
use super::metrics::{sad, satd};
use super::quantize::Lambda;

/// The only profile that is used
pub const SIX_TAP: Interpolation = Interpolation { is_bilinear: false, has_full_chroma: false };

/// What has to be found again in another picture: one or several squares of N pixels with the same vector
pub struct Target<'a, const N: usize> {
    pub source: &'a Pixels,
    pub reference: &'a Pixels,
    /// Position of the macroblock
    pub x: usize,
    pub y: usize,
    /// Positions of the squares in the macroblock
    pub squares: &'a [(usize, usize)],
    /// What the stored vector is relative to
    pub best: Mv,
    /// Limits of the vectors, included
    pub limits: (Mv, Mv),
    pub mvs: &'a MvCosts,
    pub lambda: Lambda,
}

/// Limits so that a macroblock can only be one macroblock outside of the picture
pub fn limits(column: usize, row: usize, columns: usize, rows: usize) -> (Mv, Mv) {
    let below = |position: usize| -(position as i32 * 64) - 64;
    let above = |position: usize, count: usize| (count - position) as i32 * 64;
    (Mv { y: below(row), x: below(column) }, Mv { y: above(row, rows), x: above(column, columns) })
}

const DIRECTIONS: [(i32, i32); 8] = [(0, -1), (0, 1), (-1, 0), (1, 0), (-1, -1), (-1, 1), (1, -1), (1, 1)];

impl<const N: usize> Target<'_, N> {
    fn is_allowed(&self, mv: Mv) -> bool {
        let (low, high) = self.limits;
        (low.y..=high.y).contains(&mv.y) && (low.x..=high.x).contains(&mv.x)
    }

    /// Rough cost with the vector stored completely, `MAX` for impossible vectors
    fn with_mv(&self, mv: Mv, difference: impl FnOnce() -> u32) -> u64 {
        match self.mvs.get(mv.minus(self.best)) {
            Some(bits) if self.is_allowed(mv) => self.lambda.rough_cost(difference(), bits),
            _ => u64::MAX,
        }
    }

    fn whole_pixels(&self, mv: Mv) -> u32 {
        let difference = |&(dx, dy): &(usize, usize)| {
            let (x, y) = (self.x + dx, self.y + dy);
            let source = &self.source.data[y * self.source.width + x..];
            area(self.reference, x as i32 + (mv.x >> 2), y as i32 + (mv.y >> 2), N, |pixels, stride| {
                sad::<N>(source, self.source.width, pixels, stride)
            })
        };
        self.squares.iter().map(difference).sum()
    }

    pub fn satd(&self, mv: Mv) -> u32 {
        self.predicted(mv, satd::<N>)
    }

    pub fn sad(&self, mv: Mv) -> u32 {
        self.predicted(mv, sad::<N>)
    }

    #[inline(always)]
    fn predicted(&self, mv: Mv, metric: fn(&[u8], usize, &[u8], usize) -> u32) -> u32 {
        let difference = |&(dx, dy): &(usize, usize)| {
            let (x, y) = (self.x + dx, self.y + dy);
            let mut pixels = [0; 256];
            let target = PixelsMut { data: &mut pixels, stride: 16 };
            SIX_TAP.block::<N>(self.reference, target, x, y, Mv { y: mv.y * 2, x: mv.x * 2 });
            metric(&self.source.data[y * self.source.width + x..], self.source.width, &pixels, 16)
        };
        self.squares.iter().map(difference).sum()
    }

    /// Starts from the best one of several vectors and goes on in smaller and smaller steps, from `step` pixels
    /// to quarters. Returns the vector with its rough cost, or none if no vector is possible.
    pub fn search(&self, starts: impl IntoIterator<Item = Mv>, mut step: i32) -> Option<(Mv, u64)> {
        let mut best = (Mv::ZERO, u64::MAX);
        let mut tried = [Mv { y: i32::MAX, x: 0 }; 8];
        for (i, start) in starts.into_iter().enumerate() {
            let mv = Mv { y: (start.y + 2) & !3, x: (start.x + 2) & !3 };
            if tried.contains(&mv) {
                continue;
            }
            tried[i % 8] = mv;
            let cost = self.with_mv(mv, || self.whole_pixels(mv));
            if cost < best.1 {
                best = (mv, cost);
            }
        }
        while step > 0 {
            // From a border it is possible to walk along the whole picture
            for _ in 0..16 {
                let center = best.0;
                for (y, x) in DIRECTIONS {
                    let mv = center.plus(Mv { y: y * step * 4, x: x * step * 4 });
                    let cost = self.with_mv(mv, || self.whole_pixels(mv));
                    if cost < best.1 {
                        best = (mv, cost);
                    }
                }
                if best.0 == center {
                    break;
                }
            }
            step /= 2;
        }
        if best.1 == u64::MAX {
            return None;
        }

        best.1 = self.with_mv(best.0, || self.satd(best.0));
        for step in [2, 1] {
            let center = best.0;
            let mut costs = [u64::MAX; 4];
            let mut attempt = |y: i32, x: i32| {
                let mv = center.plus(Mv { y: y * step, x: x * step });
                let cost = self.with_mv(mv, || self.satd(mv));
                if cost < best.1 {
                    best = (mv, cost);
                }
                cost
            };
            for (cost, (y, x)) in costs.iter_mut().zip(DIRECTIONS) {
                *cost = attempt(y, x);
            }
            // Of the diagonal ones only the one between the better directions
            attempt(if costs[2] < costs[3] { -1 } else { 1 }, if costs[0] < costs[1] { -1 } else { 1 });
        }
        Some(best)
    }

    /// The same as `search` with much less attempts
    pub fn quick_search(&self, starts: impl IntoIterator<Item = Mv>) -> Option<(Mv, u64)> {
        let mut best = (Mv::ZERO, u64::MAX);
        let mut before = None;
        for start in starts {
            let mv = Mv { y: (start.y + 2) & !3, x: (start.x + 2) & !3 };
            if before.replace(mv) != Some(mv) {
                best = nearer(best, (mv, self.with_mv(mv, || self.whole_pixels(mv))));
            }
        }
        for (step, rounds) in [(16, 4), (8, 2), (4, 3)] {
            best = self.walk(best, step, rounds, |mv| self.whole_pixels(mv));
        }
        if best.1 == u64::MAX {
            return None;
        }
        for step in [2, 1] {
            best = self.walk(best, step, 1, |mv| self.sad(mv));
        }
        Some(best)
    }

    /// Goes to the best neighbor in some distance until there is no better one.
    fn walk(&self, mut best: (Mv, u64), step: i32, rounds: usize, difference: impl Fn(Mv) -> u32) -> (Mv, u64) {
        for _ in 0..rounds {
            let center = best.0;
            for (y, x) in &DIRECTIONS[..4] {
                let mv = center.plus(Mv { y: y * step, x: x * step });
                best = nearer(best, (mv, self.with_mv(mv, || difference(mv))));
            }
            if best.0 == center {
                break;
            }
        }
        best
    }
}

fn nearer(best: (Mv, u64), other: (Mv, u64)) -> (Mv, u64) {
    if other.1 < best.1 { other } else { best }
}
