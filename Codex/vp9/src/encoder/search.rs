//! What the decisions about the blocks of a tile have in common.

use super::cost::BIT;
use super::metrics::View;
use super::motion::{EdgeMemory, MvCosts};
use super::partition::Level;
use super::quantize::{Quantizer, Rd, Scratch};
use super::sink::Cost;
use super::syntax::{Around, Leaf, Syntax};
use super::tokens::CoefCosts;
use super::write::{PlaneLayout, TileData};
use super::Effort;
use crate::block::*;
use crate::encoder::forward::{transform, Difference};
use crate::encoder::metrics::{subtract, Block};
use crate::frame::Picture;
use crate::intra;
use crate::residual::{tx_type, Extent};
use crate::scan::{scan, TxType};
use crate::tile::{FrameContext, Tile};

/// The same for all tiles of a frame
pub struct Shared<'a> {
    pub frame: &'a FrameContext<'a>,
    pub source: &'a Picture,
    pub coef_costs: CoefCosts,
    pub mv_costs: MvCosts,
    /// Error in the units of [`Rd`] that is as bad as 1/512 bit
    pub lambda: f32,
    /// The same for a sum of absolute differences, with or without a transform
    pub lambda_satd: f32,
    pub lambda_sad: f32,
    /// Difference of each sample with which a block is similar enough
    pub good_sad: f32,
    /// Cost of each sample below which a block without coefficients is not split
    pub accepted_cost: f32,
    /// Error of 8x8 samples for which no coefficients are tried
    pub negligible_error: f32,
    /// Which of the references are different ones
    pub uses_reference: [bool; 3],
    pub effort: Effort,
}

pub struct Search<'a, 'f> {
    pub tile: Tile<'a, 'f>,
    pub shared: &'f Shared<'f>,
    pub data: TileData,
    pub levels: [Level; 4],
    pub memory: Box<EdgeMemory>,
    difference: Box<Difference>,
    coefs: Box<[i32; 1024]>,
    scratch: Box<Scratch>,
}

/// Position of a transform block
#[derive(Clone, Copy)]
pub struct Place {
    pub plane: usize,
    /// Relative to the block, in units of 4 samples
    pub x: usize,
    pub y: usize,
}

impl<'a, 'f> Search<'a, 'f> {
    pub fn new(tile: Tile<'a, 'f>, shared: &'f Shared<'f>) -> Self {
        Search {
            tile,
            shared,
            data: TileData::default(),
            levels: Default::default(),
            memory: vec![0; size_of::<EdgeMemory>() / 2].into_boxed_slice().try_into().unwrap(),
            difference: Box::new([0; 1024]),
            coefs: Box::new([0; 1024]),
            scratch: Box::default(),
        }
    }

    /// The part of the first plane inside of the frame, which is rounded up to 8 samples
    pub fn visible_size(&self, at: Position) -> (usize, usize) {
        let frame = self.tile.frame;
        (8 * WIDTH_8[at.size].min(frame.cols - at.col), 8 * HEIGHT_8[at.size].min(frame.rows - at.row))
    }

