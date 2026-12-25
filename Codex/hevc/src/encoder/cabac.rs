//! Arithmetic encoder, and the estimation of how many bits it would need.

use crate::contexts::{Contexts, NEXT, RANGE_LPS};

/// Where the syntax elements go to
pub trait Sink {
    fn bin(&mut self, context: usize, value: bool);
    /// Up to 16 bins without context, the highest one first
    fn bypass(&mut self, value: u32, count: u32);
    /// The bin that ends a slice or a part of it
    fn terminate(&mut self, _value: bool) {}
}

/// Writes the real data.
pub struct Writer {
    out: Vec<u8>,
    range: u32,
    /// The 10 lowest bits are the register of the specification, above them are bits that are finished but not written yet.
    low: u64,
    /// Number of the finished bits. The first one is always 0 and not counted.
    count: i32,
    pub contexts: Contexts,
}

impl Writer {
    pub fn new(contexts: Contexts) -> Self {
        Writer { out: Vec::new(), range: 510, low: 0, count: -1, contexts }
    }

    #[inline]
    fn shift(&mut self, count: u32) {
        self.low <<= count;
        self.count += count as i32;
        if self.count >= 32 {
            self.write();
        }
    }

    fn write(&mut self) {
        while self.count >= 8 {
            self.count -= 8;
            let value = self.low >> (self.count + 10);
            self.low &= (1 << (self.count + 10)) - 1;
            if value > 255 {
                for byte in self.out.iter_mut().rev() {
                    *byte = byte.wrapping_add(1);
                    if *byte != 0 {
                        break;
                    }
                }
            }
            self.out.push(value as u8);
        }
    }

    /// Ends the data after `terminate(true)`. It contains already the bit that has to follow after it.
    pub fn finish(mut self) -> Vec<u8> {
        self.shift(7);
        self.write();
        // Three more bits of the register, the last of them is always 1
        self.low = (self.low >> 7 | 1) << 7;
        let missing = (8 - (self.count + 3).rem_euclid(8)) % 8;
        self.shift(3 + missing as u32);
        self.write();
        self.out
    }
}

impl Sink for Writer {
    #[inline]
    fn bin(&mut self, context: usize, value: bool) {
        let state = &mut self.contexts.0[context];
        let old = *state as usize & 127;
        let lps = RANGE_LPS[old][(self.range >> 6 & 3) as usize] as u32;
        self.range -= lps;
        let is_lps = (old & 1 != 0) != value;
        if is_lps {
            self.low += self.range as u64;
            self.range = lps;
        }
        *state = NEXT[old + is_lps as usize * 128];
        let shift = self.range.leading_zeros() - 23;
        self.range <<= shift;
        self.shift(shift);
    }

    #[inline]
    fn bypass(&mut self, value: u32, count: u32) {
        debug_assert!(count <= 16 && value < 1 << count);
        self.low = (self.low << count) + self.range as u64 * value as u64;
        self.count += count as i32;
        if self.count >= 32 {
            self.write();
        }
    }

    fn terminate(&mut self, value: bool) {
        self.range -= 2;
        if value {
            self.low += self.range as u64;
            self.range = 2;
        } else if self.range < 256 {
            self.range <<= 1;
            self.shift(1);
        }
    }
}

/// Number of the units that `Estimate` counts for one bit
pub const BIT: u32 = 1024;

/// Length of a bin in parts of `BIT`, by the state of its context. The lowest bit of the index says whether the value is the less
/// probable one. Calculated from the probabilities 0.5 * 0.9492 ^ state.
#[rustfmt::skip]
pub static LENGTH: [u32; 128] = [
    1024, 1024, 951, 1101, 885, 1178, 824, 1255, 769, 1332, 719, 1409, 673, 1486, 630, 1563,
    591, 1640, 554, 1717, 520, 1794, 489, 1871, 460, 1948, 433, 2025, 407, 2102, 384, 2179,
    362, 2256, 341, 2333, 322, 2410, 304, 2487, 287, 2564, 271, 2641, 256, 2718, 241, 2795,
    228, 2872, 216, 2949, 204, 3026, 193, 3103, 182, 3180, 173, 3257, 163, 3334, 155, 3411,
    146, 3488, 139, 3565, 131, 3642, 124, 3719, 118, 3796, 111, 3873, 106, 3950, 100, 4027,
    95, 4104, 90, 4181, 85, 4258, 81, 4335, 77, 4412, 73, 4489, 69, 4566, 65, 4643,
    62, 4720, 59, 4797, 56, 4874, 53, 4951, 50, 5028, 47, 5105, 45, 5182, 43, 5259,
    40, 5336, 38, 5413, 36, 5490, 35, 5567, 33, 5644, 31, 5721, 29, 5798, 8, 7767,
];

/// Counts bits without changing the contexts.
pub struct Estimate<'a> {
    pub contexts: &'a Contexts,
    pub bits: u32,
}

impl<'a> Estimate<'a> {
    pub fn new(contexts: &'a Contexts) -> Self {
        Estimate { contexts, bits: 0 }
    }
}

/// Length of one bin
#[inline]
pub fn length(contexts: &Contexts, context: usize, value: bool) -> u32 {
    LENGTH[((contexts.0[context] ^ value as u8) & 127) as usize]
}

impl Sink for Estimate<'_> {
    #[inline]
    fn bin(&mut self, context: usize, value: bool) {
        self.bits += length(self.contexts, context, value);
    }

    #[inline]
    fn bypass(&mut self, _value: u32, count: u32) {
        self.bits += count * BIT;
    }
}

/// Changes only the contexts.
pub struct Adapt<'a>(pub &'a mut Contexts);

impl Sink for Adapt<'_> {
    #[inline]
    fn bin(&mut self, context: usize, value: bool) {
        let state = &mut self.0 .0[context];
        let old = *state as usize & 127;
        *state = NEXT[old + ((old & 1 != 0) != value) as usize * 128];
    }

    fn bypass(&mut self, _value: u32, _count: u32) {}
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::cabac::Cabac;
    use crate::slice::SliceType;

    #[test]
    fn can_be_decoded() {
        for length in [0, 1, 2, 7, 50, 3000] {
            let contexts = Contexts::new(SliceType::P, false, 30);
            let mut writer = Writer::new(contexts.clone());
            // Mostly the same value, so that long carries happen
            let value = |i: u32| i.wrapping_mul(2654435761) >> 28 == 0;
            let bypass = |i: u32| if i % 200 < 100 { 0xffff >> (16 - i % 17) } else { i.wrapping_mul(2654435761) >> 16 & ((1 << (i % 17)) - 1) };
            for i in 0..length {
                writer.bin(i as usize % 150, value(i));
                writer.bypass(bypass(i), i % 17);
                if i % 11 == 0 {
                    writer.terminate(false);
                }
            }
            writer.terminate(true);
            let data = writer.finish();
            let mut cabac = Cabac::new(&data, contexts);
            for i in 0..length {
                assert_eq!(cabac.bin(i as usize % 150), value(i));
                assert_eq!(cabac.bypass_bits(i % 17), bypass(i));
                if i % 11 == 0 {
                    assert!(!cabac.terminate());
                }
            }
            assert!(cabac.terminate());
            assert_eq!(cabac.next_byte(), data.len());
        }
    }
}
