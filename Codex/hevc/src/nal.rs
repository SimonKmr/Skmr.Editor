//! NAL units, and the two ways in which they are stored.

use codex_common::{Error, Result};

pub const RADL_N: u8 = 6;
pub const RASL_R: u8 = 9;
pub const RASL_N: u8 = 8;
pub const BLA_W_LP: u8 = 16;
pub const BLA_N_LP: u8 = 18;
pub const IDR_W_RADL: u8 = 19;
pub const IDR_N_LP: u8 = 20;
pub const VPS: u8 = 32;
pub const SPS: u8 = 33;
pub const PPS: u8 = 34;
pub const END_OF_SEQUENCE: u8 = 36;
pub const END_OF_STREAM: u8 = 37;

/// Type of a NAL unit with a picture
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Kind(pub u8);

impl Kind {
    pub fn is_irap(self) -> bool {
        (16..=23).contains(&self.0)
    }

    pub fn is_idr(self) -> bool {
        matches!(self.0, IDR_W_RADL | IDR_N_LP)
    }

    pub fn is_bla(self) -> bool {
        (BLA_W_LP..=BLA_N_LP).contains(&self.0)
    }

    pub fn is_rasl(self) -> bool {
        matches!(self.0, RASL_N | RASL_R)
    }

    /// Whether pictures of the same temporal layer can refer to its number.
    pub fn is_anchor(self) -> bool {
        let is_leading = (RADL_N..=RASL_R).contains(&self.0);
        let is_sub_layer_non_ref = self.0 < 16 && self.0.is_multiple_of(2);
        !is_leading && !is_sub_layer_non_ref
    }
}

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

/// Content of the hvcC box: format of the samples, and the parameter sets.
pub fn parse_config(data: &[u8]) -> Result<(Format, Vec<&[u8]>)> {
    const SHORT: Error = Error::Invalid("the hvcC box is too short");
    if data.len() < 23 {
        return Err(SHORT);
    }
    let format = Format::Length((data[21] & 3) as usize + 1);
    let mut nals = Vec::new();
    let mut rest = &data[23..];
    let mut take = |count: usize| {
        if rest.len() < count {
            return Err(SHORT);
        }
        let (part, after) = rest.split_at(count);
        rest = after;
        Ok(part)
    };
    let read = |bytes: &[u8]| (bytes[0] as usize) << 8 | bytes[1] as usize;
    for _ in 0..data[22] {
        let count = read(&take(3)?[1..]);
        for _ in 0..count {
            let length = read(take(2)?);
            nals.push(take(length)?);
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
