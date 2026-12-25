//! The arithmetic encoder, the opposite of section 9.2 of the specification.

use super::sink::Sink;

pub struct BoolWriter {
    data: Vec<u8>,
    low: u64,
    range: u32,
    /// Bits in `low` above the lowest 8 ones
    bits: u32,
}

impl BoolWriter {
    pub fn new() -> Self {
        let mut writer = BoolWriter { data: Vec::new(), low: 0, range: 255, bits: 0 };
        // Every partition starts with a marker.
        writer.bit(false, 128);
        writer
    }

    /// Moves all complete bytes to the data.
    #[inline(always)]
    fn flush_bytes(&mut self) {
        while self.bits >= 8 {
            self.bits -= 8;
            let shift = self.bits + 8;
            let byte = self.low >> shift;
            self.low &= (1 << shift) - 1;
            if byte > 0xff {
                for last in self.data.iter_mut().rev() {
                    *last = last.wrapping_add(1);
                    if *last != 0 {
                        break;
                    }
                }
            }
            self.data.push(byte as u8);
        }
    }

    pub fn finish(mut self) -> Vec<u8> {
        self.flush_bytes();
        // All bits of `low`, filled up to a whole byte
        self.low <<= 15;
        self.bits += 15;
        self.flush_bytes();
        // The last byte must not look like the marker of a superframe.
        if self.data.last().is_some_and(|last| last & 0xe0 == 0xc0) {
            self.data.push(0);
        }
        self.data
    }
}

impl Sink for BoolWriter {
    #[inline(always)]
    fn bit(&mut self, value: bool, prob: u8) {
        let split = 1 + (((self.range - 1) * prob as u32) >> 8);
        if value {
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
            self.flush_bytes();
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::boolreader::BoolReader;

    #[test]
    fn reader_understands_writer() {
        let mut state = 1u32;
        let mut next = || {
            state = state.wrapping_mul(1664525).wrapping_add(1013904223);
            state >> 16
        };
        let mut writer = BoolWriter::new();
        let bits: Vec<_> = (0..50000)
            .map(|i| {
                let prob = if i < 30000 { 1 + next() % 255 } else { [1, 255][i & 1] } as u8;
                (next() & 255 >= prob as u32, prob)
            })
            .collect();
        bits.iter().for_each(|&(value, prob)| writer.bit(value, prob));
        let data = writer.finish();
        let mut reader = BoolReader::new(&data).unwrap();
        for (value, prob) in bits {
            assert_eq!(reader.read(prob), value);
        }
        assert!(reader.check_end().is_ok());
    }
}
