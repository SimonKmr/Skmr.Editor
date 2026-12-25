//! Finished pictures, which are used as reference and for the output.

use crate::slice::Structure;
use crate::sps::Sps;
use codex_common::{Error, Frame};
use std::sync::{Arc, Condvar, Mutex, OnceLock};

/// Luma lines of a `Row`. More lines mean that fewer blocks need several rows, but other threads have to wait longer for them.
pub const ROW: usize = 64;

/// Motion vector in quarters of a sample
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct Mv {
    pub x: i16,
    pub y: i16,
}

impl Mv {
    pub fn new(x: i32, y: i32) -> Self {
        Mv { x: x as i16, y: y as i16 }
    }
}

/// Motion of a block, for the direct prediction in later pictures
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct OldMotion {
    pub mv: Mv,
    /// Number of the frame the vector refers to
    pub frame: u32,
    pub structure: Structure,
    pub kind: OldKind,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum OldKind {
    Intra,
    /// Refers to the first picture of the list
    First,
    Other,
}

impl OldMotion {
    pub const INTRA: OldMotion = OldMotion { mv: Mv { x: 0, y: 0 }, frame: 0, structure: Structure::Frame, kind: OldKind::Intra };
}

/// Some lines of a picture after all filters
pub struct Row {
    /// Without gaps between the lines
    pub planes: [Vec<u16>; 3],
    /// For every macroblock either all 16 blocks or the ones in the corners, see `Sps::is_motion_dense`
    pub motion: Vec<OldMotion>,
    /// Whether a macroblock contains lines of one field, only for frames that can have both kinds
    pub fields: Vec<bool>,
    pool: Arc<Pool>,
}

impl Drop for Row {
    fn drop(&mut self) {
        use std::mem::take;
        let buffer = Buffer { planes: take(&mut self.planes), motion: take(&mut self.motion), fields: take(&mut self.fields) };
        if let Ok(mut buffers) = self.pool.0.lock() {
            if buffers.len() < buffers.capacity() {
                buffers.push(buffer);
            }
        }
    }
}

#[derive(Default)]
struct Buffer {
    planes: [Vec<u16>; 3],
    motion: Vec<OldMotion>,
    fields: Vec<bool>,
}

/// Memory of old rows, because it takes a lot of time to get new memory from the system for every picture.
pub struct Pool(Mutex<Vec<Buffer>>);

impl Pool {
    pub fn new() -> Arc<Self> {
        Arc::new(Pool(Mutex::new(Vec::with_capacity(256))))
    }

    /// A row without lines
    pub fn row(self: &Arc<Self>) -> Row {
        let mut buffer = self.0.lock().ok().and_then(|mut buffers| buffers.pop()).unwrap_or_default();
        for plane in &mut buffer.planes {
            plane.clear();
        }
        buffer.motion.clear();
        buffer.fields.clear();
        Row { planes: buffer.planes, motion: buffer.motion, fields: buffer.fields, pool: self.clone() }
    }
}

/// What came out of the decoding of a picture
#[derive(Clone, Default)]
pub struct Outcome {
    /// None if the picture is not shown, or for the first of two fields
    pub frame: Option<Arc<Frame>>,
    pub error: Option<Error>,
    /// Something was predicted from a picture that does not exist, directly or by other pictures.
    pub is_missing: bool,
}

/// A frame or a field that is decoded by one thread, while others can already wait for its rows.
pub struct Picture {
    pub sps: Arc<Sps>,
    pub structure: Structure,
    pub has_mbaff: bool,
    /// From before the point where the decoding can begin. It is not an error if such a picture can not be decoded.
    pub is_leading: bool,
    rows: Vec<OnceLock<Arc<Row>>>,
    outcome: OnceLock<Outcome>,
    lock: Mutex<()>,
    changed: Condvar,
}

impl Picture {
    pub fn new(sps: Arc<Sps>, structure: Structure, is_leading: bool) -> Self {
        let height = (sps.height_mbs * 16) >> structure.is_field() as usize;
        Picture {
            has_mbaff: sps.has_mbaff && !structure.is_field(),
            structure,
            is_leading,
            sps,
            rows: (0..height.div_ceil(ROW)).map(|_| OnceLock::new()).collect(),
            outcome: OnceLock::new(),
            lock: Mutex::new(()),
            changed: Condvar::new(),
        }
    }

    /// Replacement for a reference picture that is missing
    pub fn missing(sps: Arc<Sps>, pool: &Arc<Pool>) -> Arc<Self> {
        let picture = Self::new(sps, Structure::Frame, false);
        picture.finish(Outcome { is_missing: true, ..Outcome::default() }, pool);
        Arc::new(picture)
    }

    pub fn height(&self) -> usize {
        (self.sps.height_mbs * 16) >> self.structure.is_field() as usize
    }

    pub fn row_count(&self) -> usize {
        self.rows.len()
    }

    fn wait<'a, T>(&'a self, cell: &'a OnceLock<T>) -> &'a T {
        if let Some(value) = cell.get() {
            return value;
        }
        let mut guard = self.lock.lock().unwrap_or_else(|error| error.into_inner());
        loop {
            if let Some(value) = cell.get() {
                return value;
            }
            guard = self.changed.wait(guard).unwrap_or_else(|error| error.into_inner());
        }
    }

    fn wake(&self) {
        // Without the lock a thread could begin to wait just after this
        drop(self.lock.lock());
        self.changed.notify_all();
    }

    /// Waits until some lines are finished.
    #[inline]
    pub fn row(&self, y: usize) -> &Row {
        let row: &Arc<Row> = self.wait(&self.rows[y]);
        row
    }

    pub fn publish(&self, y: usize, row: Row) {
        let _ = self.rows[y].set(Arc::new(row));
        self.wake();
    }

    /// Fills up all rows that are missing, so that nobody waits for them forever.
    pub fn finish(&self, outcome: Outcome, pool: &Arc<Pool>) {
        let mut gray: Option<Arc<Row>> = None;
        for (y, cell) in self.rows.iter().enumerate() {
            if cell.get().is_none() {
                let lines = ROW.min(self.height() - y * ROW);
                let row = gray.take().unwrap_or_else(|| Arc::new(self.gray_row(lines, pool)));
                let _ = cell.set(row.clone());
                // The last row can be smaller
                gray = ((y + 2) * ROW <= self.height()).then_some(row);
            }
        }
        let _ = self.outcome.set(outcome);
        self.wake();
    }

    fn gray_row(&self, lines: usize, pool: &Arc<Pool>) -> Row {
        let sps = &self.sps;
        let mut row = pool.row();
        for i in 0..sps.components() {
            let (sx, sy) = sps.shift(i);
            row.planes[i].resize(((sps.width_mbs * 16) >> sx) * (lines >> sy), 1 << (sps.bit_depth - 1));
        }
        let mbs = sps.width_mbs * (lines / 16);
        row.motion.resize(mbs * if sps.is_motion_dense() { 16 } else { 4 }, OldMotion::INTRA);
        row.fields.resize(if self.has_mbaff { mbs } else { 0 }, false);
        row
    }

    /// Waits until the whole picture is finished.
    pub fn outcome(&self) -> &Outcome {
        self.wait(&self.outcome)
    }

    /// A line of samples
    #[inline]
    pub fn line(&self, component: usize, y: usize) -> &[u16] {
        let (sx, sy) = self.sps.shift(component);
        let width = (self.sps.width_mbs * 16) >> sx;
        let lines = ROW >> sy;
        &self.row(y / lines).planes[component][y % lines * width..][..width]
    }

    /// Motion of the block at `x` and `y` in units of 4 samples in a macroblock, and whether the macroblock belongs to one field
    pub fn motion(&self, mb: usize, x: usize, y: usize) -> (OldMotion, bool) {
        let width = self.sps.width_mbs;
        let row = self.row(mb / width / (ROW / 16));
        let mb = mb % (width * (ROW / 16));
        let is_field = self.structure.is_field() || row.fields.get(mb).is_some_and(|&is_field| is_field);
        let motion = if self.sps.is_motion_dense() { row.motion[mb * 16 + y * 4 + x] } else { row.motion[mb * 4 + y / 2 * 2 + x / 2] };
        (motion, is_field)
    }
}

impl Sps {
    /// Whether the direct prediction can need the motion of all blocks. Otherwise only the ones in the corners of a macroblock are kept.
    pub fn is_motion_dense(&self) -> bool {
        !(self.is_direct_8x8 && self.is_frame_only)
    }

}

/// A frame that is used as reference, or one of its fields
#[derive(Clone)]
pub struct Reference {
    /// Both fields, or twice the same picture if it was decoded as frame
    pub pictures: [Arc<Picture>; 2],
    pub is_field_pair: bool,
    /// Unique number
    pub frame: u32,
    /// When both fields are shown
    pub poc: [i32; 2],
    pub is_long_term: bool,
}

impl Reference {
    pub fn poc(&self, structure: Structure) -> i32 {
        match structure {
            Structure::Frame => self.poc[0].min(self.poc[1]),
            _ => self.poc[structure.parity()],
        }
    }

    /// The picture and its line for a line of the frame or of a field
    #[inline]
    pub fn locate(&self, structure: Structure, y: usize) -> (&Picture, usize) {
        match (self.is_field_pair, structure) {
            (false, Structure::Frame) => (&self.pictures[0], y),
            (false, _) => (&self.pictures[0], 2 * y + structure.parity()),
            (true, Structure::Frame) => (&self.pictures[y & 1], y >> 1),
            (true, _) => (&self.pictures[structure.parity()], y),
        }
    }
}
