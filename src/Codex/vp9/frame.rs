//! Memory for decoded pictures.

use crate::header::Format;
use codex_common::{Chroma, Error, Frame, Plane, Result};
use std::sync::Arc;

/// Larger pictures than 8192 x 8192 are refused, so that damaged data can not use up the memory.
const MAX_SAMPLES: usize = 1 << 26;

/// Has space for whole superblocks, so that blocks at the edge of the frame need no special treatment.
#[derive(Clone, Default)]
pub struct PicturePlane {
    pub data: Vec<u16>,
    pub stride: usize,
    /// Size of the visible part
    pub width: usize,
    pub height: usize,
}

#[derive(Clone, Default)]
pub struct Picture {
    pub format: Format,
    pub width: usize,
    pub height: usize,
    pub planes: [PicturePlane; 3],
}

impl Picture {
    /// Reuses the memory of `old`. The content is undefined.
    pub fn new(old: Option<Picture>, format: Format, width: usize, height: usize) -> Result<Self> {
        if width * height > MAX_SAMPLES {
            return Err(Error::Unsupported("size of the picture"));
        }
        let mut picture = old.unwrap_or_default();
        (picture.format, picture.width, picture.height) = (format, width, height);
        for (i, plane) in picture.planes.iter_mut().enumerate() {
            let (shift_x, shift_y) = if i > 0 { (format.shift_x, format.shift_y) } else { (0, 0) };
            plane.stride = width.next_multiple_of(64) >> shift_x;
            plane.width = (width + shift_x as usize) >> shift_x;
            plane.height = (height + shift_y as usize) >> shift_y;
            plane.data.resize(plane.stride * (height.next_multiple_of(64) >> shift_y), 0);
        }
        Ok(picture)
    }

    /// Copies the samples of a picture with the same size.
    pub fn copy_from(&mut self, other: &Picture) {
        for (to, from) in self.planes.iter_mut().zip(&other.planes) {
            to.data.copy_from_slice(&from.data);
        }
    }

    /// The opposite of [`Picture::to_frame`], outside of the visible part the edges are repeated.
    pub fn from_frame(frame: &Frame, format: Format) -> Result<Self> {
        let mut picture = Picture::new(None, format, frame.width, frame.height)?;
        for (i, to) in picture.planes.iter_mut().enumerate() {
            if frame.chroma == Chroma::Monochrome && i > 0 {
                to.data.fill(1 << (format.bit_depth - 1));
                continue;
            }
            let from = frame.planes.get(i).ok_or(Error::Invalid("number of planes"))?;
            if (from.width, from.height) != (to.width, to.height) || from.data.len() != to.width * to.height {
                return Err(Error::Invalid("size of a plane"));
            }
            for (y, row) in to.data.chunks_exact_mut(to.stride).enumerate() {
                row[..to.width].copy_from_slice(from.row(y.min(to.height - 1)));
                let last = row[to.width - 1];
                row[to.width..].fill(last);
            }
        }
        Ok(picture)
    }

    /// Copies the visible part.
    pub fn to_frame(&self, timestamp: i64, threads: usize) -> Frame {
        const LINES: usize = 128;
        let mut buffers = [0, 1, 2].map(|i| Vec::with_capacity(self.planes[i].width * self.planes[i].height));
        let mut jobs = Vec::new();
        for (from, to) in self.planes.iter().zip(&mut buffers) {
            let to = &mut to.spare_capacity_mut()[..from.width * from.height];
            let bands = to.chunks_mut(LINES * from.width).zip(from.data.chunks(LINES * from.stride));
            jobs.extend(bands.map(|(to, band)| (to, band, from)));
        }
        crate::threads::run_all(jobs, threads, |(to, band, plane)| {
            for (to, row) in to.chunks_exact_mut(plane.width).zip(band.chunks_exact(plane.stride)) {
                to.write_copy_of_slice(&row[..plane.width]);
            }
        });
        let planes = self.planes.iter().zip(buffers).map(|(from, mut data)| {
            // SAFETY: all lines were written above. To fill the memory with zeros before takes as long as the copy.
            unsafe { data.set_len(from.width * from.height) };
            Plane { width: from.width, height: from.height, data }
        });
        Frame {
            width: self.width,
            height: self.height,
            bit_depth: self.format.bit_depth,
            chroma: self.format.chroma(),
            color: self.format.color,
            planes: planes.collect(),
            timestamp,
        }
    }
}

/// Pictures whose memory can be used again
#[derive(Default)]
pub struct Pool(Vec<Picture>);

impl Pool {
    pub fn take(&mut self) -> Option<Picture> {
        self.0.pop()
    }

    /// Keeps the picture if nobody else uses it.
    pub fn give_back(&mut self, picture: Arc<Picture>) {
        if let (Some(picture), true) = (Arc::into_inner(picture), self.0.len() < 2) {
            self.0.push(picture);
        }
    }
}
