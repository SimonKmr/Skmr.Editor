//! Reads the mode of a block: sizes, references, motion vectors ... (sections 6.4.5 to 6.4.20).

use crate::adapt::MvCounts;
use crate::block::*;
use crate::boolreader::BoolReader;
use crate::contexts;
use crate::header::SWITCHABLE;
use crate::mvpred::{is_small, BestMvs};
use crate::prob_tables::{KEY_UV_MODE, KEY_Y_MODE};
use crate::probs::{MvProbs, ReferenceMode, TxMode};
use crate::tile::Tile;
use crate::trees;
use codex_common::{Error, Result};

type Neighbor<'a> = Option<&'a ModeInfo>;

impl Tile<'_, '_> {
    pub fn read_mode(&mut self, at: Position) -> Result<ModeInfo> {
        let col = at.col - self.area.col;
        let above = at.has_above.then(|| self.blocks[at.row - 1][col]);
        let left = at.has_left.then(|| self.blocks[at.row][col - 1]);
        let (above, left) = (above.as_ref(), left.as_ref());
        let mut block = ModeInfo { size: at.size as u8, ..Default::default() };
        if self.frame.header.is_intra {
            if self.frame.segmentation.updates_map {
                block.segment = self.r.tree(&trees::SEGMENT, &self.frame.segmentation.tree) as u8;
            }
            block.is_skipped = self.read_skip(&block, above, left);
            block.tx = self.read_tx(at.size, true, above, left);
            self.read_key_modes(&mut block, above, left);
            return Ok(block);
        }
        block.segment = self.read_segment(at);
        block.is_skipped = self.read_skip(&block, above, left);
        let is_inter = self.read_is_inter(&block, above, left);
        block.tx = self.read_tx(at.size, !block.is_skipped || !is_inter, above, left);
        if is_inter {
            block.references = self.read_references(&block, above, left)?;
            self.read_inter_mode(at, &mut block, above, left)?;
        } else {
            self.read_intra_modes(&mut block);
        }
        Ok(block)
    }

    fn predicted_segment(&self, at: Position) -> u8 {
        let cols = self.frame.cols;
        let end = (at.col + WIDTH_8[at.size]).min(cols);
        let row_end = (at.row + HEIGHT_8[at.size]).min(self.frame.rows);
        let rows = (at.row..row_end).flat_map(|row| &self.frame.previous_segments[row * cols..][at.col..end]);
        rows.copied().min().unwrap_or(0)
    }

    fn read_segment(&mut self, at: Position) -> u8 {
        let segmentation = self.frame.segmentation;
        if !segmentation.is_enabled {
            return 0;
        }
        if !segmentation.updates_map {
            return self.predicted_segment(at);
        }
        if segmentation.is_temporal {
            let col = at.col - self.area.col;
            let neighbors = &mut self.neighbors;
            let above = &mut neighbors.above_segment_predicted[col..][..WIDTH_8[at.size]];
            let left = &mut neighbors.left_segment_predicted[at.row & 7..][..HEIGHT_8[at.size]];
            let context = above[0] as usize + left[0] as usize;
            let is_predicted = self.r.read(segmentation.predicted[context]);
            above.fill(is_predicted);
            left.fill(is_predicted);
            if is_predicted {
                return self.predicted_segment(at);
            }
        }
        self.r.tree(&trees::SEGMENT, &segmentation.tree) as u8
    }

    fn read_skip(&mut self, block: &ModeInfo, above: Neighbor, left: Neighbor) -> bool {
        if self.frame.segments[block.segment as usize].is_skipped {
            return true;
        }
        let is_skipped = |block: Neighbor| block.is_some_and(|block| block.is_skipped) as usize;
        let context = is_skipped(above) + is_skipped(left);
        let skip = self.r.read(self.frame.probs.skip[context]);
        self.counts.skip[context][skip as usize] += 1;
        skip
    }

    fn read_tx(&mut self, size: usize, can_select: bool, above: Neighbor, left: Neighbor) -> u8 {
        let max = MAX_TX[size];
        let limit = match self.frame.tx_mode {
            TxMode::Largest(limit) => limit,
            TxMode::Select => 3,
        };
        if !can_select || self.frame.tx_mode != TxMode::Select || size < BLOCK_8X8 {
            return max.min(limit);
        }
        let context = contexts::tx(above, left, max);
        let probs = self.frame.probs;
        let tx;
        match max {
            1 => {
                tx = self.r.tree(&trees::TX_8, &probs.tx_8[context]);
                self.counts.tx_8[context][tx] += 1;
            }
            2 => {
                tx = self.r.tree(&trees::TX_16, &probs.tx_16[context]);
                self.counts.tx_16[context][tx] += 1;
            }
            _ => {
                tx = self.r.tree(&trees::TX_32, &probs.tx_32[context]);
                self.counts.tx_32[context][tx] += 1;
            }
        }
        tx as u8
    }

