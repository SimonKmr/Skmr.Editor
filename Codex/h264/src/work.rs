//! State of the picture that is being decoded. Every thread has its own and uses it again for the next picture.

use crate::deblock;
use crate::lists::RefId;
use crate::picture::{Mv, OldKind, OldMotion, Outcome, Picture, Pool, Reference, ROW};
use crate::pps::Params;
use crate::slice::{Header, SliceType, Structure};
use crate::sps::Sps;
use codex_common::{Error, Frame, Plane};
use std::sync::Arc;

/// A slice with its own NAL unit
pub struct Slice {
    pub header: Header,
    /// The picture parameter set can be different in every slice.
    pub params: Arc<Params>,
    pub lists: [Vec<RefId>; 2],
    pub data: Vec<u8>,
    /// Where the macroblocks begin, in bits
    pub start: u32,
}

/// Everything that is needed to decode a picture
pub struct Job {
    pub picture: Arc<Picture>,
    pub poc: [i32; 2],
    pub is_reference: bool,
    /// The last one stands for missing pictures
    pub references: Vec<Reference>,
    pub slices: Vec<Slice>,
    pub pool: Arc<Pool>,
    /// The first field if this is the second one
    pub first_field: Option<Arc<Picture>>,
    pub timestamp: i64,
    /// What went wrong before the decoding, the picture is still needed as reference
    pub error: Option<Error>,
    /// The video says that the picture is right although it can refer to missing ones.
    pub is_recovered: bool,
}

/// Bits of `Mb::flags`
pub const INTRA: u16 = 1;
/// Intra prediction with 4x4 or 8x8
pub const INTRA_NXN: u16 = 2;
pub const INTRA_16X16: u16 = 4;
pub const PCM: u16 = 8;
pub const SKIP: u16 = 16;
/// Motion of the whole macroblock comes from other blocks
pub const DIRECT: u16 = 32;
/// Lines of one field in a frame
pub const FIELD: u16 = 64;
pub const TRANSFORM_8X8: u16 = 128;
/// Everywhere the same motion
pub const WHOLE: u16 = 256;
/// The motion only differs between blocks of 8x8
pub const QUARTERS: u16 = 512;

/// What later macroblocks and the deblocking filter have to know about a macroblock
#[derive(Clone)]
pub struct Mb {
    /// Index in `Job::slices` plus 1, 0 if it is not decoded
    pub slice: u32,
    pub flags: u16,
    pub qp: i8,
    /// Which 8x8 blocks have luma coefficients, and above that 1 if chroma has only DC coefficients and 2 if it has all
    pub cbp: u8,
    /// Which components have DC coefficients
    pub dc: u8,
    pub chroma_mode: u8,
    /// Which 4x4 blocks have luma coefficients
    pub coded: u16,
    /// Number of coefficients by component and 4x4 block
    pub counts: [[u8; 16]; 3],
    /// Intra prediction of every 4x4 block
    pub modes: [u8; 16],
    /// Reference pictures as they are coded, 0 for direct prediction
    pub refs: [[i8; 4]; 2],
    /// Coded differences of the motion vectors, not larger than 255
    pub mvd: [[[u8; 2]; 16]; 2],
}

impl Mb {
    pub const EMPTY: Mb = Mb {
        slice: 0,
        flags: 0,
        qp: 0,
        cbp: 0,
        dc: 0,
        chroma_mode: 0,
        coded: 0,
        counts: [[0; 16]; 3],
        modes: [2; 16],
        refs: [[0; 4]; 2],
        mvd: [[[0; 2]; 16]; 2],
    };

    #[inline]
    pub fn is(&self, flags: u16) -> bool {
        self.flags & flags != 0
    }
}

/// Motion of a macroblock. What is not used has always the same values, so that blocks can be compared.
#[derive(Clone, Copy, PartialEq, Eq)]
pub struct Motion {
    pub mv: [[Mv; 16]; 2],
    /// Index in the list for every 8x8 block, negative if the list is not used
    pub index: [[i8; 4]; 2],
    pub picture: [[RefId; 4]; 2],
}

impl Motion {
    pub const NONE: Motion = Motion { mv: [[Mv { x: 0, y: 0 }; 16]; 2], index: [[-1; 4]; 2], picture: [[RefId::NONE; 4]; 2] };
}

#[derive(Default)]
pub struct Work {
    pub planes: [Vec<u16>; 3],
    pub stride: [usize; 3],
    pub mbs: Vec<Mb>,
    pub motion: Vec<Motion>,
    /// Coefficients of the current macroblock, always cleared after they were used
    pub coefficients: Box<Coefficients>,
    /// Lines of macroblocks that are filtered together, 2 if there can be pairs with fields
    pub unit: usize,
    /// Decoded macroblocks in every unit
    finished: Vec<usize>,
    /// Units that are completely filtered
    deblocked: usize,
    /// Rows that were given to the picture
    published: usize,
    /// The planes that are shown, line by line
    shown: Vec<Vec<u16>>,
    /// Macroblocks used something that does not exist
    pub is_missing: bool,
    /// Pictures that were used, one bit for each of `Job::references`
    pub used: u64,
}

