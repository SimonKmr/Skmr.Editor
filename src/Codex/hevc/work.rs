//! State of the picture that is being decoded. Every thread has its own and uses it again for the next picture.

use crate::picture::{Mv, OldMotion, Picture, Pool, Row};
use crate::pps::Params;
use crate::slice::Header;
use codex_common::{Error, Frame, Plane};
use std::sync::Arc;

/// A picture that can be used as reference by the current one
#[derive(Clone)]
pub struct Reference {
    pub picture: Arc<Picture>,
    pub is_long_term: bool,
}

/// A part of a picture with its own NAL unit
pub struct Segment {
    pub header: Arc<Header>,
    pub address: usize,
    pub is_dependent: bool,
    /// For both lists the index in `Job::references`
    pub lists: Arc<[Vec<u8>; 2]>,
    pub data: Vec<u8>,
    /// Where the CABAC data begins
    pub start: usize,
}

/// Everything that is needed to decode a picture
pub struct Job {
    pub picture: Arc<Picture>,
    pub params: Arc<Params>,
    pub references: Vec<Reference>,
    pub segments: Vec<Segment>,
    pub pool: Arc<Pool>,
    /// What went wrong before the decoding, the picture is still needed as reference
    pub error: Option<Error>,
}

/// Bits of `Work::info`
pub const INTRA: u8 = 1;
pub const SKIPPED: u8 = 2;
/// The transform block has luma coefficients
pub const CODED: u8 = 4;
/// The loop filters do not change the samples
pub const KEEP: u8 = 8;
/// The left or upper border is the one of a transform block
pub const LEFT_TU: u8 = 16;
pub const TOP_TU: u8 = 32;
/// The left or upper border is the one of a prediction block
pub const LEFT_PU: u8 = 64;
pub const TOP_PU: u8 = 128;

/// Motion of a prediction block. What is not used has always the same values, so that blocks can be compared.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Motion {
    pub mv: [Mv; 2],
    /// Index in the list, negative if the list is not used
    pub index: [i8; 2],
    /// Index in `Job::references`
    pub picture: [u8; 2],
}

impl Motion {
    pub const NONE: Motion = Motion { mv: [Mv { x: 0, y: 0 }; 2], index: [-1; 2], picture: [255; 2] };

    pub fn is_used(&self, list: usize) -> bool {
        self.index[list] >= 0
    }

    pub fn clear(&mut self, list: usize) {
        self.mv[list] = Mv::default();
        self.index[list] = -1;
        self.picture[list] = 255;
    }
}

/// Parameters of the sample adaptive offset for one component of a CTU
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub enum Sao {
    #[default]
    Off,
    Band {
        first: u8,
        offsets: [i16; 4],
    },
    Edge {
        class: u8,
        offsets: [i16; 4],
    },
}

#[derive(Clone, Copy, Default)]
pub struct Ctb {
    /// Index in `Job::segments` plus 1, 0 if the CTU is not decoded
    pub segment: u32,
    /// Address of the slice
    pub slice: u32,
    pub sao: [Sao; 3],
    /// Whether some samples must not be changed by the filters
    pub has_kept: bool,
}

#[derive(Default)]
pub struct Work {
    pub planes: [Vec<u16>; 3],
    pub stride: [usize; 3],
    /// Last line of every row of CTUs before the filters, for the intra prediction of the next row
    pub lines: [Vec<u16>; 3],
    /// Units of 4x4 per line, for `info`, `motion` and `intra_mode`
    pub units: usize,
    pub info: Vec<u8>,
    pub motion: Vec<Motion>,
    pub intra_mode: Vec<u8>,
    /// Smallest coding blocks per line, for `qp` and `depth`
    pub blocks: usize,
    pub qp: Vec<i8>,
    pub depth: Vec<u8>,
    pub ctbs: Vec<Ctb>,
    /// Decoded CTUs in every row
    pub finished: Vec<usize>,
    /// Rows of which the edges are filtered
    pub deblocked: usize,
    /// Rows that were given to the picture
    pub published: usize,
    /// The planes that are shown, line by line
    shown: Vec<Vec<u16>>,
}

