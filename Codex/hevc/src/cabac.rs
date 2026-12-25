//! Arithmetic decoder of the slice data.

use crate::contexts::{Contexts, NEXT, RANGE_LPS};

/// The window of 9 bits that is compared with the range begins at this bit of `value`. One bit above it is free for `bypass`.
const WINDOW: u32 = 54;

/// The state without the contexts. It is small enough to be copied to registers where many bins are read.
#[derive(Clone, Copy)]
pub struct Engine<'a> {
    data: &'a [u8],
    pos: usize,
    range: u32,
    value: u64,
    /// Bits below the window that were read ahead. Those that come later than them can already be there too, which changes nothing.
    spare: u32,
    /// Whether a number was too large
    pub is_damaged: bool,
}

pub struct Cabac<'a> {
    pub engine: Engine<'a>,
    pub contexts: Contexts,
}

impl<'a> Cabac<'a> {
    pub fn new(data: &'a [u8], contexts: Contexts) -> Self {
        let engine = Engine { data, pos: 0, range: 0, value: 0, spare: 0, is_damaged: false };
        let mut cabac = Cabac { engine, contexts };
        cabac.start(0);
        cabac
    }

    /// Begins to decode at a byte.
    pub fn start(&mut self, pos: usize) {
        let engine = &mut self.engine;
        engine.pos = pos + 7;
        engine.range = 510;
        engine.value = engine.word(pos) >> 1;
        engine.spare = 7 * 8 - 9;
    }

    /// Whether more was read than there is, then the data is damaged.
    pub fn is_exhausted(&self) -> bool {
        self.next_byte() > self.engine.data.len()
    }

    /// Position after the last byte of which a bit was used
    pub fn next_byte(&self) -> usize {
        self.engine.pos - (self.engine.spare >> 3) as usize
    }

    pub fn data(&self) -> &'a [u8] {
        self.engine.data
    }

    #[inline]
    pub fn bin(&mut self, context: usize) -> bool {
        self.engine.bin(&mut self.contexts.0[context])
    }

    #[inline]
    pub fn bypass(&mut self) -> bool {
        self.engine.bypass()
    }

    pub fn bypass_bits(&mut self, count: u32) -> u32 {
        self.engine.bypass_bits(count)
    }

    /// The bin that ends a slice, a part of it or the CABAC data before PCM samples. After 1 the next part starts at `next_byte`.
    pub fn terminate(&mut self) -> bool {
        let engine = &mut self.engine;
        if engine.spare < 8 {
            engine.fill();
        }
        engine.range -= 2;
        if engine.value >= (engine.range as u64) << WINDOW {
            return true;
        }
        if engine.range < 256 {
            engine.range <<= 1;
            engine.value <<= 1;
            engine.spare -= 1;
        }
        false
    }
}

