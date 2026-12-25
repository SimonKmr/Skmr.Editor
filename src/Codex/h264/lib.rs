//! H.264 (AVC) decoder for the profiles Constrained Baseline, Main, High, High 10 and High 4:2:2, written after ITU-T H.264.
//!
//! ```no_run
//! use codex_common::Decoder;
//!
//! // Samples of an MP4 file, with the content of its avcC box. Without `set_config` the data needs start codes (Annex B).
//! # let (avcc, samples): (Vec<u8>, Vec<(Vec<u8>, i64)>) = Default::default();
//! let mut decoder = codex_h264::H264Decoder::new();
//! decoder.set_config(&avcc).unwrap();
//! for (sample, timestamp) in samples {
//!     let frames = decoder.decode(&sample, timestamp).unwrap();
//! }
//! let last_frames = decoder.flush().unwrap();
//! ```

// In loops over several arrays an index is easier to read.
#![allow(clippy::needless_range_loop)]

mod bits;
mod cabac;
mod cabac_syntax;
mod cavlc;
mod contexts;
mod deblock;
mod decoder;
mod direct;
mod dpb;
mod inter;
mod interpolate;
mod intra;
mod lists;
mod macroblock;
mod nal;
mod near;
mod picture;
mod pps;
mod residual;
mod scaling;
mod simd;
mod slice;
mod smooth;
mod sps;
mod tables;
mod transform;
mod vectors;
mod vlc;
mod work;
mod workers;

pub use decoder::H264Decoder;
