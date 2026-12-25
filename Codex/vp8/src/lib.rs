//! VP8 (RFC 6386): a decoder for all profiles.
//!
//! One call of [`Vp8Decoder::decode`] takes one frame as it is stored in WebM, MP4 or IVF.

mod bits;
mod coeff_tables;
mod decoder;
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
