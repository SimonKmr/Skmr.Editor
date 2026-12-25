//! Decides how a superblock is split into blocks.

use super::search::{Search, Tried};
use super::sink::Cost;
use super::syntax::Leaf;
use crate::block::*;

/// The best way to code a square block until now, and its picture
#[derive(Default)]
pub struct Level {
    leaves: Vec<Leaf>,
    coefs: Vec<i32>,
    samples: Vec<u16>,
    blocks: Vec<ModeInfo>,
    contexts: Contexts,
    /// Vectors that were found for the whole block, by reference
    pub vectors: [Option<Mv>; 4],
    /// References that are similar enough to be tried for the halves of the block too
    pub is_similar: [bool; 4],
}

/// Everything around a square block that is changed by coding it
#[derive(Clone, Copy, Default)]
struct Contexts {
    above_coefs: [[u8; 16]; 3],
    left_coefs: [[u8; 16]; 3],
    above_partition: [u8; 8],
    left_partition: [u8; 8],
}

#[derive(Clone, Copy)]
struct Square {
    row: usize,
    col: usize,
    size: usize,
}

impl Square {
    fn width(self) -> usize {
        WIDTH_8[self.size]
    }

    /// Of [`Search::levels`], 0 is the largest one
    fn level(self) -> usize {
        3 - self.width().ilog2() as usize
    }
}

impl Search<'_, '_> {
    pub fn run(&mut self) {
        let area = self.tile.area;
        for row in (area.row..area.row_end).step_by(8) {
            self.tile.neighbors.clear_left();
            for col in (area.col..area.col_end).step_by(8) {
                self.search_square(Square { row, col, size: BLOCK_64X64 }, f32::INFINITY);
            }
        }
    }

    fn contexts(&self, at: Square) -> Contexts {
        let neighbors = &self.tile.neighbors;
        let col = at.col - self.tile.area.col;
        let width = at.width();
        let mut contexts = Contexts {
            left_coefs: neighbors.left_coefs,
            left_partition: neighbors.left_partition,
            ..Default::default()
        };
        contexts.above_partition[..width].copy_from_slice(&neighbors.above_partition[col..col + width]);
        for (plane, to) in contexts.above_coefs.iter_mut().enumerate() {
            let shift = (plane > 0) as usize;
            let count = (width * 2) >> shift;
            to[..count].copy_from_slice(&neighbors.above_coefs[plane][(col * 2) >> shift..][..count]);
        }
        contexts
    }

    fn set_contexts(&mut self, at: Square, contexts: &Contexts) {
        let neighbors = &mut self.tile.neighbors;
        let col = at.col - self.tile.area.col;
        let width = at.width();
        neighbors.left_coefs = contexts.left_coefs;
        neighbors.left_partition = contexts.left_partition;
        neighbors.above_partition[col..col + width].copy_from_slice(&contexts.above_partition[..width]);
        for (plane, from) in contexts.above_coefs.iter().enumerate() {
            let shift = (plane > 0) as usize;
            let count = (width * 2) >> shift;
            neighbors.above_coefs[plane][(col * 2) >> shift..][..count].copy_from_slice(&from[..count]);
        }
    }

    /// Moves the blocks since `start` to the level of the square and remembers the picture.
    fn keep(&mut self, at: Square, start: (usize, usize)) {
        let contexts = self.contexts(at);
        let level = &mut self.levels[at.level()];
        level.contexts = contexts;
        level.leaves.clear();
        level.leaves.extend(self.data.leaves.drain(start.0..));
        level.coefs.clear();
        level.coefs.extend(self.data.coefs.drain(start.1..));
        level.samples.clear();
        for (plane, samples) in self.tile.planes.iter().enumerate() {
            let shift = (plane > 0) as usize;
            let (x, y) = (((at.col * 8) >> shift) - samples.start, (at.row * 8) >> shift);
            let size = (at.width() * 8) >> shift;
            for row in &samples.rows[y..y + size] {
                level.samples.extend_from_slice(&row[x..x + size]);
            }
        }
        level.blocks.clear();
        let col = at.col - self.tile.area.col;
        let col_end = (col + at.width()).min(self.tile.area.col_end - self.tile.area.col);
        let row_end = (at.row + at.width()).min(self.tile.frame.rows);
        for row in &self.tile.blocks[at.row..row_end] {
            level.blocks.extend_from_slice(&row[col..col_end]);
        }
    }

    /// The opposite of [`Search::keep`]
    fn restore(&mut self, at: Square) {
        let contexts = self.levels[at.level()].contexts;
        self.set_contexts(at, &contexts);
        let level = &mut self.levels[at.level()];
        self.data.leaves.append(&mut level.leaves);
        self.data.coefs.append(&mut level.coefs);
        let mut from = &level.samples[..];
        for (plane, samples) in self.tile.planes.iter_mut().enumerate() {
            let shift = (plane > 0) as usize;
            let (x, y) = (((at.col * 8) >> shift) - samples.start, (at.row * 8) >> shift);
            let size = (at.width() * 8) >> shift;
            for row in &mut samples.rows[y..y + size] {
                let (first, rest) = from.split_at(size);
                row[x..x + size].copy_from_slice(first);
                from = rest;
            }
        }
        let col = at.col - self.tile.area.col;
        let col_end = (col + at.width()).min(self.tile.area.col_end - self.tile.area.col);
        let row_end = (at.row + at.width()).min(self.tile.frame.rows);
        for (row, from) in self.tile.blocks[at.row..row_end].iter_mut().zip(level.blocks.chunks_exact(col_end - col)) {
            row[col..col_end].copy_from_slice(from);
        }
    }