impl Work {
    pub fn start(&mut self, job: &Job) {
        let sps = &*job.params.sps;
        for i in 0..3 {
            let (w, h) = if i < sps.components() { sps.plane_size(i) } else { (0, 0) };
            self.stride[i] = w;
            // Old samples are never read, therefore they can stay
            self.planes[i].resize(w * h, 0);
            self.lines[i].resize(w * sps.height_ctb, 0);
        }
        self.units = sps.width / 4;
        let count = self.units * (sps.height / 4);
        self.info.clear();
        self.info.resize(count, 0);
        self.motion.resize(count, Motion::NONE);
        self.intra_mode.resize(count, 1);
        self.blocks = sps.width >> sps.log2_min_cb;
        let count = self.blocks * (sps.height >> sps.log2_min_cb);
        self.qp.clear();
        self.qp.resize(count, 0);
        self.depth.resize(count, 0);
        self.ctbs.clear();
        self.ctbs.resize(job.params.raster.len(), Ctb::default());
        self.finished.clear();
        self.finished.resize(sps.height_ctb, 0);
        self.deblocked = 0;
        self.published = 0;
        self.shown.clear();
        if job.picture.is_shown {
            for i in 0..sps.components() {
                let (sx, sy) = sps.shift[i];
                let w = (sps.width - sps.crop[0] - sps.crop[1]) >> sx;
                let h = (sps.height - sps.crop[2] - sps.crop[3]) >> sy;
                self.shown.push(Vec::with_capacity(w * h));
            }
        }
    }

    /// Runs the filters for all rows that are complete, and gives them to the picture.
    pub fn filter(&mut self, job: &Job) {
        let sps = &*job.params.sps;
        while self.deblocked < sps.height_ctb && self.finished[self.deblocked] == sps.width_ctb {
            let y = self.deblocked;
            self.deblock_row(job, y);
            self.deblocked += 1;
            if y > 0 {
                self.publish(job, y - 1);
            }
            if y + 1 == sps.height_ctb {
                self.publish(job, y);
            }
        }
    }

    fn publish(&mut self, job: &Job, y: usize) {
        let sps = &*job.params.sps;
        let mut row = job.pool.row(sps, y);
        self.sao_row(job, y, &mut row);
        self.old_motion(job, y, &mut row);
        for (i, shown) in self.shown.iter_mut().enumerate() {
            let (sx, sy) = sps.shift[i];
            let (w, _) = sps.plane_size(i);
            let (left, right) = (sps.crop[0] >> sx, w - (sps.crop[1] >> sx));
            let (top, bottom) = (sps.crop[2] >> sy, (sps.height - sps.crop[3]) >> sy);
            let first = (y << sps.log2_ctb) >> sy;
            for (line, samples) in row.planes[i].chunks_exact(w).enumerate() {
                if (top..bottom).contains(&(first + line)) {
                    shown.extend_from_slice(&samples[left..right]);
                }
            }
        }
        job.picture.publish(y, Arc::new(row));
        self.published += 1;
    }

    pub fn old_motion(&self, job: &Job, y: usize, row: &mut Row) {
        let sps = &*job.params.sps;
        let w = sps.width.div_ceil(16);
        let top = (y << sps.log2_ctb) / 4;
        for (i, old) in row.motion.iter_mut().enumerate() {
            let unit = (top + i / w * 4) * self.units + i % w * 4;
            *old = OldMotion::default();
            if self.info[unit] & INTRA != 0 {
                continue;
            }
            let motion = &self.motion[unit];
            for list in 0..2 {
                if let (true, Some(reference)) = (motion.is_used(list), job.references.get(motion.picture[list] as usize)) {
                    old.mv[list] = motion.mv[list];
                    old.poc[list] = reference.picture.poc;
                    old.is_used[list] = true;
                    old.is_long_term[list] = reference.is_long_term;
                }
            }
        }
    }

    /// The finished picture, if all rows were decoded
    pub fn frame(&mut self, job: &Job) -> Option<Arc<Frame>> {
        let sps = &*job.params.sps;
        if self.shown.is_empty() || self.published != sps.height_ctb {
            return None;
        }
        let width = sps.width - sps.crop[0] - sps.crop[1];
        let height = sps.height - sps.crop[2] - sps.crop[3];
        let planes = self.shown.drain(..).enumerate().map(|(i, data)| Plane { width: width >> sps.shift[i].0, height: height >> sps.shift[i].1, data });
        Some(Arc::new(Frame {
            width,
            height,
            bit_depth: sps.bit_depth as u8,
            chroma: sps.chroma,
            color: sps.color,
            planes: planes.collect(),
            timestamp: job.picture.timestamp,
        }))
    }

    pub fn is_complete(&self, params: &Params) -> bool {
        self.published == params.sps.height_ctb
    }
}
