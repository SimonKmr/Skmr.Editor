//! Arithmetic decoder of the slice data.

use crate::contexts::{Contexts, NEXT_LPS, RANGE_LPS};

/// The window of 9 bits that is compared with the range is followed by `spare` bits that were read ahead.
pub struct Cabac<'a> {
    data: &'a [u8],
    pos: usize,
    range: u32,
    value: u64,
    spare: u32,
    pub contexts: Contexts,
}

impl<'a> Cabac<'a> {
    pub fn new(data: &'a [u8], contexts: Contexts) -> Self {
        let mut cabac = Cabac { data, pos: 0, range: 0, value: 0, spare: 0, contexts };
        cabac.start(0);
        cabac
    }

    /// Begins to decode at a byte.
    pub fn start(&mut self, pos: usize) {
        self.pos = pos;
        self.range = 510;
        self.value = 0;
        self.spare = 0;
        self.fill();
        // The first 9 bits belong to the window
        self.spare -= 9;
    }

    /// Whether more was read than there is, then the data is damaged.
    pub fn is_exhausted(&self) -> bool {
        self.next_byte() > self.data.len()
    }

    /// Position after the last byte of which a bit was used
    pub fn next_byte(&self) -> usize {
        self.pos - (self.spare >> 3) as usize
    }

    pub fn data(&self) -> &'a [u8] {
        self.data
    }

    /// At least 47 bits are spare afterwards. After the end zeros follow.
    #[inline(always)]
    fn fill(&mut self) {
        let count = (55 - self.spare) >> 3;
        let word = match self.data.get(self.pos..self.pos + 8) {
            Some(bytes) => u64::from_be_bytes(bytes.try_into().unwrap()),
            None => self.last_word(),
        };
        self.value = self.value << (8 * count) | word >> (64 - 8 * count);
        self.spare += 8 * count;
        self.pos += count as usize;
    }

    #[cold]
    fn last_word(&self) -> u64 {
        let mut bytes = [0; 8];
        let rest = self.data.get(self.pos..).unwrap_or(&[]);
        let count = rest.len().min(8);
        bytes[..count].copy_from_slice(&rest[..count]);
        u64::from_be_bytes(bytes)
    }

    #[inline(always)]
    pub fn bin(&mut self, context: usize) -> bool {
        if self.spare < 8 {
            self.fill();
        }
        let state = &mut self.contexts.0[context];
        let old = *state as usize & 127;
        let lps = RANGE_LPS[old >> 1][(self.range >> 6 & 3) as usize] as u32;
        let range = self.range - lps;
        let limit = (range as u64) << self.spare;
        if self.value < limit {
            let shift = (range < 256) as u32;
            self.range = range << shift;
            self.spare -= shift;
            *state = if old < 124 { old as u8 + 2 } else { old as u8 };
            old & 1 != 0
        } else {
            self.value -= limit;
            let shift = lps.leading_zeros() - 23;
            self.range = lps << shift;
            self.spare -= shift;
            *state = NEXT_LPS[old];
            old & 1 == 0
        }
    }

    #[inline(always)]
    pub fn bypass(&mut self) -> bool {
        if self.spare < 8 {
            self.fill();
        }
        self.spare -= 1;
        let limit = (self.range as u64) << self.spare;
        let bin = self.value >= limit;
        if bin {
            self.value -= limit;
        }
        bin
    }

    /// Up to 32 bins without context
    #[inline]
    pub fn bypass_bits(&mut self, count: u32) -> u32 {
        if self.spare < count + 8 {
            self.fill();
        }
        let mut bits = 0;
        for _ in 0..count {
            self.spare -= 1;
            let limit = (self.range as u64) << self.spare;
            let bin = self.value >= limit;
            if bin {
                self.value -= limit;
            }
            bits = bits << 1 | bin as u32;
        }
        bits
    }

    /// The bin that ends a slice, a part of it or the CABAC data before PCM samples. After 1 the next part starts at `next_byte`.
    pub fn terminate(&mut self) -> bool {
        if self.spare < 8 {
            self.fill();
        }
        self.range -= 2;
        let limit = (self.range as u64) << self.spare;
        if self.value >= limit {
            return true;
        }
        if self.range < 256 {
            self.range <<= 1;
            self.spare -= 1;
        }
        false
    }
}
