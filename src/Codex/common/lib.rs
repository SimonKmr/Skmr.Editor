//! What all codecs of this workspace have in common.

use std::fmt;
use std::sync::Arc;

/// How often the color is stored compared to the brightness.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Chroma {
    /// Only brightness
    Monochrome,
    /// Half of the width and height
    Yuv420,
    /// Half of the width
    Yuv422,
    Yuv444,
}

impl Chroma {
    /// By how many bits width and height of the color planes are shifted.
    pub fn shift(self) -> (u32, u32) {
        match self {
            Chroma::Monochrome | Chroma::Yuv420 => (1, 1),
            Chroma::Yuv422 => (1, 0),
            Chroma::Yuv444 => (0, 0),
        }
    }
}

/// How the values have to be converted to RGB, with the numbers of ITU-T H.273. 2 means unknown.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Color {
    pub primaries: u8,
    /// 16 is PQ and 18 is HLG, both are used by phones for HDR.
    pub transfer: u8,
    pub matrix: u8,
    pub is_full_range: bool,
}

impl Default for Color {
    fn default() -> Self {
        Color { primaries: 2, transfer: 2, matrix: 2, is_full_range: false }
    }
}

/// Samples of one component, without any border.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Plane {
    pub width: usize,
    pub height: usize,
    /// `width * height` values from left to right and top to bottom, always 16 bits so that 8 and 10 bits can be handled in the same way
    pub data: Vec<u16>,
}

impl Plane {
    pub fn new(width: usize, height: usize, value: u16) -> Self {
        Plane { width, height, data: vec![value; width * height] }
    }

    pub fn row(&self, y: usize) -> &[u16] {
        &self.data[y * self.width..(y + 1) * self.width]
    }
}

/// A picture as it is shown, already cropped.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Frame {
    pub width: usize,
    pub height: usize,
    pub bit_depth: u8,
    pub chroma: Chroma,
    pub color: Color,
    /// Y, U and V, or only Y
    pub planes: Vec<Plane>,
    /// The number that was passed together with the data
    pub timestamp: i64,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub enum Error {
    /// The data is damaged or incomplete.
    Invalid(&'static str),
    /// The data can be correct, but this feature is not implemented.
    Unsupported(&'static str),
}

impl fmt::Display for Error {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Error::Invalid(text) => write!(f, "Invalid data: {text}"),
            Error::Unsupported(text) => write!(f, "Not supported: {text}"),
        }
    }
}

impl std::error::Error for Error {}

pub type Result<T> = std::result::Result<T, Error>;

/// Damaged data must lead to an error, never to a panic. After an error decoding can go on, latest with the next keyframe.
pub trait Decoder: Send {
    /// Pictures are not always returned in the order in which they are decoded, therefore there can be none or several of them.
    fn decode(&mut self, data: &[u8], timestamp: i64) -> Result<Vec<Arc<Frame>>>;

    /// Returns everything that was held back, at the end of the video.
    fn flush(&mut self) -> Result<Vec<Arc<Frame>>>;

    /// Forgets everything, before jumping to another keyframe.
    fn reset(&mut self);
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Packet {
    pub data: Vec<u8>,
    pub timestamp: i64,
    pub is_keyframe: bool,
}

pub trait Encoder: Send {
    fn encode(&mut self, frame: &Frame) -> Result<Vec<Packet>>;
    fn flush(&mut self) -> Result<Vec<Packet>>;
}
