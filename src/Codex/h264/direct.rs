//! Direct prediction: motion that is not coded, but follows from other blocks or pictures. Chapter 8.4.1.2.

use crate::lists::RefId;
use crate::macroblock::SliceDecoder;
use crate::picture::{Mv, OldKind, OldMotion, Reference};
use crate::slice::Structure;
use crate::work::*;

/// What is the same for all macroblocks of a slice
pub struct Direct {
    /// First picture of the second list, from which the motion is taken
    source: Option<RefId>,
    is_source_long_term: bool,
    /// For frames: which field of the source is closer in time
    parity: usize,
}

/// How lines of the source have to be converted
#[derive(Clone, Copy, PartialEq, Eq)]
enum Conversion {
    None,
    FrameToField,
    FieldToFrame,
}

impl Direct {
    pub fn new(job: &Job, slice: &Slice) -> Self {
        let source = slice.lists[1].first().copied().filter(|_| slice.is_b());
        let reference = source.and_then(|source| job.references.get(source.index()));
        let parity = reference.map_or(0, |reference| {
            let poc = job.poc[0].min(job.poc[1]);
            let distance = |i: usize| (reference.poc[i] as i64 - poc as i64).abs();
            (distance(0) >= distance(1)) as usize
        });
        Direct { source, is_source_long_term: reference.is_some_and(|reference| reference.is_long_term), parity }
    }
}

/// Factor for a vector to a picture at another distance in time. None if the vector stays as it is.
pub fn time_scale(current: i32, first: i32, second: i32) -> Option<i32> {
    let distance = |a: i32, b: i32| (a as i64 - b as i64).clamp(-128, 127) as i32;
    let (tb, td) = (distance(current, first), distance(second, first));
    if td == 0 {
        return None;
    }
    let tx = (16384 + (td / 2).abs()) / td;
    Some(((tb * tx + 32) >> 6).clamp(-1024, 1023))
}

