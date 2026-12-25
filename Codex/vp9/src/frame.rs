//! Memory for decoded pictures.

use crate::header::Format;
use codex_common::{Error, Frame, Plane, Result};
use std::sync::Arc;

/// Larger pictures than 8192 x 8192 are refused, so that damaged data can not use up the memory.
const MAX_SAMPLES: usize = 1 << 26;

/// Has space for whole superblocks, so that blocks at the edge of the frame need no special treatment.
#[derive(Default)]
pub struct PicturePlane {
    pub data: Vec<u16>,
    pub stride: usize,
    /// Size of the visible part
    pub width: usize,
    pub height: usize,
}

#[derive(Default)]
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

    /// Copies the visible part.
    pub fn to_frame(&self, timestamp: i64) -> Frame {
        let copy = |plane: &PicturePlane| {
            let mut data = Vec::with_capacity(plane.width * plane.height);
            for row in plane.data.chunks_exact(plane.stride).take(plane.height) {
                data.extend_from_slice(&row[..plane.width]);
            }
            Plane { width: plane.width, height: plane.height, data }
        };
        Frame {
            width: self.width,
            height: self.height,
            bit_depth: self.format.bit_depth,
            chroma: self.format.chroma(),
            color: self.format.color,
            planes: self.planes.iter().map(copy).collect(),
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
