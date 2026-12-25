//! Reading of single bits, for the headers and for slices without arithmetic coding.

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

/// After the end of the data only zeros are read. `check` tells whether that happened.
pub struct Bits<'a> {
    data: &'a [u8],
    pos: usize,
    /// Position of the last bit that is set, it marks the end.
    end: usize,
}

impl<'a> Bits<'a> {
    pub fn new(data: &'a [u8]) -> Self {
        let end = data.iter().rposition(|&byte| byte != 0).map_or(0, |last| last * 8 + 7 - data[last].trailing_zeros() as usize);
        Bits { data, pos: 0, end }
    }

    /// The next 32 bits
    #[inline]
    pub fn peek(&self) -> u32 {
        let start = self.pos >> 3;
        let word = match self.data.get(start..start + 8) {
            Some(bytes) => u64::from_be_bytes(bytes.try_into().unwrap()),
            None => self.last_word(start),
        };
        (word << (self.pos & 7) >> 32) as u32
    }

    #[cold]
    fn last_word(&self, start: usize) -> u64 {
        let mut bytes = [0; 8];
        let rest = self.data.get(start..).unwrap_or(&[]);
        let count = rest.len().min(8);
        bytes[..count].copy_from_slice(&rest[..count]);
        u64::from_be_bytes(bytes)
    }

    #[inline]
    pub fn skip(&mut self, count: u32) {
        self.pos += count as usize;
    }

    /// Up to 32 bits
    #[inline]
    pub fn bits(&mut self, count: u32) -> u32 {
        if count == 0 {
            return 0;
        }
        let value = self.peek() >> (32 - count);
        self.skip(count);
        value
    }

    #[inline]
    pub fn flag(&mut self) -> bool {
        self.bits(1) != 0
    }

    /// Exp-Golomb code without sign. A code that is too long is read as the largest value.
    #[inline]
    pub fn ue(&mut self) -> u32 {
        let zeros = self.peek().leading_zeros();
        if zeros > 31 {
            self.skip(32);
            return u32::MAX;
        }
        self.skip(zeros);
        self.bits(zeros + 1) - 1
    }

    /// The same, but larger values are an error.
    pub fn ue_max(&mut self, max: u32) -> Result<u32> {
        let value = self.ue();
        if value > max {
            return Err(Error::Invalid("a number is out of range"));
        }
        Ok(value)
    }

    /// Exp-Golomb code with sign
    #[inline]
    pub fn se(&mut self) -> i32 {
        let value = self.ue() as i64;
        (if value & 1 != 0 { (value + 1) / 2 } else { -value / 2 }) as i32
    }

    pub fn se_range(&mut self, min: i32, max: i32) -> Result<i32> {
        let value = self.se();
        if value < min || value > max {
            return Err(Error::Invalid("a number is out of range"));
        }
        Ok(value)
    }

    /// Whether something follows before the bits that end the NAL unit
    #[inline]
    pub fn has_more(&self) -> bool {
        self.pos < self.end
    }

    /// An error if more was read than there is
    #[inline]
    pub fn check(&self) -> Result<()> {
        if self.pos > self.data.len() * 8 { Err(END) } else { Ok(()) }
    }

    pub fn align(&mut self) {
        self.pos = self.pos.next_multiple_of(8);
    }

    pub fn bit_pos(&self) -> u32 {
        self.pos as u32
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
        assert_eq!((bits.ue(), bits.ue()), (0, 1));
        assert_eq!((bits.se(), bits.se()), (-1, 2));
        assert!(bits.has_more());
        assert_eq!(bits.se(), -2);
        assert!(!bits.has_more());
        assert!(bits.check().is_ok());
        assert_eq!(bits.ue(), u32::MAX);
        assert!(bits.check().is_err());
    }
}