pub struct Coefficients(pub [[i32; 256]; 3]);

impl Default for Coefficients {
    fn default() -> Self {
        Coefficients([[0; 256]; 3])
    }
}

/// Width and height of a component in samples
fn plane_size(sps: &Sps, component: usize, height: usize) -> (usize, usize) {
    let (sx, sy) = sps.shift(component);
    if component < sps.components() { ((sps.width_mbs * 16) >> sx, height >> sy) } else { (0, 0) }
}

impl Work {
    pub fn start(&mut self, job: &Job) {
        let sps = &*job.picture.sps;
        let height = job.picture.height();
        for i in 0..3 {
            let (w, h) = plane_size(sps, i, height);
            self.stride[i] = w;
            // Old samples are never read, therefore they can stay
            self.planes[i].resize(w * h, 0);
        }
        self.unit = 1 + job.picture.has_mbaff as usize;
        let count = sps.width_mbs * height / 16;
        self.mbs.resize(count, Mb::EMPTY);
        self.mbs.iter_mut().for_each(|mb| mb.slice = 0);
        self.motion.resize(count, Motion::NONE);
        self.finished.clear();
        self.finished.resize(height / 16 / self.unit, 0);
        self.deblocked = 0;
        self.published = 0;
        self.is_missing = false;
        self.used = 0;
        self.shown.clear();
        if job.picture.structure == Structure::Frame {
            for i in 0..sps.components() {
                let (sx, sy) = sps.shift(i);
                let w = (sps.width_mbs * 16 - sps.crop[0] - sps.crop[1]) >> sx;
                let h = (height - sps.crop[2] - sps.crop[3]) >> sy;
                self.shown.push(Vec::with_capacity(w * h));
            }
        }
    }

    /// Has to be called after every macroblock.
    #[inline]
    pub fn finish_mb(&mut self, job: &Job, mb: usize) {
        let width = job.picture.sps.width_mbs;
        let unit = mb / width / self.unit;
        self.finished[unit] += 1;
        if self.finished[unit] == width * self.unit {
            self.filter(job, false);
        }
    }

    /// Runs the filter for all rows that are not needed anymore for the intra prediction, and gives finished ones to the picture.
    /// With `is_end` everything is there.
    pub fn filter(&mut self, job: &Job, is_end: bool) {
        let width = job.picture.sps.width_mbs;
        let units = self.finished.len();
        let is_done = |finished: &[usize], unit: usize| finished[unit] == width * (1 + job.picture.has_mbaff as usize);
        while self.deblocked < units && is_done(&self.finished, self.deblocked) {
            let next = self.deblocked + 1;
            if next < units && !is_done(&self.finished, next) && !is_end {
                return;
            }
            deblock::unit(self, job, self.deblocked);
            self.deblocked += 1;
            // The next unit still changes the last lines of this one.
            let lines = if self.deblocked == units { job.picture.height() } else { (self.deblocked * self.unit * 16).saturating_sub(8) };
            while self.published < job.picture.row_count() && ((self.published + 1) * ROW).min(job.picture.height()) <= lines {
                self.publish(job);
            }
        }
    }

    /// Whether all macroblocks were decoded
    pub fn is_complete(&self, job: &Job) -> bool {
        self.published == job.picture.row_count()
    }

    /// Lets everything that is missing look like the first reference picture, so that later pictures are not worse than necessary.
    pub fn conceal(&mut self, job: &Job) {
        let sps = &*job.picture.sps;
        let width = sps.width_mbs;
        let source = job.references.first().filter(|_| job.references.len() > 1);
        for mb in 0..self.mbs.len() {
            if self.mbs[mb].slice != 0 {
                continue;
            }
            for i in 0..sps.components() {
                let (sx, sy) = sps.shift(i);
                let (w, h) = (16 >> sx, 16 >> sy);
                for y in mb / width * h..(mb / width + 1) * h {
                    let out = &mut self.planes[i][y * self.stride[i] + mb % width * w..][..w];
                    match source {
                        Some(source) => {
                            let (picture, y) = source.locate(job.picture.structure, y);
                            out.copy_from_slice(&picture.line(i, y)[mb % width * w..][..w]);
                        }
                        None => out.fill(1 << (sps.bit_depth - 1)),
                    }
                }
            }
            // With a slice number nothing but the flags is needed by the filter, which does nothing for blocks without a difference.
            self.mbs[mb] = Mb { slice: u32::MAX, flags: SKIP | WHOLE, ..Mb::EMPTY };
            self.motion[mb] = Motion::NONE;
            self.finished[mb / width / self.unit] += 1;
        }
        self.filter(job, true);
    }

