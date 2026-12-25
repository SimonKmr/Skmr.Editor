//! Reading of single bits, as headers need it.

use codex_common::{Error, Result};

const END: Error = Error::Invalid("the data ends too early");

/// Removes the bytes that keep start codes out of a NAL unit.
pub fn unescape(nal: &[u8]) -> Vec<u8> {
    let mut out = Vec::with_capacity(nal.len());
    let mut start = 0;
    let mut i = 2;
    while i < nal.len() {
        if nal[i] > 3 {
            i += 3;
        } else if nal[i] == 3 && nal[i - 1] == 0 && nal[i - 2] == 0 {
            out.extend_from_slice(&nal[start..i]);
            start = i + 1;
            i += 3;
        } else {
            i += 1;
        }
    }
    out.extend_from_slice(&nal[start.min(nal.len())..]);
    out
}

pub struct Bits<'a> {
    data: &'a [u8],
    pos: usize,
}

impl<'a> Bits<'a> {
    pub fn new(data: &'a [u8]) -> Self {
        Bits { data, pos: 0 }
    }

    pub fn bit(&mut self) -> Result<u32> {
        let byte = *self.data.get(self.pos >> 3).ok_or(END)?;
        let bit = byte >> (7 - (self.pos & 7)) & 1;
        self.pos += 1;
        Ok(bit as u32)
    }

    pub fn flag(&mut self) -> Result<bool> {
        Ok(self.bit()? != 0)
    }

    /// Up to 32 bits
    pub fn bits(&mut self, count: u32) -> Result<u32> {
        let mut value = 0;
        for _ in 0..count {
            value = value << 1 | self.bit()?;
        }
        Ok(value)
    }

    pub fn skip(&mut self, count: usize) -> Result<()> {
        self.pos += count;
        if self.pos > self.data.len() * 8 {
            return Err(END);
        }
        Ok(())
    }

    /// Exp-Golomb code without sign
    pub fn ue(&mut self) -> Result<u32> {
        let mut zeros = 0;
        while self.bit()? == 0 {
            zeros += 1;
            if zeros > 31 {
                return Err(Error::Invalid("a number is too long"));
            }
        }
        Ok((1 << zeros) - 1 + self.bits(zeros)?)
    }

    /// The same, but larger values are an error.
    pub fn ue_max(&mut self, max: u32) -> Result<u32> {
        let value = self.ue()?;
        if value > max {
            return Err(Error::Invalid("a number is out of range"));
        }
        Ok(value)
    }

    /// Exp-Golomb code with sign
    pub fn se(&mut self) -> Result<i32> {
        let value = self.ue()? as i64;
        Ok(if value & 1 != 0 { (value + 1) / 2 } else { -value / 2 } as i32)
    }

    pub fn se_range(&mut self, min: i32, max: i32) -> Result<i32> {
        let value = self.se()?;
        if value < min || value > max {
            return Err(Error::Invalid("a number is out of range"));
        }
        Ok(value)
    }

    /// Position of the next byte that was not touched
    pub fn byte_pos(&self) -> usize {
        self.pos.div_ceil(8)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn removes_escapes() {
        assert_eq!(unescape(&[1, 0, 0, 3, 1, 0, 0, 3]), [1, 0, 0, 1, 0, 0]);
        assert_eq!(unescape(&[0, 0, 3, 0, 0, 3, 0]), [0, 0, 0, 0, 0]);
        assert_eq!(unescape(&[0, 3]), [0, 3]);
        assert_eq!(unescape(&[]), []);
    }

    #[test]
    fn exp_golomb() {
        // 1 010 011 00100 00101
        let mut bits = Bits::new(&[0b1010_0110, 0b0100_0010, 0b1000_0000]);
        assert_eq!(bits.ue(), Ok(0));
        assert_eq!(bits.ue(), Ok(1));
        assert_eq!(bits.se(), Ok(-1));
        assert_eq!(bits.se(), Ok(2));
        assert_eq!(bits.se(), Ok(-2));
        assert!(bits.ue().is_err());
    }
}
