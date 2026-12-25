//! H.265 (HEVC) decoder for the profiles Main and Main 10, written after ITU-T H.265.
//!
//! ```no_run
//! use codex_common::Decoder;
//!
//! let mut decoder = codex_hevc::HevcDecoder::new();
//! let frames = decoder.decode(&std::fs::read("video.h265").unwrap(), 0).unwrap();
//! ```

// In loops over several arrays an index is easier to read.
#![allow(clippy::needless_range_loop)]

mod bits;
mod cabac;
mod contexts;
mod ctu;
mod deblock;
mod decoder;
mod dpb;
mod encoder;
mod inter;
mod interpolate;
mod intra;
mod motion;
mod nal;
mod picture;
mod pps;
mod residual;
mod sao;
mod scaling;
mod simd;
mod slice;
mod sps;
mod tables;
mod transform;
mod transform_tree;
mod work;
mod workers;

pub use decoder::HevcDecoder;
pub use encoder::{config_box, length_prefixed, HevcEncoder, Rate, Settings, Speed};
