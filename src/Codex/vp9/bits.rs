//! Reader for the uncompressed header, which consists of plain bits.

use codex_common::{Error, Result};

pub struct BitReader<'a> {
    data: &'a [u8],
    position: usize,
}

impl<'a> BitReader<'a> {
    pub fn new(data: &'a [u8]) -> Self {
        BitReader { data, position: 0 }
    }

    pub fn bit(&mut self) -> Result<bool> {
        let byte = *self.data.get(self.position >> 3).ok_or(Error::Invalid("header is too short"))?;
        let bit = byte >> (7 - (self.position & 7)) & 1;
        self.position += 1;
        Ok(bit == 1)
    }

    pub fn bits(&mut self, count: u32) -> Result<u32> {
        let mut value = 0;
        for _ in 0..count {
            value = value << 1 | self.bit()? as u32;
        }
        Ok(value)
    }

    /// The sign follows after the value.
    pub fn signed(&mut self, count: u32) -> Result<i32> {
        let value = self.bits(count)? as i32;
        Ok(if self.bit()? { -value } else { value })
    }

    /// Number of bytes that were read, also partly.
    pub fn bytes(&self) -> usize {
        self.position.div_ceil(8)
    }
}
