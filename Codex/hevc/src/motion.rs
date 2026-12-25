//! Motion vectors: reading, and prediction from other blocks and pictures.

use crate::contexts as ctx;
use crate::ctu::{Block, Part, SliceDecoder};
use crate::picture::{Mv, OldMotion, Picture};
use crate::slice::{Header, SliceType};
use crate::work::*;

/// A prediction block
#[derive(Clone, Copy)]
pub struct Area {
    pub x: usize,
    pub y: usize,
    pub w: usize,
    pub h: usize,
}

/// Derives the candidates for motion from neighbours and other pictures. Decoder and encoder find the neighbours in different ways,
/// therefore they are passed as a function from a position to the motion there.
pub struct Rules<'a> {
    pub job: &'a Job,
    pub header: &'a Header,
    /// For both lists the index in `Job::references`
    pub lists: &'a [Vec<u8>; 2],
    /// No picture in the lists comes after the current one
    pub is_low_delay: bool,
}

impl SliceDecoder<'_> {
    /// Reads and predicts all parts of a coding block. Returns whether the last one was merged.
    pub fn inter_block(&mut self, block: &Block, is_skipped: bool) -> bool {
        let size = 1 << block.log2;
        let (half, quarter) = (size / 2, size / 4);
        // Positions and sizes of the parts inside of the block
        let whole = [(0, 0, size, size); 4];
        let (parts, count) = match block.part {
            Part::Whole => (whole, 1),
            Part::Rows => ([(0, 0, size, half), (0, half, size, half), whole[0], whole[0]], 2),
            Part::Columns => ([(0, 0, half, size), (half, 0, half, size), whole[0], whole[0]], 2),
            Part::Quarters => ([(0, 0, half, half), (half, 0, half, half), (0, half, half, half), (half, half, half, half)], 4),
            Part::Up => ([(0, 0, size, quarter), (0, quarter, size, size - quarter), whole[0], whole[0]], 2),
            Part::Down => ([(0, 0, size, size - quarter), (0, size - quarter, size, quarter), whole[0], whole[0]], 2),
            Part::Left => ([(0, 0, quarter, size), (quarter, 0, size - quarter, size), whole[0], whole[0]], 2),
            Part::Right => ([(0, 0, size - quarter, size), (size - quarter, 0, quarter, size), whole[0], whole[0]], 2),
        };
        let mut is_merged = false;
        for (index, &(dx, dy, w, h)) in parts[..count].iter().enumerate() {
            let area = Area { x: block.x + dx, y: block.y + dy, w, h };
            is_merged = is_skipped || self.cabac.bin(ctx::MERGE_FLAG);
            let motion = if is_merged {
                let index_of_list = self.merge_index();
                self.merge(block, area, index, index_of_list)
            } else {
                self.explicit_motion(block, area, index)
            };
            let start = (area.y >> 2) * self.work.units + (area.x >> 2);
            for line in 0..h >> 2 {
                let start = start + line * self.work.units;
                self.work.motion[start..start + (w >> 2)].fill(motion);
            }
            if index > 0 {
                self.mark_edges(area.x, area.y, if dy > 0 { w >> 2 } else { 0 }, if dx > 0 { h >> 2 } else { 0 }, LEFT_PU, TOP_PU);
            }
            self.predict(area.x, area.y, w, h, &motion);
        }
        is_merged
    }

    fn merge_index(&mut self) -> usize {
        let max = self.header.max_merge - 1;
        if max == 0 || !self.cabac.bin(ctx::MERGE_INDEX) {
            return 0;
        }
        let mut index = 1;
        while index < max && self.cabac.bypass() {
            index += 1;
        }
        index
    }

    fn explicit_motion(&mut self, block: &Block, area: Area, index: usize) -> Motion {
        let mut used = [true, false];
        if self.header.kind == SliceType::B {
            let depth = (self.sps.log2_ctb - block.log2) as usize;
            let is_both = area.w + area.h != 12 && self.cabac.bin(ctx::INTER_DIR + depth);
            if is_both {
                used = [true, true];
            } else if self.cabac.bin(ctx::INTER_DIR + 4) {
                used = [false, true];
            }
        }
        let mut motion = Motion::NONE;
        let mut difference = [Mv::default(); 2];
        let mut choice = [false; 2];
        for list in 0..2 {
            if !used[list] {
                continue;
            }
            let reference = self.ref_index(list);
            motion.index[list] = reference as i8;
            motion.picture[list] = self.segment.lists[list][reference];
            if !(list == 1 && self.header.mvd_l1_zero && used[0]) {
                difference[list] = self.mv_difference();
            }
            choice[list] = self.cabac.bin(ctx::MVP_FLAG);
        }
        for list in 0..2 {
            if used[list] {
                let find = |x: isize, y: isize| self.neighbour(block, area, index, x, y);
                let base = self.rules().predict_mv(find, area, list, motion.picture[list], choice[list] as usize);
                motion.mv[list] = Mv { x: base.x.wrapping_add(difference[list].x), y: base.y.wrapping_add(difference[list].y) };
            }
        }
        motion
    }

    fn ref_index(&mut self, list: usize) -> usize {
        let max = self.header.ref_count[list] - 1;
        let mut index = 0;
        while index < max {
            let bin = if index < 2 { self.cabac.bin(ctx::REF_INDEX + index) } else { self.cabac.bypass() };
            if !bin {
                break;
            }
            index += 1;
        }
        index
    }

    fn mv_difference(&mut self) -> Mv {
        let is_big = [self.cabac.bin(ctx::MVD_GREATER0), self.cabac.bin(ctx::MVD_GREATER0)];
        let is_bigger = is_big.map(|is_big| is_big && self.cabac.bin(ctx::MVD_GREATER1));
        let mut read = |i: usize| {
            if !is_big[i] {
                return 0;
            }
            let mut value = 1;
            if is_bigger[i] {
                let mut k = 1;
                value = 2;
                while self.cabac.bypass() {
                    value += 1 << k;
                    k += 1;
                    if k > 15 {
                        self.is_damaged = true;
                        return 0;
                    }
                }
                value += self.cabac.bypass_bits(k) as i32;
            }
            if self.cabac.bypass() { -value as i16 } else { value as i16 }
        };
        Mv { x: read(0), y: read(1) }
    }

    /// Motion at a position, if it can be used for the part of the block at `area`.
    fn neighbour(&self, block: &Block, area: Area, index: usize, x: isize, y: isize) -> Option<Motion> {
        let is_inside = |value: isize, start: usize| value >= start as isize && value < (start + (1 << block.log2)) as isize;
        if is_inside(x, block.x) && is_inside(y, block.y) {
            // The third quarter is not decoded yet when the second one is
            if block.part == Part::Quarters && index == 1 && y >= (area.y + area.h) as isize && x < area.x as isize {
                return None;
            }
        } else if !self.is_available(area.x, area.y, x, y) {
            return None;
        }
        let unit = (y as usize >> 2) * self.work.units + (x as usize >> 2);
        if self.work.info[unit] & INTRA != 0 {
            return None;
        }
        Some(self.work.motion[unit])
    }

    fn merge(&self, block: &Block, mut area: Area, mut index: usize, wanted: usize) -> Motion {
        let is_small = area.w + area.h == 12;
        let level = self.pps.log2_merge_level;
        let mut part = block.part;
        let mut common = *block;
        if level > 2 && block.log2 == 3 {
            // All parts have the same candidates
            area = Area { x: block.x, y: block.y, w: 8, h: 8 };
            index = 0;
            part = Part::Whole;
            common.part = part;
        }
        let find = |x: isize, y: isize| self.neighbour(&common, area, index, x, y);
        let mut motion = self.rules().merge(find, area, index, part, wanted);
        if is_small && motion.is_used(0) && motion.is_used(1) {
            motion.clear(1);
        }
        motion
    }

    fn rules(&self) -> Rules<'_> {
        Rules { job: self.job, header: self.header, lists: &self.segment.lists, is_low_delay: self.is_low_delay }
    }
}

