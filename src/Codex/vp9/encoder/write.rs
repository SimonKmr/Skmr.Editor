//! Writes or counts all blocks of a tile.

use super::sink::Sink;
use super::syntax::{Around, Leaf, Syntax};
use super::tokens::write_coefs;
use crate::block::*;
use crate::probs::Probs;
use crate::residual::tx_type;
use crate::scan::scan;
use crate::tile::{FrameContext, Neighbors, TileArea};

/// The result of all decisions in a tile, in the order in which they are stored
#[derive(Default)]
pub struct TileData {
    pub leaves: Vec<Leaf>,
    /// For every transform block of a block that is not skipped the number of levels and the levels themselves
    pub coefs: Vec<i32>,
}

struct Writer<'a, S> {
    syntax: Syntax<'a>,
    area: TileArea,
    blocks: &'a [ModeInfo],
    neighbors: Neighbors,
    leaves: std::slice::Iter<'a, Leaf>,
    coefs: &'a [i32],
    contexts: [u8; 1024],
    sink: &'a mut S,
}

/// `blocks` are those of the whole frame.
pub fn write_tile(
    sink: &mut impl Sink,
    frame: &FrameContext,
    probs: &Probs,
    blocks: &[ModeInfo],
    area: TileArea,
    data: &TileData,
) {
    let mut writer = Writer {
        syntax: Syntax { frame, probs },
        area,
        blocks,
        neighbors: Neighbors::new(area.col_end - area.col),
        leaves: data.leaves.iter(),
        coefs: &data.coefs,
        contexts: [0; 1024],
        sink,
    };
    for row in (area.row..area.row_end).step_by(8) {
        writer.neighbors.clear_left();
        for col in (area.col..area.col_end).step_by(8) {
            writer.partition(row, col, BLOCK_64X64);
        }
    }
}

impl<S: Sink> Writer<'_, S> {
    fn partition(&mut self, row: usize, col: usize, size: usize) {
        let frame = self.syntax.frame;
        if row >= frame.rows || col >= frame.cols {
            return;
        }
        let Some(next) = self.leaves.as_slice().first() else { return };
        // The size of the next block says which partition it is.
        let next = next.block.size as usize;
        let partition = (0..3).find(|&partition| PARTITIONS[partition][size] == next).unwrap_or(PARTITION_SPLIT);
        let width = WIDTH_8[size];
        let half = width / 2;
        let (has_rows, has_cols) = (row + half < frame.rows, col + half < frame.cols);
        let tile_col = col - self.area.col;
        let context = self.neighbors.partition_context(row, tile_col, width);
        self.syntax.partition(self.sink, context, has_rows, has_cols, partition);
        if partition == PARTITION_SPLIT && size > BLOCK_8X8 {
            for (row, col) in [(row, col), (row, col + half), (row + half, col), (row + half, col + half)] {
                self.partition(row, col, PARTITIONS[PARTITION_SPLIT][size]);
            }
            return;
        }
        self.block();
        if size > BLOCK_8X8
            && (partition == PARTITION_HORIZONTAL && has_rows || partition == PARTITION_VERTICAL && has_cols)
        {
            self.block();
        }
        self.neighbors.set_partition(row, tile_col, width, PARTITIONS[partition][size]);
    }

    fn block(&mut self) {
        let Some(leaf) = self.leaves.next() else { return };
        let cols = self.syntax.frame.cols;
        let index = leaf.row * cols + leaf.col;
        let around = Around {
            above: (leaf.row > 0).then(|| &self.blocks[index - cols]),
            left: (leaf.col > self.area.col).then(|| &self.blocks[index - 1]),
        };
        self.syntax.block(self.sink, leaf, around);
        self.coefs(leaf);
    }

    fn coefs(&mut self, leaf: &Leaf) {
        let Syntax { frame, probs } = self.syntax;
        let block = &leaf.block;
        let col = leaf.col - self.area.col;
        for plane in 0..3 {
            let layout = PlaneLayout::new(frame, leaf.row, leaf.col, block, plane);
            let (above_start, left_start) = ((col * 2) >> layout.shift, ((leaf.row & 7) * 2) >> layout.shift);
            let above = &mut self.neighbors.above_coefs[plane][above_start..above_start + layout.width];
            let left = &mut self.neighbors.left_coefs[plane][left_start..left_start + layout.height];
            if block.is_skipped {
                above.fill(0);
                left.fill(0);
                continue;
            }
            let (tx, is_color, is_inter) = (layout.tx, (plane > 0) as usize, block.is_inter() as usize);
            for (x, y) in layout.transforms() {
                let kind = tx_type(block, plane, tx, (y * 2 + x) & 3, false);
                let (count, rest) = self.coefs.split_first().unwrap_or((&0, &[]));
                let (levels, rest) = rest.split_at(*count as usize);
                self.coefs = rest;
                write_coefs(
                    self.sink,
                    &probs.coef[tx][is_color][is_inter],
                    |c| &mut c.coef[tx][is_color][is_inter],
                    scan(tx, kind),
                    levels,
                    layout.context(above, left, x, y),
                    &mut self.contexts,
                    frame.format.bit_depth,
                );
                layout.set_context(above, left, x, y, !levels.is_empty());
            }
        }
    }
}

/// The transform blocks of one plane of a block, in units of 4 samples
#[derive(Clone, Copy)]
pub struct PlaneLayout {
    pub tx: usize,
    /// Only 4:2:0 is supported, so this is for both directions.
    pub shift: u32,
    pub width: usize,
    pub height: usize,
    /// Until the edge of the frame
    pub visible: (usize, usize),
}

impl PlaneLayout {
    pub fn new(frame: &FrameContext, row: usize, col: usize, block: &ModeInfo, plane: usize) -> Self {
        let shift = (plane > 0) as u32;
        let tx = if plane > 0 { block.uv_tx(1, 1) } else { block.tx } as usize;
        let size = (block.size as usize).max(BLOCK_8X8);
        let (width, height) = (WIDTH_4[size] >> shift, HEIGHT_4[size] >> shift);
        let visible = ((((frame.cols - col) * 2) >> shift).min(width), (((frame.rows - row) * 2) >> shift).min(height));
        PlaneLayout { tx, shift, width, height, visible }
    }

    pub fn transforms(self) -> impl Iterator<Item = (usize, usize)> {
        let step = 1 << self.tx;
        let columns = self.visible.0;
        (0..self.visible.1).step_by(step).flat_map(move |y| (0..columns).step_by(step).map(move |x| (x, y)))
    }

    #[inline(always)]
    pub fn context(&self, above: &[u8], left: &[u8], x: usize, y: usize) -> usize {
        let is_set = |contexts: &[u8]| contexts.iter().any(|&context| context != 0) as usize;
        is_set(&above[x..x + (1 << self.tx)]) + is_set(&left[y..y + (1 << self.tx)])
    }

    /// Contexts beyond the edge of the frame stay zero.
    #[inline(always)]
    pub fn set_context(&self, above: &mut [u8], left: &mut [u8], x: usize, y: usize, has_coefs: bool) {
        let step = 1 << self.tx;
        for (contexts, start, end) in [(above, x, self.visible.0), (left, y, self.visible.1)] {
            for (i, context) in contexts[start..start + step].iter_mut().enumerate() {
                *context = (has_coefs && start + i < end) as u8;
            }
        }
    }
}