    pub fn source_view(&self, at: Position, plane: usize) -> View<'f> {
        let shift = (plane > 0) as usize;
        let plane = &self.shared.source.planes[plane];
        View { data: &plane.data, stride: plane.stride }.at((at.col * 8) >> shift, (at.row * 8) >> shift)
    }

    pub fn syntax(&self) -> Syntax<'f> {
        Syntax { frame: self.shared.frame, probs: self.shared.frame.probs }
    }

    /// Copies of the blocks above and on the left
    pub fn around(&self, at: Position) -> [Option<ModeInfo>; 2] {
        let col = at.col - self.tile.area.col;
        let above = at.has_above.then(|| self.tile.blocks[at.row - 1][col]);
        [above, at.has_left.then(|| self.tile.blocks[at.row][col - 1])]
    }

    pub fn layout(&self, at: Position, block: &ModeInfo, plane: usize) -> PlaneLayout {
        PlaneLayout::new(self.tile.frame, at.row, at.col, block, plane)
    }

    /// Copies of the contexts of a block in one plane
    pub fn coef_contexts(&self, at: Position, layout: &PlaneLayout, plane: usize) -> [[u8; 16]; 2] {
        let (above, left) = self.context_start(at, layout.shift);
        let mut contexts = [[0; 16]; 2];
        let neighbors = &self.tile.neighbors;
        contexts[0][..layout.width].copy_from_slice(&neighbors.above_coefs[plane][above..above + layout.width]);
        contexts[1][..layout.height].copy_from_slice(&neighbors.left_coefs[plane][left..left + layout.height]);
        contexts
    }

    fn context_start(&self, at: Position, shift: u32) -> (usize, usize) {
        (((at.col - self.tile.area.col) * 2) >> shift, ((at.row & 7) * 2) >> shift)
    }

    /// Column in the tile and row in the frame of the first sample
    pub fn start(&self, at: Position, place: Place) -> (usize, usize) {
        let shift = (place.plane > 0) as usize;
        let start = self.tile.planes[place.plane].start;
        (((at.col * 8) >> shift) - start + place.x * 4, ((at.row * 8) >> shift) + place.y * 4)
    }

    pub fn predict_intra(&mut self, at: Position, layout: &PlaneLayout, place: Place, mode: u8) {
        let frame = self.tile.frame;
        let shift = layout.shift;
        let position = self.start(at, place);
        let plane = &mut self.tile.planes[place.plane];
        let edges = intra::Available {
            left: at.has_left || place.x > 0,
            above: at.has_above || place.y > 0,
            above_right: place.x + (1 << layout.tx) < layout.width,
        };
        let last = (((frame.cols * 8) >> shift) - 1 - plane.start, ((frame.rows * 8) >> shift) - 1);
        intra::predict(&mut plane.rows, position, last, layout.tx, mode, edges, frame.format.bit_depth);
    }

    /// Difference between source and prediction, returns its error in the units of [`Rd`].
    fn subtract(&mut self, at: Position, layout: &PlaneLayout, place: Place) -> u64 {
        let Place { plane, x, y } = place;
        let step = 1 << layout.tx;
        let (column, row) = self.start(at, place);
        let rows = &self.tile.planes[plane].rows[row..];
        let source = self.source_view(at, plane).at(x * 4, y * 4);
        let visible = (4 * step.min(layout.visible.0 - x), 4 * step.min(layout.visible.1 - y));
        64 * subtract(source, Block { rows, x: column }, 4 * step, visible, &mut self.difference)
    }

    /// Transforms the difference between source and prediction, and adds the levels to `to`.
    pub fn code(
        &mut self,
        at: Position,
        block: &ModeInfo,
        layout: &PlaneLayout,
        place: Place,
        contexts: &mut [[u8; 16]; 2],
        to: &mut Vec<i32>,
    ) -> Rd {
        let error = self.subtract(at, layout, place);
        let Place { plane, x, y } = place;
        let kind = tx_type(block, plane, layout.tx, (y * 2 + x) & 3, false);
        let quantizer = self.quantizer(block, plane, layout.tx, kind);
        let [above, left] = contexts;
        let context = layout.context(above, left, x, y);
        let start = to.len();
        let rd = if quantizer.is_negligible(error) {
            to.push(0);
            Rd { rate: quantizer.empty_size(context), error: error as f32 }
        } else {
            transform(&self.difference, &mut self.coefs, layout.tx, kind, self.tile.frame.format.bit_depth);
            quantizer.run(&self.coefs, context, to, &mut self.scratch)
        };
        layout.set_context(above, left, x, y, to[start] > 0);
        rd
    }

    /// Estimates the result of [`Search::code`].
    pub fn estimate(&mut self, at: Position, block: &ModeInfo, layout: &PlaneLayout, place: Place) -> Rd {
        let error = self.subtract(at, layout, place);
        let Place { plane, x, y } = place;
        let kind = tx_type(block, plane, layout.tx, (y * 2 + x) & 3, false);
        let quantizer = self.quantizer(block, plane, layout.tx, kind);
        if quantizer.is_negligible(error) {
            return Rd { rate: BIT / 2, error: error as f32 };
        }
        transform(&self.difference, &mut self.coefs, layout.tx, kind, self.tile.frame.format.bit_depth);
        quantizer.estimate(&self.coefs)
    }

    fn quantizer(&self, block: &ModeInfo, plane: usize, tx: usize, kind: TxType) -> Quantizer<'f> {
        Quantizer {
            steps: scan(tx, kind),
            quantizers: self.shared.frame.quantizers[0][(plane > 0) as usize],
            is_largest: tx == 3,
            costs: self.shared.coef_costs.block(tx, plane > 0, block.is_inter()),
            lambda: self.shared.lambda,
            bit_depth: self.tile.frame.format.bit_depth,
        }
    }

    /// Adds the difference like the decoder. `levels` starts with the number of levels.
    pub fn add_levels(&mut self, at: Position, block: &ModeInfo, layout: &PlaneLayout, place: Place, levels: &[i32]) {
        let levels = &levels[1..=levels[0] as usize];
        if levels.is_empty() {
            return;
        }
        let tx = layout.tx;
        let kind = tx_type(block, place.plane, tx, (place.y * 2 + place.x) & 3, false);
        let quantizer = self.quantizer(block, place.plane, tx, kind);
        let (column, row) = self.start(at, place);
        let mut extent = Extent { count: levels.len(), ..Default::default() };
        let values = &mut self.tile.coefs.values;
        for (i, (step, &level)) in quantizer.steps.iter().zip(levels).enumerate() {
            if level != 0 {
                let position = step.position as usize;
                let value = quantizer.value(level.abs(), i == 0);
                extent.sum += value as u32;
                extent.last = extent.last.max(position);
                extent.bits |= position;
                values[position] = if level < 0 { -value } else { value };
            }
        }
        let rows = &mut self.tile.planes[place.plane].rows[row..][..4 << tx];
        let max = (1 << self.tile.frame.format.bit_depth) - 1;
        crate::transform::add(rows, column, values, tx, kind, &extent, max);
    }

    /// Builds the final picture of a block and stores the block for its neighbors. `levels` has those of all planes if
    /// the block is not skipped.
    pub fn commit(&mut self, at: Position, leaf: Leaf, mut levels: &[i32]) {
        let block = &leaf.block;
        for plane in 0..3 {
            let layout = self.layout(at, block, plane);
            if block.is_inter() {
                // All references of the block exist.
                let _ = self.tile.predict_inter(at, block, plane);
            }
            let mut contexts = [[0; 16]; 2];
            for (x, y) in layout.transforms() {
                let place = Place { plane, x, y };
                if !block.is_inter() {
                    let mode = match plane {
                        0 if at.size < BLOCK_8X8 => block.sub_modes[(y * 2 + x) & 3],
                        0 => block.mode,
                        _ => block.uv_mode,
                    };
                    self.predict_intra(at, &layout, place, mode);
                }
                if !block.is_skipped {
                    let (first, rest) = levels.split_at(1 + levels[0] as usize);
                    self.add_levels(at, block, &layout, place, first);
                    let [above, left] = &mut contexts;
                    layout.set_context(above, left, x, y, first[0] > 0);
                    self.data.coefs.extend_from_slice(first);
                    levels = rest;
                }
            }
            let (above, left) = self.context_start(at, layout.shift);
            let neighbors = &mut self.tile.neighbors;
            neighbors.above_coefs[plane][above..above + layout.width].copy_from_slice(&contexts[0][..layout.width]);
            neighbors.left_coefs[plane][left..left + layout.height].copy_from_slice(&contexts[1][..layout.height]);
        }
        let area = self.tile.area;
        let end = (at.col + WIDTH_8[at.size]).min(area.col_end) - area.col;
        let row_end = (at.row + HEIGHT_8[at.size]).min(self.tile.frame.rows);
        for blocks in &mut self.tile.blocks[at.row..row_end] {
            blocks[at.col - area.col..end].fill(leaf.block);
        }
        self.data.leaves.push(leaf);
    }

    /// Size of something in 1/512 bit
    pub fn size(&self, write: impl FnOnce(&Syntax, &mut Cost)) -> u32 {
        let mut cost = Cost::default();
        write(&self.syntax(), &mut cost);
        cost.0
    }
}

/// The result of a complete try
pub struct Tried {
    pub leaf: Leaf,
    pub levels: Vec<i32>,
    pub cost: f32,
}

pub fn references(around: &[Option<ModeInfo>; 2]) -> Around<'_> {
    Around { above: around[0].as_ref(), left: around[1].as_ref() }
}
