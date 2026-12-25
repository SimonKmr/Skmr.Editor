//! The arithmetic encoder, the counterpart of `BoolReader`.

pub struct BoolWriter {
    bytes: Vec<u8>,
    /// The end of the number which is written, `8 + bits` bits and maybe a carry above them
    low: u64,
    bits: u32,
    range: u32,
}

impl BoolWriter {
    pub fn new() -> Self {
        BoolWriter { bytes: Vec::new(), low: 0, bits: 0, range: 255 }
    }

    /// Writes a bit that is 0 with the given probability of 256.
    #[inline]
    pub fn write(&mut self, probability: u8, bit: bool) {
        let split = 1 + (((self.range - 1) * probability as u32) >> 8);
        if bit {
            self.low += split as u64;
            self.range -= split;
        } else {
            self.range = split;
        }
        let shift = self.range.leading_zeros() - 24;
        self.range <<= shift;
        self.low <<= shift;
        self.bits += shift;
        if self.bits >= 32 {
            self.bits -= 32;
            let rest = self.bits + 8;
            self.push::<4>(self.low >> rest);
            self.low &= (1 << rest) - 1;
        }
    }

    /// Appends the lower bytes of a value, the bit above them is a carry.
    fn push<const N: usize>(&mut self, value: u64) {
        if value >> (N * 8) > 0 {
            for byte in self.bytes.iter_mut().rev() {
                *byte = byte.wrapping_add(1);
                if *byte != 0 {
                    break;
                }
            }
        }
        self.bytes.extend(&value.to_be_bytes()[8 - N..]);
    }

    pub fn literal(&mut self, value: u32, bits: u32) {
        for i in (0..bits).rev() {
            self.write(128, value >> i & 1 == 1);
        }
    }

    pub fn flag(&mut self, bit: bool) {
        self.write(128, bit);
    }

    /// A flag whether the value is not zero, and then the value and its sign
    pub fn optional_signed(&mut self, value: i32, bits: u32) {
        self.flag(value != 0);
        if value != 0 {
            self.literal(value.unsigned_abs(), bits);
            self.flag(value < 0);
        }
    }

    pub fn finish(mut self) -> Vec<u8> {
        // At most 39 bits are left
        self.push::<5>(self.low << (32 - self.bits));
        self.bytes
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::bits::BoolReader;

    #[test]
    fn reader_gets_the_same_bits() {
        for (seed, limit) in [(1u32, 256), (2, 20), (3, 2), (4, 256)] {
            let mut random = seed;
            let bits: Vec<(u8, bool)> = (0..20000)
                .map(|_| {
                    random = random.wrapping_mul(1664525).wrapping_add(1013904223);
                    let probability = (random >> 24).max(1) as u8;
                    // Rare bits often lead to a carry through many bytes
                    (probability, if limit == 256 { (random >> 12 & 255) as u8 >= probability } else { (random >> 12) % limit != 0 })
                })
                .collect();
            let mut writer = BoolWriter::new();
            for &(probability, bit) in &bits {
                writer.write(probability, bit);
            }
            let data = writer.finish();
            let mut reader = BoolReader::new(&data);
            for (i, &(probability, bit)) in bits.iter().enumerate() {
                assert_eq!(reader.read(probability), bit, "bit {i}");
            }
        }
    }
}
