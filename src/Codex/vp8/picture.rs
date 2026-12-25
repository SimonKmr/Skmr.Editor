//! Decoded pictures in the size of whole macroblocks.

use codex_common::{Chroma, Color, Frame, Plane};

pub struct Pixels {
    /// Also the distance between two rows
    pub width: usize,
    pub height: usize,
    pub data: Vec<u8>,
}

/// Pixels from some position in a plane on
pub struct PixelsMut<'a> {
    pub data: &'a mut [u8],
    pub stride: usize,
}

impl PixelsMut<'_> {
    pub fn at(&mut self, x: usize, y: usize) -> PixelsMut<'_> {
        PixelsMut { data: &mut self.data[y * self.stride + x..], stride: self.stride }
    }
}

impl Pixels {
    pub fn new(width: usize, height: usize) -> Self {
        Pixels { width, height, data: vec![0; width * height] }
    }

    pub fn from(&mut self, x: usize, y: usize) -> PixelsMut<'_> {
        PixelsMut { data: &mut self.data[y * self.width + x..], stride: self.width }
    }

    fn crop(&self, width: usize, height: usize) -> Plane {
        let mut data = Vec::with_capacity(width * height);
        for row in self.data.chunks_exact(self.width).take(height) {
            data.extend(row[..width].iter().map(|&value| value as u16));
        }
        Plane { width, height, data }
    }
}

pub struct Picture {
    /// Y, U and V
    pub planes: [Pixels; 3],
}

impl Picture {
    pub fn new(columns: usize, rows: usize) -> Self {
        let chroma = || Pixels::new(columns * 8, rows * 8);
        Picture { planes: [Pixels::new(columns * 16, rows * 16), chroma(), chroma()] }
    }

    /// All planes from a macroblock on
    pub fn macroblock(&mut self, column: usize, row: usize) -> [PixelsMut<'_>; 3] {
        let [y, u, v] = &mut self.planes;
        [y.from(column * 16, row * 16), u.from(column * 8, row * 8), v.from(column * 8, row * 8)]
    }

    pub fn to_frame(&self, width: usize, height: usize, timestamp: i64) -> Frame {
        let [y, u, v] = &self.planes;
        let (half_width, half_height) = (width.div_ceil(2), height.div_ceil(2));
        Frame {
            width,
            height,
            bit_depth: 8,
            chroma: Chroma::Yuv420,
            // The only color space of VP8 is the one of BT.601
            color: Color { matrix: 6, ..Color::default() },
            planes: vec![y.crop(width, height), u.crop(half_width, half_height), v.crop(half_width, half_height)],
            timestamp,
        }
    }
}
