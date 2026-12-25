//! What is needed to store the video in MP4 or MOV.

#![allow(clippy::unusual_byte_groupings)]

use crate::bits::unescape;
use crate::nal::{self, Format};
use crate::sps::Sps;
use codex_common::{Error, Result};

fn kind(nal: &[u8]) -> u8 {
    nal.first().map_or(0, |byte| byte >> 1 & 63)
}

fn is_parameter_set(nal: &[u8]) -> bool {
    matches!(kind(nal), nal::VPS | nal::SPS | nal::PPS)
}

/// Creates the content of the hvcC box from a packet with start codes that contains the parameter sets, which every keyframe does.
/// The samples have to be converted with [`length_prefixed`], and the entry in the table of the samples can be called `hvc1`.
pub fn config_box(packet: &[u8]) -> Result<Vec<u8>> {
    let (nals, result) = nal::split(packet, Format::AnnexB);
    result?;
    let sps = nals.iter().find(|nal| kind(nal) == nal::SPS && nal.len() > 2).ok_or(Error::Invalid("a parameter set is missing"))?;
    let data = unescape(&sps[2..]);
    let sps = Sps::parse(&data)?;
    let mut out = vec![1];
    // Profile, tier and level are always at the same place of the SPS.
    out.extend_from_slice(&data[1..13]);
    // Unknown segmentation, unknown kind of parallelism
    out.extend_from_slice(&[0xf0, 0, 0xfc]);
    out.push(0xfc | match sps.shift[1] {
        _ if sps.components() == 1 => 0,
        (1, 1) => 1,
        (1, 0) => 2,
        _ => 3,
    });
    out.extend_from_slice(&[0xf8 | (sps.bit_depth - 8) as u8; 2]);
    // Unknown frame rate, one temporal layer that is nested, 4 bytes for a length
    out.extend_from_slice(&[0, 0, 0b00_001_1_11, 3]);
    for wanted in [nal::VPS, nal::SPS, nal::PPS] {
        let mut sets: Vec<&[u8]> = nals.iter().copied().filter(|nal| kind(nal) == wanted).collect();
        sets.dedup();
        if sets.is_empty() || sets.iter().any(|set| set.len() > u16::MAX as usize) {
            return Err(Error::Invalid("a parameter set is missing"));
        }
        // The samples do not contain other ones
        out.push(0x80 | wanted);
        out.extend_from_slice(&(sets.len() as u16).to_be_bytes());
        for set in sets {
            out.extend_from_slice(&(set.len() as u16).to_be_bytes());
            out.extend_from_slice(set);
        }
    }
    Ok(out)
}

/// Converts a packet with start codes to a sample of MP4: before every NAL unit are 4 bytes with its length.
/// The parameter sets are removed, because they are in the hvcC box.
pub fn length_prefixed(packet: &[u8]) -> Result<Vec<u8>> {
    let (nals, result) = nal::split(packet, Format::AnnexB);
    result?;
    let mut out = Vec::with_capacity(packet.len() + 16);
    for nal in nals.into_iter().filter(|nal| !is_parameter_set(nal)) {
        out.extend_from_slice(&(nal.len() as u32).to_be_bytes());
        out.extend_from_slice(nal);
    }
    Ok(out)
}
