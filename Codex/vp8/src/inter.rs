//! Prediction from another picture, with motion vectors that can point between pixels.

use crate::modes::{MacroblockModes, Motion, Mv};
use crate::picture::{Picture, Pixels};

/// The filters by eighths of a pixel. The second and the fifth value are subtracted.
const SIX_TAP: [[u16; 6]; 8] = [
    [0, 0, 128, 0, 0, 0],
    [0, 6, 123, 12, 1, 0],
    [2, 11, 108, 36, 8, 1],
    [0, 9, 93, 50, 6, 0],
    [3, 16, 77, 77, 16, 3],
    [0, 6, 50, 93, 9, 0],
    [1, 8, 36, 108, 11, 2],
    [0, 1, 12, 123, 6, 0],
];

/// Rows of the largest block with the ones the filter needs around it
const ROWS: usize = 16 + 5;

/// How the profile of the stream interpolates.
#[derive(Clone, Copy)]
pub struct Interpolation {
    pub is_bilinear: bool,
    /// Vectors of the color point to whole pixels.
    pub has_full_chroma: bool,
}

impl Interpolation {
    pub fn of_version(version: u8) -> Self {
        Interpolation { is_bilinear: version > 0, has_full_chroma: version == 3 }
    }

    /// Predicts the macroblock at `column` and `row`.
    pub fn predict(self, modes: &MacroblockModes, reference: &Picture, target: &mut Picture, column: usize, row: usize) {
        let [y, u, v] = &reference.planes;
        let [to_y, to_u, to_v] = &mut target.planes;
        let (px, py) = (column * 16, row * 16);
        // Two times the vector are eighths of pixels
        let double = |mv: Mv| Mv { y: mv.y * 2, x: mv.x * 2 };
        let chroma = |mv: Mv| if self.has_full_chroma { Mv { y: mv.y & !7, x: mv.x & !7 } } else { mv };
        if modes.motion != Motion::Split {
            self.block::<16>(y, to_y, px, py, double(modes.mvs[0]));
            // Eighths because the color planes have half of the size
            let mv = chroma(modes.mvs[0]);
            self.block::<8>(u, to_u, px / 2, py / 2, mv);
            self.block::<8>(v, to_v, px / 2, py / 2, mv);
            return;
        }
        if modes.has_large_parts {
            for i in 0..4 {
                let (bx, by) = (i % 2, i / 2);
                self.block::<8>(y, to_y, px + bx * 8, py + by * 8, double(modes.mvs[by * 8 + bx * 2]));
            }
        } else {
            for (i, &mv) in modes.mvs.iter().enumerate() {
                self.block::<4>(y, to_y, px + i % 4 * 4, py + i / 4 * 4, double(mv));
            }
        }
        for i in 0..4 {
            let (bx, by) = (i % 2, i / 2);
            let first = by * 8 + bx * 2;
            let blocks = [first, first + 1, first + 4, first + 5].map(|i| modes.mvs[i]);
            // Rounded average, away from zero
            let average = |sum: i32| (sum + if sum < 0 { -2 } else { 2 }) / 4;
            let mv = chroma(Mv {
                y: average(blocks.iter().map(|mv| mv.y).sum()),
                x: average(blocks.iter().map(|mv| mv.x).sum()),
            });
            self.block::<4>(u, to_u, px / 2 + bx * 4, py / 2 + by * 4, mv);
            self.block::<4>(v, to_v, px / 2 + bx * 4, py / 2 + by * 4, mv);
        }
    }

    /// One square of N pixels, `mv` is in eighths of a pixel.
    fn block<const N: usize>(self, source: &Pixels, target: &mut Pixels, x: usize, y: usize, mv: Mv) {
        let (fx, fy) = ((mv.x & 7) as usize, (mv.y & 7) as usize);
        let (left, top) = (x as i32 + (mv.x >> 3), y as i32 + (mv.y >> 3));
        let stride = target.width;
        let target = &mut target.data[y * stride + x..];

        // Everything around the block is fetched for all vectors, that is only more than necessary at the borders
        let size = N as i32 + 5;
        let is_inside = left >= 2 && top >= 2 && left - 2 + size <= source.width as i32 && top - 2 + size <= source.height as i32;
        let copy;
        let (around, around_stride) = if is_inside {
            (&source.data[(top as usize - 2) * source.width + left as usize - 2..], source.width)
        } else {
            copy = copy_with_border(source, left - 2, top - 2, N + 5);
            (&copy[..], ROWS)
        };

        if fx == 0 && fy == 0 {
            for (row, from) in target.chunks_mut(stride).zip(around[2 * around_stride..].chunks(around_stride)).take(N) {
                row[..N].copy_from_slice(&from[2..2 + N]);
            }
            return;
        }
        // Rows from 2 above the block to 3 below it
        let mut rows = [[0u8; N]; ROWS];
        let (first, last) = if fy == 0 { (2, N + 2) } else { (0, N + 5) };
        for (row, from) in rows[..last].iter_mut().zip(around.chunks(around_stride)).skip(first) {
            if fx == 0 {
                row.copy_from_slice(&from[2..2 + N]);
            } else {
                let taps = std::array::from_fn(|i| first_chunk::<N>(&from[i..]));
                self.filter(taps, fx, row);
            }
        }
        for (y, row) in target.chunks_mut(stride).take(N).enumerate() {
            let row = row.first_chunk_mut::<N>().expect("inside of the picture");
            if fy == 0 {
                *row = rows[y + 2];
            } else {
                self.filter(std::array::from_fn(|i| &rows[y + i]), fy, row);
            }
        }
    }

    /// Combines 6 neighbors of every pixel, the third one is at the position without the fraction.
    #[inline(always)]
    fn filter<const N: usize>(self, taps: [&[u8; N]; 6], fraction: usize, output: &mut [u8; N]) {
        if self.is_bilinear {
            let second = fraction as u16 * 16;
            for i in 0..N {
                output[i] = ((taps[2][i] as u16 * (128 - second) + taps[3][i] as u16 * second + 64) >> 7) as u8;
            }
        } else {
            let f = &SIX_TAP[fraction];
            // Positive and negative values are summed up separately because then 16 bits are enough
            for i in 0..N {
                let tap = |index: usize| taps[index][i] as u16 * f[index];
                let plus = tap(0) + tap(2) + tap(3) + tap(5) + 64;
                output[i] = (plus.saturating_sub(tap(1) + tap(4)) >> 7).min(255) as u8;
            }
        }
    }
}

#[inline(always)]
fn first_chunk<const N: usize>(slice: &[u8]) -> &[u8; N] {
    slice.first_chunk().expect("rows contain the block and 5 more pixels")
}

/// Pixels outside of the picture are the same as the nearest one inside.
#[cold]
fn copy_with_border(source: &Pixels, left: i32, top: i32, size: usize) -> [u8; ROWS * ROWS] {
    let mut copy = [0; ROWS * ROWS];
    let inside = |value: i32, size: usize| value.clamp(0, size as i32 - 1) as usize;
    for (y, row) in copy.chunks_exact_mut(ROWS).take(size).enumerate() {
        let start = inside(top + y as i32, source.height) * source.width;
        let from = &source.data[start..start + source.width];
        for (x, pixel) in row[..size].iter_mut().enumerate() {
            *pixel = from[inside(left + x as i32, source.width)];
        }
    }
    copy
}