    fn publish(&mut self, job: &Job) {
        let sps = &*job.picture.sps;
        let y = self.published;
        self.published += 1;
        let height = job.picture.height();
        let (first, last) = (y * ROW, ((y + 1) * ROW).min(height));
        for (i, shown) in self.shown.iter_mut().enumerate() {
            let (sx, sy) = sps.shift(i);
            let stride = self.stride[i];
            let (left, right) = (sps.crop[0] >> sx, stride - (sps.crop[1] >> sx));
            let (top, bottom) = (sps.crop[2] >> sy, (height - sps.crop[3]) >> sy);
            for line in (first >> sy).max(top)..(last >> sy).min(bottom) {
                shown.extend_from_slice(&self.planes[i][line * stride..][left..right]);
            }
        }
        if !job.is_reference && !job.picture.structure.is_field() {
            return;
        }
        let mut row = job.pool.row();
        for i in 0..sps.components() {
            let (_, sy) = sps.shift(i);
            row.planes[i].extend_from_slice(&self.planes[i][(first >> sy) * self.stride[i]..(last >> sy) * self.stride[i]]);
        }
        if job.is_reference {
            let mbs = first / 16 * sps.width_mbs..last / 16 * sps.width_mbs;
            for mb in mbs {
                if job.picture.has_mbaff {
                    row.fields.push(self.mbs[mb].is(FIELD));
                }
                self.old_motion(job, mb, sps.is_motion_dense(), &mut row.motion);
            }
        }
        job.picture.publish(y, row);
    }

    fn old_motion(&self, job: &Job, mb: usize, is_dense: bool, out: &mut Vec<OldMotion>) {
        let blocks: &[usize] = if is_dense { &[0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15] } else { &[0, 3, 12, 15] };
        if self.mbs[mb].is(INTRA) {
            out.extend(blocks.iter().map(|_| OldMotion::INTRA));
            return;
        }
        let motion = &self.motion[mb];
        out.extend(blocks.iter().map(|&block| {
            let quarter = block / 8 * 2 + block % 4 / 2;
            let list = (motion.index[0][quarter] < 0) as usize;
            let index = motion.index[list][quarter];
            let Some(reference) = job.references.get(motion.picture[list][quarter].index()) else {
                return OldMotion::INTRA;
            };
            OldMotion {
                mv: motion.mv[list][block],
                frame: reference.frame,
                structure: motion.picture[list][quarter].structure(),
                kind: if index == 0 { OldKind::First } else { OldKind::Other },
            }
        }));
    }

    /// The result, after all rows were published
    pub fn outcome(&mut self, job: &Job, error: Option<Error>) -> Outcome {
        let is_missing = self.is_missing || {
            let used = job.references.iter().enumerate().filter(|(i, _)| self.used >> i & 1 != 0);
            used.flat_map(|(_, reference)| &reference.pictures).any(|picture| picture.outcome().is_missing)
        };
        let is_missing = is_missing && !job.is_recovered;
        let sps = &*job.picture.sps;
        let frame = if !self.shown.is_empty() {
            Some(new_frame(sps, self.shown.drain(..), job.timestamp))
        } else {
            job.first_field.as_ref().map(|first| {
                let mut fields = [&**first, &*job.picture];
                if job.picture.structure == Structure::Top {
                    fields.reverse();
                }
                weave(fields, job.timestamp)
            })
        };
        Outcome { frame: frame.map(Arc::new), error, is_missing }
    }
}

fn new_frame(sps: &Sps, planes: impl Iterator<Item = Vec<u16>>, timestamp: i64) -> Frame {
    let width = sps.width_mbs * 16 - sps.crop[0] - sps.crop[1];
    let height = sps.height_mbs * 16 - sps.crop[2] - sps.crop[3];
    let planes = planes.enumerate().map(|(i, data)| Plane { width: width >> sps.shift(i).0, height: height >> sps.shift(i).1, data });
    Frame { width, height, bit_depth: sps.bit_depth as u8, chroma: sps.chroma, color: sps.color, planes: planes.collect(), timestamp }
}

/// Puts the lines of two finished fields together. If one of them does not exist, the other one can be given twice.
pub fn weave(fields: [&Picture; 2], timestamp: i64) -> Frame {
    let sps = &*fields[0].sps;
    let planes = (0..sps.components()).map(|i| {
        let (sx, sy) = sps.shift(i);
        let w = (sps.width_mbs * 16) >> sx;
        let (left, right) = (sps.crop[0] >> sx, w - (sps.crop[1] >> sx));
        let lines = sps.crop[2] >> sy..(sps.height_mbs * 16 - sps.crop[3]) >> sy;
        let mut data = Vec::with_capacity((right - left) * lines.len());
        for y in lines {
            data.extend_from_slice(&fields[y & 1].line(i, y >> 1)[left..right]);
        }
        data
    });
    new_frame(sps, planes, timestamp)
}

impl Slice {
    pub fn is_b(&self) -> bool {
        self.header.kind == SliceType::B
    }
}