impl Rules<'_> {
    /// The merge candidate with the index `wanted`. `index` is the one of the part in the block.
    pub fn merge(&self, neighbour: impl Fn(isize, isize) -> Option<Motion>, area: Area, index: usize, part: Part, wanted: usize) -> Motion {
        let level = self.job.params.pps.log2_merge_level;
        let (x, y) = (area.x as isize, area.y as isize);
        let (right, bottom) = (x + area.w as isize, y + area.h as isize);
        let find = |nx: isize, ny: isize| {
            if x >> level == nx >> level && y >> level == ny >> level {
                return None;
            }
            neighbour(nx, ny)
        };
        let mut list = [Motion::NONE; 5];
        let mut count = 0;
        macro_rules! push {
            ($motion:expr) => {
                if let Some(motion) = $motion {
                    if count == wanted {
                        return motion;
                    }
                    list[count] = motion;
                    count += 1;
                }
            };
        }

        let is_second = index == 1;
        let left = if is_second && matches!(part, Part::Columns | Part::Left | Part::Right) { None } else { find(x - 1, bottom - 1) };
        push!(left);
        let above = if is_second && matches!(part, Part::Rows | Part::Up | Part::Down) { None } else { find(right - 1, y - 1) };
        push!(above.filter(|_| above != left));
        let above_right = find(right, y - 1);
        push!(above_right.filter(|_| above_right != above));
        let below_left = find(x - 1, bottom);
        push!(below_left.filter(|_| below_left != left));
        if count < 4 {
            let corner = find(x - 1, y - 1);
            push!(corner.filter(|_| corner != left && corner != above));
        }

        let is_b = self.header.kind == SliceType::B;
        let max = self.header.max_merge;
        if count < max && self.header.temporal_mvp {
            let mut motion = Motion::NONE;
            for side in 0..if is_b { 2 } else { 1 } {
                let picture = self.lists[side][0];
                if let Some(mv) = self.temporal_mv(area, side, picture) {
                    motion.mv[side] = mv;
                    motion.index[side] = 0;
                    motion.picture[side] = picture;
                }
            }
            push!(Some(motion).filter(|&motion| motion != Motion::NONE));
        }

        // Combinations of two candidates
        let original = count;
        if is_b && original > 1 && original < max {
            const PAIRS: [(usize, usize); 12] =
                [(0, 1), (1, 0), (0, 2), (2, 0), (1, 2), (2, 1), (0, 3), (3, 0), (1, 3), (3, 1), (2, 3), (3, 2)];
            for &(first, second) in &PAIRS[..original * (original - 1)] {
                let (a, b) = (list[first], list[second]);
                if a.is_used(0) && b.is_used(1) && (a.picture[0] != b.picture[1] || a.mv[0] != b.mv[1]) {
                    list[count] = Motion { mv: [a.mv[0], b.mv[1]], index: [a.index[0], b.index[1]], picture: [a.picture[0], b.picture[1]] };
                    count += 1;
                    if count == max {
                        break;
                    }
                }
            }
        }
        if wanted < count {
            return list[wanted];
        }

        // No movement, for the first pictures of the lists
        let refs = self.header.ref_count;
        let available = if is_b { refs[0].min(refs[1]) } else { refs[0] };
        let reference = if wanted - count < available { wanted - count } else { 0 };
        let mut motion = Motion::NONE;
        for side in 0..if is_b { 2 } else { 1 } {
            motion.index[side] = reference as i8;
            motion.picture[side] = self.lists[side][reference];
        }
        motion
    }

    fn poc_distance(&self, picture: u8) -> i32 {
        self.job.picture.poc.wrapping_sub(self.job.references[picture as usize].picture.poc)
    }

    fn is_long_term(&self, picture: u8) -> bool {
        self.job.references[picture as usize].is_long_term
    }

    /// Prediction for a motion vector that points to `target`.
    pub fn predict_mv(&self, neighbour: impl Fn(isize, isize) -> Option<Motion>, area: Area, list: usize, target: u8, choice: usize) -> Mv {
        let (x, y) = (area.x as isize, area.y as isize);
        let (right, bottom) = (x + area.w as isize, y + area.h as isize);
        let sides = [list, 1 - list];
        let exact = |motion: &Motion| sides.into_iter().find(|&side| motion.is_used(side) && motion.picture[side] == target).map(|side| motion.mv[side]);
        let scaled = |motion: &Motion| {
            let is_long_term = self.is_long_term(target);
            let side = sides.into_iter().find(|&side| motion.is_used(side) && self.is_long_term(motion.picture[side]) == is_long_term)?;
            let mv = motion.mv[side];
            Some(if is_long_term { mv } else { scale(mv, self.poc_distance(motion.picture[side]), self.poc_distance(target)) })
        };

        let left = [neighbour(x - 1, bottom), neighbour(x - 1, bottom - 1)];
        let has_left = left.iter().any(Option::is_some);
        let mut a = left.iter().flatten().find_map(exact).or_else(|| left.iter().flatten().find_map(scaled));

        let above = [
            neighbour(right, y - 1),
            neighbour(right - 1, y - 1),
            neighbour(x - 1, y - 1),
        ];
        let mut b = above.iter().flatten().find_map(exact);
        if !has_left {
            if b.is_some() {
                a = b;
            }
            b = above.iter().flatten().find_map(scaled);
        }

        let mut candidates = [Mv::default(); 2];
        let mut count = 0;
        for mv in [a, b].into_iter().flatten() {
            if count == 0 || candidates[0] != mv {
                candidates[count] = mv;
                count += 1;
            }
        }
        if count <= choice && self.header.temporal_mvp {
            if let Some(mv) = self.temporal_mv(area, list, target) {
                candidates[count] = mv;
            }
        }
        candidates[choice]
    }

    /// Motion of an earlier picture at the same place
    fn temporal_mv(&self, area: Area, list: usize, target: u8) -> Option<Mv> {
        let source = self.lists[self.header.collocated_list][self.header.collocated_index];
        let source = &*self.job.references[source as usize].picture;
        let (right, bottom) = (area.x + area.w, area.y + area.h);
        let is_same_row = area.y >> self.job.params.sps.log2_ctb == bottom >> self.job.params.sps.log2_ctb;
        if is_same_row && right < self.job.params.sps.width && bottom < self.job.params.sps.height {
            if let Some(mv) = self.old_mv(source, right, bottom, list, target) {
                return Some(mv);
            }
        }
        self.old_mv(source, area.x + area.w / 2, area.y + area.h / 2, list, target)
    }

    fn old_mv(&self, source: &Picture, x: usize, y: usize, list: usize, target: u8) -> Option<Mv> {
        let row = source.row(y >> self.job.params.sps.log2_ctb);
        let line = (y & ((1 << self.job.params.sps.log2_ctb) - 1)) >> 4;
        let motion: &OldMotion = row.motion.get(line * self.job.params.sps.width.div_ceil(16) + (x >> 4))?;
        let side = match motion.is_used {
            [false, false] => return None,
            [true, false] => 0,
            [false, true] => 1,
            _ if self.is_low_delay => list,
            _ => 1 - self.header.collocated_list,
        };
        if motion.is_long_term[side] != self.is_long_term(target) {
            return None;
        }
        if motion.is_long_term[side] {
            return Some(motion.mv[side]);
        }
        Some(scale(motion.mv[side], source.poc.wrapping_sub(motion.poc[side]), self.poc_distance(target)))
    }
}

/// Adapts a vector over the distance `from` to the distance `to`.
fn scale(mv: Mv, from: i32, to: i32) -> Mv {
    let from = from.clamp(-128, 127);
    let to = to.clamp(-128, 127);
    if from == to || from == 0 {
        return mv;
    }
    let inverse = (16384 + from.abs() / 2) / from;
    let factor = ((to * inverse + 32) >> 6).clamp(-4096, 4095);
    let apply = |value: i16| {
        let product = factor * value as i32;
        (product.signum() * ((product.abs() + 127) >> 8)).clamp(-32768, 32767) as i16
    };
    Mv { x: apply(mv.x), y: apply(mv.y) }
}
