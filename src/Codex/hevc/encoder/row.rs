//! A row of CTUs that is being encoded. Every row belongs to one thread, and gets only what it needs from the row above.

use super::headers::CTB;
use crate::contexts::Contexts;
use crate::picture::Mv;
use crate::tables::Z_ORDER;
use crate::work::{Motion, INTRA, KEEP, SKIPPED};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Condvar, Mutex, OnceLock};

/// Units of 4x4 in the width of a CTU
pub const UNITS: usize = CTB / 4;

#[derive(Clone, Copy, Debug, PartialEq, Eq, Default)]
pub enum Kind {
    /// Merged, and without coefficients
    Skip,
    Inter,
    #[default]
    Intra,
}

/// A coding block with everything that is written about it, apart from the coefficients
#[derive(Clone, Copy, Debug)]
pub struct Cu {
    pub log2: u8,
    pub kind: Kind,
    /// Whether the transform is divided into four parts. With intra prediction of 8x8 the prediction is divided too.
    pub is_split: bool,
    /// Index of the candidate if the motion is merged
    pub merge: Option<u8>,
    pub motion: Motion,
    /// Difference to the predicted vectors, and which prediction is used
    pub difference: [Mv; 2],
    pub choice: [u8; 2],
    pub modes: [u8; 4],
    /// How the modes are coded: 0 to 2 is an index in the list of candidates, larger values are the remaining mode plus 3.
    pub codes: [u8; 4],
    pub chroma_mode: u8,
    /// 4 is the same mode as luma
    pub chroma_code: u8,
    /// For every component one bit for every transform block with coefficients
    pub coded: [u8; 3],
    pub qp: i8,
    /// Change of QP that is written before the first coefficients
    pub qp_delta: Option<i8>,
}

impl Default for Cu {
    fn default() -> Self {
        Cu {
            log2: 0,
            kind: Kind::Intra,
            is_split: false,
            merge: None,
            motion: Motion::NONE,
            difference: [Mv::default(); 2],
            choice: [0; 2],
            modes: [1; 4],
            codes: [0; 4],
            chroma_mode: 1,
            chroma_code: 4,
            coded: [0; 3],
            qp: 0,
            qp_delta: None,
        }
    }
}

impl Cu {
    pub fn size(&self) -> usize {
        1 << self.log2
    }

    pub fn has_coeffs(&self) -> bool {
        self.coded != [0; 3]
    }

    /// Four small luma blocks have one common block of chroma.
    pub fn has_one_chroma(&self) -> bool {
        !self.is_split || self.log2 == 3
    }
}

/// The result for a CTU
pub struct Ctu {
    /// By the position of their upper left corner in units of 8x8
    pub cus: [Cu; 64],
    /// In the order in which the blocks are coded, every transform block line by line
    pub coeffs: [Vec<i16>; 3],
}

impl Ctu {
    fn new() -> Self {
        Ctu { cus: [Cu::default(); 64], coeffs: [CTB * CTB, CTB * CTB / 4, CTB * CTB / 4].map(|size| vec![0; size]) }
    }
}

/// First luma coefficient of a block, by its position in the CTU
pub fn first_coeff(x: usize, y: usize) -> usize {
    Z_ORDER[(y >> 2) * 16 + (x >> 2)] as usize * 16
}

/// All arrays have one line before the row, with the end of the row above.
#[derive(Default)]
pub struct RowData {
    pub width: usize,
    pub planes: [Vec<u16>; 3],
    pub stride: [usize; 3],
    pub units: usize,
    /// Bits as in `crate::work`
    pub info: Vec<u8>,
    pub depth: Vec<u8>,
    pub modes: Vec<u8>,
    pub motion: Vec<Motion>,
    pub ctus: Vec<Ctu>,
}

impl RowData {
    pub fn new(width: usize) -> Self {
        let units = width / 4;
        let count = units * (UNITS + 1);
        let stride = [width, width / 2, width / 2];
        RowData {
            width,
            planes: [(width, CTB), (width / 2, CTB / 2), (width / 2, CTB / 2)].map(|(w, h)| vec![0; w * (h + 1)]),
            stride,
            units,
            info: vec![0; count],
            depth: vec![0; count],
            modes: vec![1; count],
            motion: vec![Motion::NONE; count],
            ctus: (0..width.div_ceil(CTB)).map(|_| Ctu::new()).collect(),
        }
    }

    /// Index of a unit. `y` is relative to the row, -1 is the row above.
    #[inline]
    pub fn unit(&self, x: usize, y: isize) -> usize {
        ((y >> 2) + 1) as usize * self.units + (x >> 2)
    }

