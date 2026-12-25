//! Finished pictures, which are used as reference and for the output.

use crate::sps::Sps;
use codex_common::{Error, Frame};
use std::sync::{Arc, Condvar, Mutex, OnceLock};

/// Motion vector in quarters of a sample
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct Mv {
    pub x: i16,
    pub y: i16,
}

/// Motion of 16x16 samples, for the prediction of motion vectors in later pictures
#[derive(Clone, Copy, Default)]
pub struct OldMotion {
    pub mv: [Mv; 2],
    /// Number of the pictures the vectors refer to
    pub poc: [i32; 2],
    pub is_used: [bool; 2],
    pub is_long_term: [bool; 2],
}

/// One row of CTUs after all filters
pub struct Row {
    /// Without gaps between the lines
    pub planes: [Vec<u16>; 3],
    pub motion: Vec<OldMotion>,
    pool: Arc<Pool>,
}

impl Drop for Row {
    fn drop(&mut self) {
        let buffer = Buffer { planes: std::mem::take(&mut self.planes), motion: std::mem::take(&mut self.motion) };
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
}

/// Memory of old rows, because it takes a lot of time to get new memory from the system for every picture.
pub struct Pool(Mutex<Vec<Buffer>>);

impl Pool {
    pub fn new() -> Arc<Self> {
        Arc::new(Pool(Mutex::new(Vec::with_capacity(256))))
    }

    /// A row with undefined content
    pub fn row(self: &Arc<Self>, sps: &Sps, y: usize) -> Row {
        let mut buffer = self.0.lock().ok().and_then(|mut buffers| buffers.pop()).unwrap_or_default();
        let top = y << sps.log2_ctb;
        let lines = (1 << sps.log2_ctb).min(sps.height - top);
        for (i, plane) in buffer.planes.iter_mut().enumerate() {
            let (w, h) = if i < sps.components() { (sps.width >> sps.shift[i].0, lines >> sps.shift[i].1) } else { (0, 0) };
            plane.resize(w * h, 0);
        }
        buffer.motion.resize(sps.width.div_ceil(16) * lines.div_ceil(16), OldMotion::default());
        Row { planes: buffer.planes, motion: buffer.motion, pool: self.clone() }
    }

    /// A row that is shown when the data for it is missing
    pub fn gray_row(self: &Arc<Self>, sps: &Sps, y: usize) -> Arc<Row> {
        let mut row = self.row(sps, y);
        for plane in &mut row.planes {
            plane.fill(1 << (sps.bit_depth - 1));
        }
        row.motion.fill(OldMotion::default());
        Arc::new(row)
    }
}

/// A picture that is decoded by one thread, while others can already wait for its rows.
pub struct Picture {
    pub poc: i32,
    pub sps: Arc<Sps>,
    pub is_shown: bool,
    pub timestamp: i64,
    rows: Vec<OnceLock<Arc<Row>>>,
    result: OnceLock<Result<Option<Arc<Frame>>, Error>>,
    lock: Mutex<()>,
    changed: Condvar,
}

impl Picture {
    pub fn new(poc: i32, sps: Arc<Sps>, is_shown: bool, timestamp: i64) -> Self {
        Picture {
            poc,
            is_shown,
            timestamp,
            rows: (0..sps.height_ctb).map(|_| OnceLock::new()).collect(),
            sps,
            result: OnceLock::new(),
            lock: Mutex::new(()),
            changed: Condvar::new(),
        }
    }

    /// Replacement for a reference picture that is missing
    pub fn gray(poc: i32, sps: Arc<Sps>, pool: &Arc<Pool>) -> Self {
        let picture = Self::new(poc, sps, false, 0);
        picture.finish(Ok(None), pool);
        picture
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

    /// Waits until a row of CTUs is finished.
    pub fn row(&self, y: usize) -> &Row {
        let row: &Arc<Row> = self.wait(&self.rows[y]);
        row
    }


    pub fn publish(&self, y: usize, row: Arc<Row>) {
        let _ = self.rows[y].set(row);
        self.wake();
    }

    /// Fills up all rows that are missing, so that nobody waits for them forever.
    pub fn finish(&self, result: Result<Option<Arc<Frame>>, Error>, pool: &Arc<Pool>) {
        let mut gray: Option<Arc<Row>> = None;
        for y in 0..self.rows.len() {
            if self.rows[y].get().is_none() {
                if y + 1 == self.rows.len() || gray.is_none() {
                    gray = Some(pool.gray_row(&self.sps, y));
                }
                let _ = self.rows[y].set(gray.clone().unwrap());
            }
        }
        let _ = self.result.set(result);
        self.wake();
    }

    /// Waits until the whole picture is finished. There is no frame when it is not shown.
    pub fn result(&self) -> Result<Option<Arc<Frame>>, Error> {
        self.wait(&self.result).clone()
    }
}