    /// Reads a mode for every part of a block. `read` gets the modes until now and the index of the part.
    fn read_sub_modes(size: usize, mut read: impl FnMut(&[u8; 4], usize) -> u8) -> [u8; 4] {
        if size >= BLOCK_8X8 {
            return [read(&[0; 4], 0); 4];
        }
        let mut modes = [0; 4];
        for y in (0..2).step_by(HEIGHT_4[size]) {
            for x in (0..2).step_by(WIDTH_4[size]) {
                let mode = read(&modes, y * 2 + x);
                for part in [y * 2 + x, y * 2 + 1, 2 + x, 3] {
                    if part >= y * 2 + x {
                        modes[part] = mode;
                    }
                }
            }
        }
        modes
    }

    fn read_key_modes(&mut self, block: &mut ModeInfo, above: Neighbor, left: Neighbor) {
        let above = above.map_or([DC; 4], |block| block.sub_modes);
        let left = left.map_or([DC; 4], |block| block.sub_modes);
        block.sub_modes = Self::read_sub_modes(block.size as usize, |modes, part| {
            let above = if part >= 2 { modes[part - 2] } else { above[part + 2] };
            let left = if part & 1 == 1 { modes[part - 1] } else { left[part + 1] };
            self.r.tree(&trees::INTRA_MODE, &KEY_Y_MODE[above as usize][left as usize]) as u8
        });
        block.mode = block.sub_modes[3];
        block.uv_mode = self.r.tree(&trees::INTRA_MODE, &KEY_UV_MODE[block.mode as usize]) as u8;
    }

    fn read_intra_modes(&mut self, block: &mut ModeInfo) {
        let size = block.size as usize;
        let probs = self.frame.probs;
        let context = (size / 3).min(3);
        block.sub_modes = Self::read_sub_modes(size, |_, _| {
            let mode = self.r.tree(&trees::INTRA_MODE, &probs.y_mode[context]);
            self.counts.y_mode[context][mode] += 1;
            mode as u8
        });
        block.mode = block.sub_modes[3];
        let uv_mode = self.r.tree(&trees::INTRA_MODE, &probs.uv_mode[block.mode as usize]);
        self.counts.uv_mode[block.mode as usize][uv_mode] += 1;
        block.uv_mode = uv_mode as u8;
    }

    fn read_is_inter(&mut self, block: &ModeInfo, above: Neighbor, left: Neighbor) -> bool {
        if let Some(reference) = self.frame.segments[block.segment as usize].reference {
            return reference > 0;
        }
        let context = contexts::is_inter(above, left);
        let is_inter = self.r.read(self.frame.probs.is_inter[context]);
        self.counts.is_inter[context][is_inter as usize] += 1;
        is_inter
    }

    fn read_references(&mut self, block: &ModeInfo, above: Neighbor, left: Neighbor) -> Result<[i8; 2]> {
        if let Some(reference) = self.frame.segments[block.segment as usize].reference {
            return Ok([reference as i8, 0]);
        }
        let probs = self.frame.probs;
        let references = &self.frame.compound;
        let is_compound = match self.frame.reference_mode {
            ReferenceMode::Single => false,
            ReferenceMode::Compound => true,
            ReferenceMode::Select => {
                let context = contexts::is_compound(above, left, references.fixed);
                let is_compound = self.r.read(probs.is_compound[context]);
                self.counts.is_compound[context][is_compound as usize] += 1;
                is_compound
            }
        };
        if is_compound {
            let fixed_index = self.frame.header.sign_bias[references.fixed as usize] as usize;
            let context = contexts::compound_reference(above, left, references, 1 - fixed_index);
            let choice = self.r.read(probs.compound_reference[context]) as usize;
            self.counts.compound_reference[context][choice] += 1;
            let mut both = [references.variable[choice]; 2];
            both[fixed_index] = references.fixed;
            return Ok(both);
        }
        let context = contexts::is_last(above, left);
        let is_other = self.r.read(probs.single_reference[context][0]);
        self.counts.single_reference[context][0][is_other as usize] += 1;
        if !is_other {
            return Ok([1, 0]);
        }
        let context = contexts::is_golden(above, left);
        let is_alternative = self.r.read(probs.single_reference[context][1]);
        self.counts.single_reference[context][1][is_alternative as usize] += 1;
        Ok([2 + is_alternative as i8, 0])
    }

