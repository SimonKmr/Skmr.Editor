//! Walks through the blocks of a column of tiles.

use crate::adapt::Counts;
use crate::block::*;
use crate::boolreader::BoolReader;
use crate::frame::Picture;
use crate::header::{Format, Header, Segment, Segmentation};
use crate::inter::{Prediction, Reference};
use crate::prob_tables::KEY_PARTITION;
use crate::probs::{CompoundReferences, Probs, ReferenceMode, TxMode};
use crate::residual::Coefs;
use crate::trees;
use codex_common::Result;

/// What all tiles of a frame have in common
#[derive(Clone)]
pub struct FrameContext<'a> {
    pub header: &'a Header,
    pub format: Format,
    pub segmentation: &'a Segmentation,
    /// Without any changes if segmentation is disabled
    pub segments: [Segment; 8],
    pub probs: &'a Probs,
    pub tx_mode: TxMode,
    pub reference_mode: ReferenceMode,
    pub compound: CompoundReferences,
    pub references: [Option<Reference<'a>>; 3],
    /// Blocks of the previous frame, if motion vectors are predicted from it
    pub previous: Option<&'a [ModeInfo]>,
    pub previous_segments: &'a [u8],
    /// Size of the frame in units of 8 samples
    pub cols: usize,
    pub rows: usize,
    /// By segment, luma or chroma, and first or other coefficients
    pub quantizers: [[[i32; 2]; 2]; 8],
}

/// The samples of a column of tiles in one plane
pub struct TilePlane<'a> {
    pub rows: Vec<&'a mut [u16]>,
    /// Column in the picture of the first sample
    pub start: usize,
}

/// Position of a tile in units of 8 samples
#[derive(Clone, Copy)]
pub struct TileArea {
    pub row: usize,
    pub row_end: usize,
    pub col: usize,
    pub col_end: usize,
}

/// Information about the blocks above and on the left, which selects the probabilities.
/// Those on the left are only for the current superblock.
pub struct Neighbors {
    pub above_partition: Vec<u8>,
    pub left_partition: [u8; 8],
    pub above_segment_predicted: Vec<bool>,
    pub left_segment_predicted: [bool; 8],
    /// If there were coefficients, for every 4 samples of each plane
    pub above_coefs: [Vec<u8>; 3],
    pub left_coefs: [[u8; 16]; 3],
}

pub struct Tile<'a, 'f> {
    pub frame: &'f FrameContext<'f>,
    pub r: BoolReader<'f>,
    pub area: TileArea,
    /// Rows of the whole frame, columns of this tile
    pub blocks: Vec<&'a mut [ModeInfo]>,
    pub planes: [TilePlane<'a>; 3],
    pub neighbors: Neighbors,
    pub counts: Box<Counts>,
    pub coefs: Box<Coefs>,
    pub prediction: Box<Prediction>,
}

/// Splits the lines of a buffer at `bounds`, so that every part can be changed by another thread.
pub fn split_columns<'a, T>(data: &'a mut [T], stride: usize, bounds: &[usize]) -> Vec<Vec<&'a mut [T]>> {
    let mut parts: Vec<Vec<_>> = bounds[1..].iter().map(|_| Vec::with_capacity(data.len() / stride)).collect();
    for mut row in data.chunks_exact_mut(stride) {
        for (part, bound) in parts.iter_mut().zip(bounds.windows(2)) {
            let (left, right) = row.split_at_mut(bound[1] - bound[0]);
            part.push(left);
            row = right;
        }
    }
    parts
}

/// Start of tile number `tile`, in units of 8 samples
pub fn tile_start(tile: usize, size: usize, tiles_log2: u32) -> usize {
    ((tile * size.div_ceil(8)) >> tiles_log2 << 3).min(size)
}

/// The part of the picture and of the blocks that belongs to a column of tiles
pub struct TileColumn<'a> {
    pub col: usize,
    pub col_end: usize,
    blocks: Vec<&'a mut [ModeInfo]>,
    planes: [TilePlane<'a>; 3],
}