impl Engine<'_> {
    /// The next 8 bytes, zeros after the end
    #[inline(always)]
    fn word(&self, pos: usize) -> u64 {
        match self.data.get(pos..pos + 8) {
            Some(bytes) => u64::from_be_bytes(bytes.try_into().unwrap()),
            None => self.last_word(pos),
        }
    }

    #[cold]
    fn last_word(&self, pos: usize) -> u64 {
        let mut bytes = [0; 8];
        let rest = self.data.get(pos..).unwrap_or(&[]);
        let count = rest.len().min(8);
        bytes[..count].copy_from_slice(&rest[..count]);
        u64::from_be_bytes(bytes)
    }

    /// Only for less than 54 spare bits. At least 47 are there afterwards.
    #[inline(always)]
    fn fill(&mut self) {
        self.value |= self.word(self.pos) >> (64 - WINDOW + self.spare);
        let count = (WINDOW - self.spare) >> 3;
        self.pos += count as usize;
        self.spare += 8 * count;
    }

    /// Without branches that depend on the data, because they could not be foreseen.
    #[inline(always)]
    pub fn bin(&mut self, state: &mut u8) -> bool {
        if self.spare < 8 {
            self.fill();
        }
        let old = *state as usize & 127;
        let lps = RANGE_LPS[old][(self.range >> 6 & 3) as usize] as u32;
        let rest = self.range - lps;
        let limit = (rest as u64) << WINDOW;
        let is_lps = self.value >= limit;
        let range = if is_lps { lps } else { rest };
        self.value -= if is_lps { limit } else { 0 };
        let shift = range.leading_zeros() - 23;
        self.range = range << shift;
        self.value <<= shift;
        self.spare -= shift;
        *state = NEXT[old + is_lps as usize * 128];
        (old & 1 != 0) != is_lps
    }

    #[inline(always)]
    pub fn bypass(&mut self) -> bool {
        if self.spare < 8 {
            self.fill();
        }
        self.bypass_filled()
    }

    #[inline(always)]
    fn bypass_filled(&mut self) -> bool {
        self.value <<= 1;
        self.spare -= 1;
        let limit = (self.range as u64) << WINDOW;
        let bin = self.value >= limit;
        self.value -= if bin { limit } else { 0 };
        bin
    }

    /// Up to 32 bins without context
    #[inline(always)]
    pub fn bypass_bits(&mut self, count: u32) -> u32 {
        if self.spare < count + 8 {
            self.fill();
        }
        let mut bits = 0;
        for _ in 0..count {
            bits = bits << 1 | self.bypass_filled() as u32;
        }
        bits
    }

    /// The part of a coefficient that is coded without contexts
    #[inline]
    pub fn remaining(&mut self, rice: u32) -> i32 {
        let mut prefix = 0;
        while self.bypass() {
            prefix += 1;
            if prefix > 20 {
                self.is_damaged = true;
                return 0;
            }
        }
        if prefix <= 3 {
            ((prefix << rice) + self.bypass_bits(rice)) as i32
        } else {
            ((((1 << (prefix - 3)) + 3 - 1) << rice) + self.bypass_bits(prefix - 3 + rice)) as i32
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::slice::SliceType;

    /// The definition of the specification, which reads single bits
    struct Simple<'a> {
        data: &'a [u8],
        pos: usize,
        range: u32,
        offset: u32,
    }

    impl Simple<'_> {
        fn bit(&mut self) -> u32 {
            self.pos += 1;
            self.data.get((self.pos - 1) / 8).map_or(0, |byte| (byte >> (7 - (self.pos - 1) % 8) & 1) as u32)
        }

        fn bin(&mut self, state: &mut u8) -> bool {
            let old = *state as usize;
            let lps = RANGE_LPS[old][(self.range >> 6 & 3) as usize] as u32;
            self.range -= lps;
            let is_lps = self.offset >= self.range;
            if is_lps {
                self.offset -= self.range;
                self.range = lps;
            }
            *state = NEXT[old + is_lps as usize * 128];
            while self.range < 256 {
                self.range <<= 1;
                self.offset = self.offset << 1 | self.bit();
            }
            (old & 1 == 1) != is_lps
        }

        fn bypass(&mut self) -> bool {
            self.offset = self.offset << 1 | self.bit();
            let bin = self.offset >= self.range;
            if bin {
                self.offset -= self.range;
            }
            bin
        }
    }

    #[test]
    fn is_the_same_as_the_definition() {
        let data: Vec<u8> = (0..500u32).map(|i| (i.wrapping_mul(2654435761) >> 13) as u8).collect();
        let mut cabac = Cabac::new(&data, Contexts::new(SliceType::B, false, 30));
        let mut contexts = cabac.contexts.0;
        let mut simple = Simple { data: &data, pos: 0, range: 510, offset: 0 };
        simple.offset = (0..9).fold(0, |value, _| value << 1 | simple.bit());
        for i in 0..5000 {
            if i % 7 == 3 {
                assert_eq!(cabac.bypass(), simple.bypass(), "{i}");
            } else if i % 31 == 0 {
                let count = i as u32 % 33;
                assert_eq!(cabac.bypass_bits(count), (0..count).fold(0, |value, _| value << 1 | simple.bypass() as u32), "{i}");
            } else {
                let context = i * 5 % contexts.len();
                assert_eq!(cabac.bin(context), simple.bin(&mut contexts[context]), "{i}");
            }
            assert_eq!(cabac.next_byte(), simple.pos.div_ceil(8));
        }
        assert!(cabac.is_exhausted());
    }
}