    /// Context for the flag that a block is divided, and the one that it is skipped
    pub fn contexts(&self, x: usize, y: usize, has_above: bool, depth: u8) -> (usize, usize) {
        let mut out = (0, 0);
        let mut add = |unit: usize| {
            out.0 += (self.depth[unit] > depth) as usize;
            out.1 += (self.info[unit] & SKIPPED != 0) as usize;
        };
        if x > 0 {
            add(self.unit(x - 1, y as isize));
        }
        if y > 0 || has_above {
            add(self.unit(x, y as isize - 1));
        }
        out
    }

    /// Copies the end of a CTU of the row above.
    pub fn enter(&mut self, ctu: usize, below: &Below) {
        for i in 0..3 {
            let size = if i == 0 { CTB } else { CTB / 2 };
            let line = &mut self.planes[i][..self.stride[i]];
            let to = line.chunks_mut(size).nth(ctu).unwrap_or(&mut []);
            to.copy_from_slice(&below.samples[i][..to.len()]);
        }
        let end = ((ctu + 1) * UNITS).min(self.units);
        for (i, unit) in (ctu * UNITS..end).enumerate() {
            self.info[unit] = below.info[i];
            self.depth[unit] = below.depth[i];
            self.motion[unit] = below.motion[i];
        }
    }

    /// Copies the end of a CTU for the next row.
    pub fn leave(&self, ctu: usize, contexts: Option<&Contexts>) -> Below {
        let mut below = Below { contexts: contexts.cloned(), ..Below::default() };
        for i in 0..3 {
            let size = if i == 0 { CTB } else { CTB / 2 };
            let line = &self.planes[i][size * self.stride[i]..][..self.stride[i]];
            let from = line.chunks(size).nth(ctu).unwrap_or(&[]);
            below.samples[i][..from.len()].copy_from_slice(from);
        }
        let start = UNITS * self.units;
        let end = ((ctu + 1) * UNITS).min(self.units);
        for (i, unit) in (start + ctu * UNITS..start + end).enumerate() {
            below.info[i] = self.info[unit] & (INTRA | SKIPPED | KEEP);
            below.depth[i] = self.depth[unit];
            below.motion[i] = self.motion[unit];
        }
        below
    }
}

/// The end of a CTU, as the next row needs it
pub struct Below {
    samples: [[u16; CTB]; 3],
    info: [u8; UNITS],
    depth: [u8; UNITS],
    motion: [Motion; UNITS],
    /// After the second CTU of a row
    pub contexts: Option<Contexts>,
}

impl Default for Below {
    fn default() -> Self {
        Below { samples: [[0; CTB]; 3], info: [0; UNITS], depth: [0; UNITS], motion: [Motion::NONE; UNITS], contexts: None }
    }
}

/// Values that threads wait for. Each of them is set once.
pub struct Board<T> {
    cells: Vec<OnceLock<T>>,
    has_failed: AtomicBool,
    lock: Mutex<()>,
    changed: Condvar,
}

impl<T> Board<T> {
    pub fn new(count: usize) -> Self {
        Board { cells: (0..count).map(|_| OnceLock::new()).collect(), has_failed: AtomicBool::new(false), lock: Mutex::new(()), changed: Condvar::new() }
    }

    pub fn set(&self, index: usize, value: T) {
        let _ = self.cells[index].set(value);
        self.wake();
    }

    fn wake(&self) {
        // Without the lock a thread could begin to wait just after this
        drop(self.lock.lock());
        self.changed.notify_all();
    }

    /// Waits until the value exists. There is none if another thread has failed.
    pub fn get(&self, index: usize) -> Option<&T> {
        for _ in 0..200 {
            if let Some(value) = self.cells[index].get() {
                return Some(value);
            }
            std::hint::spin_loop();
        }
        let mut guard = self.lock.lock().ok()?;
        loop {
            if let Some(value) = self.cells[index].get() {
                return Some(value);
            }
            if self.has_failed.load(Ordering::Relaxed) {
                return None;
            }
            guard = self.changed.wait(guard).ok()?;
        }
    }

    /// Has to live as long as a thread sets values. If the thread panics nobody waits forever.
    pub fn guard(&self) -> Guard<'_, T> {
        Guard(self)
    }
}

pub struct Guard<'a, T>(&'a Board<T>);

impl<T> Drop for Guard<'_, T> {
    fn drop(&mut self) {
        if std::thread::panicking() {
            self.0.has_failed.store(true, Ordering::Relaxed);
            self.0.wake();
        }
    }
}
