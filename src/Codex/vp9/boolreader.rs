//! The arithmetic decoder, section 9.2 of the specification.

use codex_common::{Error, Result};

pub struct BoolReader<'a> {
    data: &'a [u8],
    position: usize,
    /// The next bits of the stream, starting at the highest bit
    value: u64,
    /// How many bits of `value` are filled
    filled: u32,
    range: u32,
    /// Bits that were made up after the end of the data
    missing: u32,
}

impl<'a> BoolReader<'a> {
    pub fn new(data: &'a [u8]) -> Result<Self> {
        if data.is_empty() {
            return Err(Error::Invalid("empty partition"));
        }
        let mut reader = BoolReader { data, position: 0, value: 0, filled: 0, range: 255, missing: 0 };
        if reader.bit() {
            return Err(Error::Invalid("marker of a partition"));
        }
        Ok(reader)
    }

    #[cold]
    #[inline(never)]
    fn fill_at_end(&mut self) {
        while self.filled <= 56 {
            match self.data.get(self.position) {
                Some(&byte) => self.value |= (byte as u64) << (56 - self.filled),
                None => self.missing = self.missing.saturating_add(8),
            }
            self.position += 1;
            self.filled += 8;
        }
    }

    #[inline(always)]
    fn fill(&mut self) {
        if let Some(bytes) = self.data.get(self.position..self.position + 8) {
            let next = u64::from_be_bytes(bytes.try_into().unwrap());
            // Bits of an incomplete byte are written again by the next call with the same values.
            self.value |= next >> self.filled;
            self.position += ((63 - self.filled) >> 3) as usize;
            self.filled |= 56;
        } else {
            // Without the bits of an incomplete byte
            self.value &= !(u64::MAX >> self.filled);
            self.fill_at_end();
        }
    }

    #[inline(always)]
    pub fn read(&mut self, probability: u8) -> bool {
        if self.filled < 8 {
            self.fill();
        }
        let split = 1 + (((self.range - 1) * probability as u32) >> 8);
        let big_split = (split as u64) << 56;
        let bit = self.value >= big_split;
        if bit {
            self.range -= split;
            self.value -= big_split;
        } else {
            self.range = split;
        }
        let shift = self.range.leading_zeros() - 24;
        self.range <<= shift;
        self.value <<= shift;
        self.filled -= shift;
        bit
    }

    #[inline(always)]
    pub fn bit(&mut self) -> bool {
        self.read(128)
    }

    pub fn literal(&mut self, count: u32) -> u32 {
        (0..count).fold(0, |value, _| value << 1 | self.bit() as u32)
    }

    /// `probabilities[n]` belongs to the node `tree[2 * n..]`. Values that are not positive are leaves.
    #[inline(always)]
    pub fn tree(&mut self, tree: &[i8], probabilities: &[u8]) -> usize {
        let mut node = 0;
        loop {
            let next = tree[node + self.read(probabilities[node >> 1]) as usize];
            if next <= 0 {
                return -next as usize;
            }
            node = next as usize;
        }
    }

    /// Fails if more was read than there is.
    pub fn check_end(&self) -> Result<()> {
        if self.missing > self.filled {
            return Err(Error::Invalid("a partition is too short"));
        }
        Ok(())
    }
}