    /// Codes a square in the best way and returns the cost, or infinity if it would be more than `limit`.
    fn search_square(&mut self, at: Square, limit: f32) -> f32 {
        let Square { row, col, size } = at;
        let (rows, cols) = (self.tile.frame.rows, self.tile.frame.cols);
        if row >= rows || col >= cols {
            return 0.0;
        }
        let width = at.width();
        let half = width / 2;
        let (has_rows, has_cols) = (row + half < rows, col + half < cols);
        let context = self.tile.neighbors.partition_context(row, col - self.tile.area.col, width);
        let sizes: [f32; 4] = std::array::from_fn(|partition| {
            let mut cost = Cost::default();
            self.syntax().partition(&mut cost, context, has_rows, has_cols, partition);
            cost.0 as f32 * self.shared.lambda
        });
        let before = self.contexts(at);
        let start = (self.data.leaves.len(), self.data.coefs.len());
        let mut best = limit;
        let mut is_found = false;
        // If the last try is in the picture, it does not have to be restored.
        let mut is_current = false;
        let mut whole_cost = f32::INFINITY;
        let mut may_split = true;
        self.levels[at.level()].vectors = [None; 4];
        self.levels[at.level()].is_similar = [true; 4];

        if has_rows && has_cols {
            let tried = self.search_block(self.position(row, col, size), best - sizes[PARTITION_NONE]);
            whole_cost = tried.cost + sizes[PARTITION_NONE];
            may_split = !self.is_good_enough(at, &tried);
            if whole_cost < best {
                self.commit(self.position(row, col, size), tried.leaf, &tried.levels);
                self.tile.neighbors.set_partition(row, col - self.tile.area.col, width, size);
                self.keep(at, start);
                (best, is_found, is_current) = (whole_cost, true, true);
            }
        }
        if may_split {
            if is_found {
                self.set_contexts(at, &before);
            }
            let cost = self.search_split(at, sizes[PARTITION_SPLIT], best);
            if cost < best {
                self.keep(at, start);
                (best, is_found, is_current) = (cost, true, true);
            } else {
                self.data.leaves.truncate(start.0);
                self.data.coefs.truncate(start.1);
                is_current = false;
            }
            // If the parts are much better than the whole, half of it is not good either.
            let may_be_better = !(has_rows && has_cols) || best > whole_cost * self.shared.effort.min_split_gain;
            for partition in [PARTITION_HORIZONTAL, PARTITION_VERTICAL] {
                let is_possible = if partition == PARTITION_HORIZONTAL { has_cols } else { has_rows };
                if size == BLOCK_8X8 || !self.shared.effort.uses_rectangles || !is_possible || !may_be_better {
                    continue;
                }
                self.set_contexts(at, &before);
                let cost = self.search_halves(at, partition, sizes[partition], best);
                if cost < best {
                    self.keep(at, start);
                    (best, is_found, is_current) = (cost, true, true);
                } else {
                    self.data.leaves.truncate(start.0);
                    self.data.coefs.truncate(start.1);
                    is_current = false;
                }
            }
        }
        if !is_found {
            self.set_contexts(at, &before);
            return f32::INFINITY;
        }
        if is_current {
            let level = &mut self.levels[at.level()];
            self.data.leaves.append(&mut level.leaves);
            self.data.coefs.append(&mut level.coefs);
        } else {
            self.restore(at);
        }
        best
    }

    pub fn position(&self, row: usize, col: usize, size: usize) -> Position {
        Position { row, col, size, has_above: row > 0, has_left: col > self.tile.area.col }
    }

    /// If smaller blocks can hardly be better
    fn is_good_enough(&self, at: Square, tried: &Tried) -> bool {
        if !tried.leaf.block.is_skipped || !tried.leaf.block.is_inter() {
            return false;
        }
        let samples = (at.width() * at.width() * 64) as f32;
        tried.cost < samples * self.shared.accepted_cost
    }

    fn search_split(&mut self, at: Square, size_cost: f32, limit: f32) -> f32 {
        let part = PARTITIONS[PARTITION_SPLIT][at.size];
        if at.size == BLOCK_8X8 {
            if !self.shared.effort.uses_small_blocks {
                return f32::INFINITY;
            }
            let position = self.position(at.row, at.col, part);
            let tried = self.search_small_block(position, limit - size_cost);
            let cost = tried.cost + size_cost;
            if cost < limit {
                self.commit(position, tried.leaf, &tried.levels);
                self.tile.neighbors.set_partition(at.row, at.col - self.tile.area.col, 1, part);
            }
            return cost;
        }
        let half = at.width() / 2;
        let mut cost = size_cost;
        for (y, x) in [(0, 0), (0, half), (half, 0), (half, half)] {
            cost += self.search_square(Square { row: at.row + y, col: at.col + x, size: part }, limit - cost);
            if cost >= limit {
                return f32::INFINITY;
            }
        }
        cost
    }

    fn search_halves(&mut self, at: Square, partition: usize, size_cost: f32, limit: f32) -> f32 {
        let half = at.width() / 2;
        let part = PARTITIONS[partition][at.size];
        let second = if partition == PARTITION_HORIZONTAL { (half, 0) } else { (0, half) };
        let mut cost = size_cost;
        for (y, x) in [(0, 0), second] {
            let (row, col) = (at.row + y, at.col + x);
            if row >= self.tile.frame.rows || col >= self.tile.frame.cols {
                continue;
            }
            let position = self.position(row, col, part);
            let tried = self.search_block(position, limit - cost);
            cost += tried.cost;
            if cost >= limit {
                return f32::INFINITY;
            }
            self.commit(position, tried.leaf, &tried.levels);
        }
        self.tile.neighbors.set_partition(at.row, at.col - self.tile.area.col, at.width(), part);
        cost
    }
}