pub fn split_into_tiles<'a>(
    frame: &FrameContext,
    picture: &'a mut Picture,
    blocks: &'a mut [ModeInfo],
) -> Vec<TileColumn<'a>> {
    let tiles_log2 = frame.header.tile_cols_log2;
    let starts: Vec<_> = (0..=1 << tiles_log2).map(|i| tile_start(i, frame.cols, tiles_log2)).collect();
    let mut planes: Vec<_> = Vec::new();
    for (i, plane) in picture.planes.iter_mut().enumerate() {
        let shift = if i > 0 { frame.format.shift_x } else { 0 };
        let mut bounds: Vec<_> = starts.iter().map(|start| (start * 8) >> shift).collect();
        *bounds.last_mut().unwrap() = plane.stride;
        let parts = split_columns(&mut plane.data, plane.stride, &bounds);
        planes.push(parts.into_iter().zip(bounds).map(|(rows, start)| TilePlane { rows, start }));
    }
    let mut columns = Vec::new();
    for (blocks, bounds) in split_columns(blocks, frame.cols, &starts).into_iter().zip(starts.windows(2)) {
        let planes = [0, 1, 2].map(|i| planes[i].next().unwrap());
        columns.push(TileColumn { col: bounds[0], col_end: bounds[1], blocks, planes });
    }
    columns
}

/// Decodes all tiles, each column of them in its own thread. `data` has a list for each column.
pub fn decode_tiles(
    frame: &FrameContext,
    data: &[Vec<&[u8]>],
    picture: &mut Picture,
    blocks: &mut [ModeInfo],
    threads: usize,
) -> Result<Vec<Box<Counts>>> {
    let jobs = data.iter().zip(split_into_tiles(frame, picture, blocks)).collect();
    let run = |(data, column): (&Vec<&[u8]>, _)| decode_column(frame, data, column);
    crate::threads::run_all(jobs, threads, run).into_iter().collect()
}

fn decode_column(frame: &FrameContext, data: &[&[u8]], column: TileColumn) -> Result<Box<Counts>> {
    let mut tile = Tile::new(frame, column, BoolReader::new(data[0])?);
    for (row, data) in data.iter().enumerate() {
        tile.r = BoolReader::new(data)?;
        tile.area.row = tile_start(row, frame.rows, frame.header.tile_rows_log2);
        tile.area.row_end = tile_start(row + 1, frame.rows, frame.header.tile_rows_log2);
        tile.decode()?;
    }
    Ok(tile.counts)
}

impl Neighbors {
    /// `width` is the one of the tile in units of 8 samples.
    pub fn new(width: usize) -> Self {
        let width = width.next_multiple_of(8);
        Neighbors {
            above_partition: vec![0; width],
            left_partition: [0; 8],
            above_segment_predicted: vec![false; width],
            left_segment_predicted: [false; 8],
            above_coefs: [0, 1, 2].map(|_| vec![0; width * 2]),
            left_coefs: [[0; 16]; 3],
        }
    }

    /// At the start of a row of superblocks
    pub fn clear_left(&mut self) {
        self.left_partition = [0; 8];
        self.left_segment_predicted = [false; 8];
        self.left_coefs = [[0; 16]; 3];
    }

    /// Selects the probabilities for the partition of a square block. `col` is relative to the tile.
    pub fn partition_context(&self, row: usize, col: usize, width: usize) -> usize {
        // Every size that is smaller sets one more bit.
        let bit = 8 >> width.ilog2();
        let above = self.above_partition[col..col + width].iter().any(|&sizes| sizes & bit != 0);
        let left = self.left_partition[row & 7..][..width].iter().any(|&sizes| sizes & bit != 0);
        width.ilog2() as usize * 4 + left as usize * 2 + above as usize
    }

    /// Stores that a square block consists of blocks with the size `part`.
    pub fn set_partition(&mut self, row: usize, col: usize, width: usize, part: usize) {
        self.above_partition[col..col + width].fill(15 >> WIDTH_4[part].ilog2());
        self.left_partition[row & 7..][..width].fill(15 >> HEIGHT_4[part].ilog2());
    }
}

