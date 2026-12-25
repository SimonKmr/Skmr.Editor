//! NAL units, and the two ways in which they are stored.

use codex_common::{Error, Result};

pub const SLICE: u8 = 1;
pub const PARTITION_A: u8 = 2;
pub const PARTITION_C: u8 = 4;
pub const IDR: u8 = 5;
pub const SEI: u8 = 6;
pub const SPS: u8 = 7;
pub const PPS: u8 = 8;
pub const END_OF_SEQUENCE: u8 = 10;
pub const END_OF_STREAM: u8 = 11;

/// How the NAL units of an access unit are separated.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Format {
    /// Start codes 00 00 01
    AnnexB,
    /// The length before every NAL unit, with this number of bytes
    Length(usize),
}

/// Calls the function for every NAL unit, stops at the first error of the container.
pub fn split(data: &[u8], format: Format) -> (Vec<&[u8]>, Result<()>) {
    match format {
        Format::AnnexB => split_annex_b(data),
        Format::Length(size) => split_length(data, size),
    }
}

fn split_length(mut data: &[u8], size: usize) -> (Vec<&[u8]>, Result<()>) {
    let mut nals = Vec::new();
    while !data.is_empty() {
        if data.len() < size {
            return (nals, Err(Error::Invalid("the length of a NAL unit is missing")));
        }
        let (length, rest) = data.split_at(size);
        let length = length.iter().fold(0usize, |sum, &byte| sum << 8 | byte as usize);
        if length > rest.len() {
            return (nals, Err(Error::Invalid("a NAL unit is longer than the data")));
        }
        nals.push(&rest[..length]);
        data = &rest[length..];
    }
    (nals, Ok(()))
}

fn split_annex_b(data: &[u8]) -> (Vec<&[u8]>, Result<()>) {
    let mut nals = Vec::new();
    let mut start = None;
    let mut i = 2;
    while i < data.len() {
        if data[i] > 1 {
            i += 3;
        } else if data[i] == 1 && data[i - 1] == 0 && data[i - 2] == 0 {
            if let Some(start) = start {
                nals.push(trim(&data[start..i - 2]));
            }
            start = Some(i + 1);
            i += 3;
        } else {
            i += 1;
        }
    }
    match start {
        Some(start) => nals.push(trim(&data[start..])),
        None if data.is_empty() => {}
        None => return (nals, Err(Error::Invalid("there is no start code"))),
    }
    (nals, Ok(()))
}

fn trim(nal: &[u8]) -> &[u8] {
    let end = nal.iter().rposition(|&byte| byte != 0).map_or(0, |last| last + 1);
    &nal[..end]
}

/// Content of the avcC box: format of the samples, and the parameter sets.
pub fn parse_config(data: &[u8]) -> Result<(Format, Vec<&[u8]>)> {
    const SHORT: Error = Error::Invalid("the avcC box is too short");
    if data.len() < 7 {
        return Err(SHORT);
    }
    let format = Format::Length((data[4] & 3) as usize + 1);
    let mut nals = Vec::new();
    let mut rest = &data[5..];
    for mask in [31, 255] {
        let (&count, after) = rest.split_first().ok_or(SHORT)?;
        rest = after;
        for _ in 0..count & mask {
            let (length, after) = rest.split_at_checked(2).ok_or(SHORT)?;
            let length = (length[0] as usize) << 8 | length[1] as usize;
            let (nal, after) = after.split_at_checked(length).ok_or(SHORT)?;
            nals.push(nal);
            rest = after;
        }
    }
    Ok((format, nals))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn splits_start_codes() {
        let (nals, result) = split(&[0, 0, 0, 1, 5, 6, 0, 0, 0, 1, 7, 0, 0, 1, 8, 9], Format::AnnexB);
        assert_eq!(nals, [&[5u8, 6][..], &[7], &[8, 9]]);
        assert!(result.is_ok());
        assert!(split(&[1, 2, 3], Format::AnnexB).1.is_err());
    }

    #[test]
    fn splits_lengths() {
        let (nals, result) = split(&[0, 2, 5, 6, 0, 1, 7], Format::Length(2));
        assert_eq!(nals, [&[5u8, 6][..], &[7]]);
        assert!(result.is_ok());
        let (nals, result) = split(&[0, 1, 5, 0, 9, 7], Format::Length(2));
        assert_eq!(nals, [&[5u8][..]]);
        assert!(result.is_err());
    }
}