    fn read_inter_mode(&mut self, at: Position, block: &mut ModeInfo, above: Neighbor, left: Neighbor) -> Result<()> {
        let count = 1 + block.is_compound() as usize;
        let mut best = [BestMvs::default(); 2];
        let mut context = 0;
        for (best, &reference) in best.iter_mut().zip(&block.references).take(count) {
            let found = self.find_mvs(at, reference, None);
            // It is the same for both references.
            context = found.mode_context;
            *best = self.best_mvs(at, &found);
        }
        if self.frame.segments[block.segment as usize].is_skipped {
            if at.size < BLOCK_8X8 {
                return Err(Error::Invalid("a small block in a segment without data"));
            }
            block.mode = ZERO;
        } else if at.size >= BLOCK_8X8 {
            block.mode = self.read_mv_mode(context);
        }
        block.filter = self.frame.header.filter;
        if block.filter == SWITCHABLE {
            let context = contexts::filter(above, left);
            let filter = self.r.tree(&trees::FILTER, &self.frame.probs.filter[context]);
            self.counts.filter[context][filter] += 1;
            block.filter = filter as u8;
        }
        if at.size >= BLOCK_8X8 {
            for (mvs, best) in block.mvs.iter_mut().zip(&best).take(count) {
                *mvs = [self.read_mv(block.mode, best, best.nearest); 4];
            }
            return Ok(());
        }
        for y in (0..2).step_by(HEIGHT_4[at.size]) {
            for x in (0..2).step_by(WIDTH_4[at.size]) {
                let part = y * 2 + x;
                block.mode = self.read_mv_mode(context);
                let mut mvs = [Mv::default(); 2];
                for (i, best) in best.iter().enumerate().take(count) {
                    let mut near = *best;
                    if block.mode == NEAREST || block.mode == NEAR {
                        let found = self.find_mvs(at, block.references[i], Some(part));
                        near = BestMvs::for_part(&found, part, &block.mvs[i]);
                    }
                    mvs[i] = self.read_mv(block.mode, &near, best.nearest);
                }
                for (all, mv) in block.mvs.iter_mut().zip(mvs).take(count) {
                    for part in [part, y * 2 + 1, 2 + x, 3] {
                        if part >= y * 2 + x {
                            all[part] = mv;
                        }
                    }
                }
            }
        }
        Ok(())
    }

    fn read_mv_mode(&mut self, context: usize) -> u8 {
        let mode = self.r.tree(&trees::INTER_MODE, &self.frame.probs.inter_mode[context]);
        self.counts.inter_mode[context][mode] += 1;
        NEAREST + mode as u8
    }

    /// `best` is the start for new vectors.
    fn read_mv(&mut self, mode: u8, near: &BestMvs, best: Mv) -> Mv {
        match mode {
            NEAREST => return near.nearest,
            NEAR => return near.near,
            NEW => {}
            _ => return Mv::default(),
        }
        let has_eighths = self.frame.header.has_eighths && is_small(best);
        let probs = self.frame.probs;
        let joint = self.r.tree(&trees::MV_JOINT, &probs.mv_joint);
        self.counts.mv_joint[joint] += 1;
        let mut read = |i: usize| read_mv_part(&mut self.r, &probs.mv[i], &mut self.counts.mv[i], has_eighths);
        let row = if joint >= 2 { read(0) } else { 0 };
        let col = if joint & 1 == 1 { read(1) } else { 0 };
        Mv { row: best.row.wrapping_add(row as i16), col: best.col.wrapping_add(col as i16) }
    }
}

fn read_mv_part(r: &mut BoolReader, probs: &MvProbs, counts: &mut MvCounts, has_eighths: bool) -> i32 {
    let is_negative = r.read(probs.sign);
    counts.sign[is_negative as usize] += 1;
    let class = r.tree(&trees::MV_CLASS, &probs.class);
    counts.class[class] += 1;
    let mut size;
    if class == 0 {
        let whole = r.read(probs.class0_bit) as usize;
        counts.class0_bit[whole] += 1;
        let fraction = r.tree(&trees::MV_FRACTION, &probs.class0_fraction[whole]);
        counts.class0_fraction[whole][fraction] += 1;
        let eighth = !has_eighths || r.read(probs.class0_eighth);
        counts.class0_eighth[eighth as usize] += 1;
        size = (whole << 3 | fraction << 1 | eighth as usize) as i32 + 1;
    } else {
        let mut whole = 0;
        for i in 0..class {
            let bit = r.read(probs.bits[i]) as usize;
            counts.bits[i][bit] += 1;
            whole |= bit << i;
        }
        let fraction = r.tree(&trees::MV_FRACTION, &probs.fraction);
        counts.fraction[fraction] += 1;
        let eighth = !has_eighths || r.read(probs.eighth);
        counts.eighth[eighth as usize] += 1;
        size = 2 << (class + 2);
        size += (whole << 3 | fraction << 1 | eighth as usize) as i32 + 1;
    }
    if is_negative {
        -size
    } else {
        size
    }
}
