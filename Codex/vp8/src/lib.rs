//! VP8 (RFC 6386): a decoder for all profiles, and an encoder for profile 0.
//!
//! One call of [`Vp8Decoder::decode`] takes one frame as it is stored in WebM, MP4 or IVF,
//! and [`Vp8Encoder::encode`] returns such frames.

#![forbid(unsafe_code)]

mod bits;
mod coeff_tables;
mod decoder;
mod encoder;
mod filter;
mod header;
mod inter;
mod intra;
mod modes;
mod picture;
mod reconstruct;
mod tables;
mod tokens;
mod transform;

pub use decoder::Vp8Decoder;
pub use encoder::{Rate, Settings, Speed, Vp8Encoder};
