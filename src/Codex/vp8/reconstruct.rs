//! Puts the prediction and the coefficients of a macroblock together.

use crate::inter::Interpolation;
use crate::intra::{self, Edges};
use crate::modes::MacroblockModes;
use crate::picture::{Picture, Pixels};
use crate::tables::BLOCKS;
use crate::tokens::Coefficients;
use crate::transform::{add_block, add_dc, inverse_walsh};

/// Values for the pixels outside of the picture
const ABOVE: u8 = 127;
const LEFT: u8 = 129;

/// The last row of the macroblocks above, because the ones in the picture are already changed by the loop filter.
/// The first value is the one left of the picture, and there are 4 more on the right.
pub struct RowAbove(pub [Vec<u8>; 3]);

impl RowAbove {
    pub fn new(columns: usize) -> Self {
        RowAbove([16, 8, 8].map(|size| vec![ABOVE; columns * size + 5]))
    }

    /// Has to be called before `set` in all rows except the first one.
    pub fn start_row(&mut self) {
        self.0.iter_mut().for_each(|above| above[0] = LEFT);
    }

    /// Sets the pixels above one macroblock. All of them have to be set from left to right.
    pub fn set(&mut self, column: usize, y: &[u8; 16], uv: &[[u8; 8]; 2]) {
        for (above, pixels) in self.0.iter_mut().zip([&y[..], &uv[0], &uv[1]]) {
            let size = pixels.len();
            above[column * size + 1..][..size].copy_from_slice(pixels);
            above[(column + 1) * size + 1..][..4].fill(pixels[size - 1]);
        }
    }

    /// Before the loop filter of the row
    pub fn save(&mut self, picture: &Picture, row: usize) {
        for ((above, plane), size) in self.0.iter_mut().zip(&picture.planes).zip([16, 8, 8]) {
            let start = ((row + 1) * size - 1) * plane.width;
            above[0] = LEFT;
            let (line, right) = above[1..].split_at_mut(plane.width);
            line.copy_from_slice(&plane.data[start..start + plane.width]);
            right.fill(line[plane.width - 1]);
        }
    }
}

pub fn intra_macroblock(
    modes: &MacroblockModes,
    coefficients: &mut Coefficients,
    picture: &mut Picture,
    above: &RowAbove,
    column: usize,
    row: usize,
) {
    let [y, u, v] = &mut picture.planes;
    if modes.y_mode == BLOCKS {
        intra_blocks(modes, coefficients, y, &above.0[0], column, row);
    } else {
        intra_plane::<16>(modes.y_mode, y, &above.0[0], column, row);
        add_luma(modes, coefficients, y, column, row);
    }
    intra_plane::<8>(modes.uv_mode, u, &above.0[1], column, row);
    intra_plane::<8>(modes.uv_mode, v, &above.0[2], column, row);
    add_chroma(coefficients, u, v, column, row);
}

pub fn inter_macroblock(
    modes: &MacroblockModes,
    coefficients: &mut Coefficients,
    picture: &mut Picture,
    reference: &Picture,
    interpolation: Interpolation,
    column: usize,
    row: usize,
) {
    interpolation.predict(modes, reference, picture.macroblock(column, row), column, row);
    let [y, u, v] = &mut picture.planes;
    add_luma(modes, coefficients, y, column, row);
    add_chroma(coefficients, u, v, column, row);
}

fn intra_plane<const N: usize>(mode: u8, plane: &mut Pixels, above: &[u8], column: usize, row: usize) {
    let edges = edges::<N>(plane, above, column, row, row > 0);
    let target = plane.from(column * N, row * N);
    intra::predict(mode, &edges, target.data, target.stride);
}

/// `row` is only the position in `plane`, which can also be a part of the picture.
pub fn edges<const N: usize>(plane: &Pixels, above: &[u8], column: usize, row: usize, has_above: bool) -> Edges<N> {
    let mut edges = Edges { above: [0; N], left: [LEFT; N], corner: above[column * N], has_above, has_left: column > 0 };
    edges.above.copy_from_slice(&above[column * N + 1..][..N]);
    if column > 0 {
        let start = row * N * plane.width + column * N;
        edges.left = std::array::from_fn(|y| plane.data[start + y * plane.width - 1]);
    }
    edges
}

fn intra_blocks(
    modes: &MacroblockModes,
    coefficients: &Coefficients,
    plane: &mut Pixels,
    above: &[u8],
    column: usize,
    row: usize,
) {
    for (i, &mode) in modes.b_modes.iter().enumerate() {
        let edge = block_edge(plane, above, column, row, i);
        let target = plane.from(column * 16 + i % 4 * 4, row * 16 + i / 4 * 4);
        intra::predict_block(mode, &edge, target.data, target.stride);
        add(coefficients, i, target.data, target.stride);
    }
}

/// The pixels around the 4x4 block `i`, from the lower left to the upper right
#[inline]
pub fn block_edge(plane: &Pixels, above: &[u8], column: usize, row: usize, i: usize) -> [u8; 13] {
    let stride = plane.width;
    let above = &above[column * 16..][..21];
    let (x, y) = (i % 4 * 4, i / 4 * 4);
    let start = (row * 16 + y) * stride + column * 16 + x;
    let mut edge = [LEFT; 13];
    if column > 0 || x > 0 {
        for (y, pixel) in edge[..4].iter_mut().rev().enumerate() {
            *pixel = plane.data[start + y * stride - 1];
        }
    }
    if y == 0 {
        edge[4..].copy_from_slice(&above[x..x + 9]);
    } else {
        let line = start - stride;
        if column > 0 || x > 0 {
            edge[4] = plane.data[line - 1];
        }
        edge[5..9].copy_from_slice(&plane.data[line..line + 4]);
        // The macroblock on the right is not decoded yet, therefore its blocks use the row above the macroblock
        edge[9..].copy_from_slice(if x == 12 { &above[17..21] } else { &plane.data[line + 4..line + 8] });
    }
    edge
}

#[inline]
pub fn add(coefficients: &Coefficients, index: usize, pixels: &mut [u8], stride: usize) {
    let block = &coefficients.blocks[index];
    match coefficients.ends[index] {
        0 | 1 if block[0] == 0 => {}
        0 | 1 => add_dc(block[0], pixels, stride),
        _ => add_block(block, pixels, stride),
    }
}

pub fn add_luma(modes: &MacroblockModes, coefficients: &mut Coefficients, plane: &mut Pixels, column: usize, row: usize) {
    if modes.has_y2() && coefficients.ends[24] > 0 {
        let values = inverse_walsh(&coefficients.blocks[24]);
        for ((block, end), dc) in coefficients.blocks.iter_mut().zip(&mut coefficients.ends).zip(values) {
            block[0] = dc;
            *end = (*end).max(1);
        }
    }
    let stride = plane.width;
    for i in 0..16 {
        let start = (row * 16 + i / 4 * 4) * stride + column * 16 + i % 4 * 4;
        add(coefficients, i, &mut plane.data[start..], stride);
    }
}

pub fn add_chroma(coefficients: &Coefficients, u: &mut Pixels, v: &mut Pixels, column: usize, row: usize) {
    let stride = u.width;
    for i in 0..4 {
        let start = (row * 8 + i / 2 * 4) * stride + column * 8 + i % 2 * 4;
        add(coefficients, 16 + i, &mut u.data[start..], stride);
        add(coefficients, 20 + i, &mut v.data[start..], stride);
    }
}