impl<'a, 'f> Tile<'a, 'f> {
    /// The area has all rows of the frame.
    pub fn new(frame: &'f FrameContext<'f>, column: TileColumn<'a>, r: BoolReader<'f>) -> Self {
        let TileColumn { col, col_end, blocks, planes } = column;
        Tile {
            frame,
            r,
            area: TileArea { row: 0, row_end: frame.rows, col, col_end },
            blocks,
            planes,
            neighbors: Neighbors::new(col_end - col),
            counts: Box::default(),
            coefs: Box::default(),
            prediction: Box::default(),
        }
    }
}

impl Tile<'_, '_> {
    fn decode(&mut self) -> Result<()> {
        for row in (self.area.row..self.area.row_end).step_by(8) {
            self.neighbors.clear_left();
            for col in (self.area.col..self.area.col_end).step_by(8) {
                self.decode_partition(row, col, BLOCK_64X64)?;
            }
            self.r.check_end()?;
        }
        Ok(())
    }

    fn decode_partition(&mut self, row: usize, col: usize, size: usize) -> Result<()> {
        if row >= self.frame.rows || col >= self.frame.cols {
            return Ok(());
        }
        let width = WIDTH_8[size];
        let half = width / 2;
        let has_rows = row + half < self.frame.rows;
        let has_cols = col + half < self.frame.cols;
        let partition = self.read_partition(row, col, width, has_rows, has_cols);
        let part = PARTITIONS[partition][size];
        if part < BLOCK_8X8 || partition == PARTITION_NONE {
            self.decode_block(row, col, part)?;
        } else if partition == PARTITION_HORIZONTAL {
            self.decode_block(row, col, part)?;
            if has_rows {
                self.decode_block(row + half, col, part)?;
            }
        } else if partition == PARTITION_VERTICAL {
            self.decode_block(row, col, part)?;
            if has_cols {
                self.decode_block(row, col + half, part)?;
            }
        } else {
            self.decode_partition(row, col, part)?;
            self.decode_partition(row, col + half, part)?;
            self.decode_partition(row + half, col, part)?;
            self.decode_partition(row + half, col + half, part)?;
        }
        if size == BLOCK_8X8 || partition != PARTITION_SPLIT {
            self.neighbors.set_partition(row, col - self.area.col, width, part);
        }
        Ok(())
    }

    fn read_partition(&mut self, row: usize, col: usize, width: usize, has_rows: bool, has_cols: bool) -> usize {
        let context = self.neighbors.partition_context(row, col - self.area.col, width);
        let table = if self.frame.header.is_intra { &KEY_PARTITION } else { &self.frame.probs.partition };
        let probs = &table[context];
        let partition = match (has_rows, has_cols) {
            (true, true) => self.r.tree(&trees::PARTITION, probs),
            (false, true) if !self.r.read(probs[1]) => PARTITION_HORIZONTAL,
            (true, false) if !self.r.read(probs[2]) => PARTITION_VERTICAL,
            _ => PARTITION_SPLIT,
        };
        self.counts.partition[context][partition] += 1;
        partition
    }

    fn decode_block(&mut self, row: usize, col: usize, size: usize) -> Result<()> {
        let position = Position { row, col, size, has_above: row > 0, has_left: col > self.area.col };
        let mut block = self.read_mode(position)?;
        let has_coefs = self.reconstruct(position, &block)?;
        if block.is_inter() && size >= BLOCK_8X8 && !has_coefs {
            block.is_skipped = true;
        }
        let start = col - self.area.col;
        let end = (col + WIDTH_8[size]).min(self.area.col_end) - self.area.col;
        let row_end = (row + HEIGHT_8[size]).min(self.frame.rows);
        for blocks in &mut self.blocks[row..row_end] {
            blocks[start..end].fill(block);
        }
        Ok(())
    }
}