impl SliceDecoder<'_> {
    pub fn reference(&self, picture: RefId) -> &Reference {
        // The last one stands for everything that is missing
        &self.job.references[picture.index().min(self.job.references.len() - 1)]
    }

    /// When the current macroblock is shown, a picture or one field
    pub fn current_poc(&self) -> i32 {
        match self.structure() {
            Structure::Frame => self.job.poc[0].min(self.job.poc[1]),
            structure => self.job.poc[structure.parity()],
        }
    }

    /// Calculates the motion of all 8x8 blocks of which the bit in `mask` is set. The motion around the macroblock has to be loaded.
    pub fn predict_direct(&mut self, mask: u32) -> codex_common::Result<()> {
        if self.direct.source.is_none() {
            return Err(crate::macroblock::DAMAGED);
        }
        if self.sps.is_direct_8x8 {
            self.mb.flags |= if mask == 15 { QUARTERS } else { 0 };
        }
        if self.header.is_spatial_direct {
            self.predict_spatial(mask);
        } else {
            self.predict_temporal(mask);
        }
        if mask == 15 && (0..2).all(|list| self.motion.mv[list] == [self.motion.mv[list][0]; 16] && self.motion.index[list] == [self.motion.index[list][0]; 4]) {
            self.mb.flags |= QUARTERS | WHOLE;
        }
        Ok(())
    }

    fn predict_spatial(&mut self, mask: u32) {
        let mut expected = self.expect_direct();
        let is_nothing = expected[0].0 < 0 && expected[1].0 < 0;
        if is_nothing {
            expected = [(0, Mv::default()); 2];
        }
        let pictures = [0, 1].map(|list| if expected[list].0 < 0 { RefId::NONE } else { self.picture(list, expected[list].0) });
        // Blocks that do not move in the source do not move here either.
        let can_stop = [0, 1].map(|list| expected[list].0 == 0 && expected[list].1 != Mv::default());
        let is_source_needed = !self.direct.is_source_long_term && can_stop != [false; 2];
        for quarter in (0..4).filter(|quarter| mask >> quarter & 1 != 0) {
            for list in 0..2 {
                self.motion.index[list][quarter] = expected[list].0;
                self.motion.picture[list][quarter] = pictures[list];
            }
            let first = quarter / 2 * 8 + quarter % 2 * 2;
            let is_still = |motion: OldMotion| motion.kind == OldKind::First && motion.mv.x.abs() <= 1 && motion.mv.y.abs() <= 1;
            let corner = quarter / 2 * 12 + quarter % 2 * 3;
            let is_quarter_still = self.sps.is_direct_8x8 && is_source_needed && is_still(self.source_motion(corner).0);
            for block in [first, first + 1, first + 4, first + 5] {
                let is_still = is_quarter_still || !self.sps.is_direct_8x8 && is_source_needed && is_still(self.source_motion(block).0);
                for list in 0..2 {
                    self.motion.mv[list][block] = if is_still && can_stop[list] { Mv::default() } else { expected[list].1 };
                }
            }
        }
    }

    fn predict_temporal(&mut self, mask: u32) {
        let second_picture = self.picture(1, 0);
        let second_poc = self.reference(second_picture).poc(second_picture.structure());
        let poc = self.current_poc();
        for quarter in (0..4).filter(|quarter| mask >> quarter & 1 != 0) {
            let first = quarter / 2 * 8 + quarter % 2 * 2;
            let corner = quarter / 2 * 12 + quarter % 2 * 3;
            let (old, conversion) = self.source_motion(if self.sps.is_direct_8x8 { corner } else { first });
            let index = if old.kind == OldKind::Intra { 0 } else { self.find_first(old, conversion) };
            let picture = self.picture(0, index);
            let reference = self.reference(picture);
            let scale = if reference.is_long_term { None } else { time_scale(poc, reference.poc(picture.structure()), second_poc) };
            self.motion.index[0][quarter] = index;
            self.motion.index[1][quarter] = 0;
            self.motion.picture[0][quarter] = picture;
            self.motion.picture[1][quarter] = second_picture;
            for block in [first, first + 1, first + 4, first + 5] {
                let mut mv = if self.sps.is_direct_8x8 { old.mv } else { self.source_motion(block).0.mv };
                match conversion {
                    Conversion::None => {}
                    Conversion::FrameToField => mv.y /= 2,
                    Conversion::FieldToFrame => mv.y = mv.y.wrapping_mul(2),
                }
                let scaled = match scale {
                    Some(scale) => {
                        let apply = |value: i16| (scale * value as i32 + 128) >> 8;
                        Mv::new(apply(mv.x), apply(mv.y))
                    }
                    None => mv,
                };
                self.motion.mv[0][block] = scaled;
                self.motion.mv[1][block] = Mv { x: scaled.x.wrapping_sub(mv.x), y: scaled.y.wrapping_sub(mv.y) };
            }
        }
    }

    /// Index in the first list for the picture that the source refers to
    fn find_first(&mut self, old: OldMotion, conversion: Conversion) -> i8 {
        let structure = self.structure();
        let wanted = match (structure, conversion) {
            (Structure::Frame, _) => Structure::Frame,
            (_, Conversion::FrameToField) => structure,
            _ => old.structure,
        };
        let is_field_of_frame = self.is_mbaff && self.is_field_mb;
        let found = self.slice.lists[0].iter().position(|entry| {
            self.reference(*entry).frame == old.frame && (is_field_of_frame || entry.structure() == wanted)
        });
        match found {
            Some(index) if is_field_of_frame => (index * 2 + (wanted != structure) as usize) as i8,
            Some(index) => index as i8,
            None => {
                // Not allowed, but x264 does it without direct prediction (direct=none). Then other decoders take the first picture too.
                self.work.is_missing |= self.job.references.iter().all(|reference| reference.frame != old.frame);
                0
            }
        }
    }

    /// Motion of the source at the same place, for a block of the current macroblock
    fn source_motion(&self, block: usize) -> (OldMotion, Conversion) {
        let (x, y) = (block % 4, block / 4);
        let source = self.direct.source.unwrap_or(RefId::NONE);
        let reference = self.reference(source);
        let (width, column) = (self.width, self.x);
        let lower = self.y & 1;
        let structure = self.structure();
        // Fields of a pair are pictures with half of the lines, otherwise their macroblocks alternate in a frame.
        let (field, frame) = (&reference.pictures, &reference.pictures[0]);
        if structure.is_field() {
            // Line of the pair of macroblocks in a frame
            let pair = if self.is_mbaff { self.y / 2 } else { self.y };
            if reference.is_field_pair {
                let parity = if self.is_mbaff { lower } else { source.structure().parity() };
                return (field[parity].motion(pair * width + column, x, y).0, Conversion::None);
            }
            // The parity of the reference does not matter here
            let upper = pair * 2 * width + column;
            let (motion, is_field) = frame.motion(upper + structure.parity() * width, x, y);
            if is_field {
                return (motion, Conversion::None);
            }
            return (frame.motion(upper + y / 2 * width, x, y * 2 % 4).0, Conversion::FrameToField);
        }
        let half = lower * 2 + y / 2;
        if reference.is_field_pair {
            return (field[self.direct.parity].motion(self.y / 2 * width + column, x, half).0, Conversion::FieldToFrame);
        }
        let (motion, is_field) = frame.motion(self.index, x, y);
        if !is_field {
            return (motion, Conversion::None);
        }
        let upper = self.index - lower * width;
        (frame.motion(upper + self.direct.parity * width, x, half).0, Conversion::FieldToFrame)
    }
}
