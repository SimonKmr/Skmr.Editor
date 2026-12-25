//! Writing of single bits, and of NAL units.

#[derive(Default)]
pub struct BitWriter {
    data: Vec<u8>,
    /// Free bits in the last byte
    free: u32,
}

impl BitWriter {
    /// Up to 32 bits
    pub fn bits(&mut self, value: u32, count: u32) {
        for i in (0..count).rev() {
            if self.free == 0 {
                self.data.push(0);
                self.free = 8;
            }
            self.free -= 1;
            *self.data.last_mut().unwrap() |= ((value >> i & 1) as u8) << self.free;
        }
    }

    pub fn flag(&mut self, value: bool) {
        self.bits(value as u32, 1);
    }

    /// Exp-Golomb code without sign
    pub fn ue(&mut self, value: u32) {
        let count = 32 - (value + 1).leading_zeros();
        self.bits(0, count - 1);
        self.bits(value + 1, count);
    }

    /// Exp-Golomb code with sign
    pub fn se(&mut self, value: i32) {
        self.ue(if value > 0 { 2 * value as u32 - 1 } else { 2 * value.unsigned_abs() });
    }

    /// Ends with a 1 and zeros up to the next byte, as every NAL unit and every header of a slice does.
    pub fn finish(mut self) -> Vec<u8> {
        self.flag(true);
        self.data
    }
}

/// Appends data and inserts a 3 where it could be mistaken for a start code. The data before it must not end with a zero.
pub fn escape(data: &[u8], out: &mut Vec<u8>) {
    let mut zeros = 0;
    for &byte in data {
        if zeros == 2 && byte <= 3 {
            out.push(3);
            zeros = 0;
        }
        out.push(byte);
        zeros = if byte == 0 { zeros + 1 } else { 0 };
    }
}

/// Start code and header of a NAL unit
pub fn start_nal(kind: u8, out: &mut Vec<u8>) {
    out.extend_from_slice(&[0, 0, 0, 1, kind << 1, 1]);
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::bits::{unescape, Bits};

    #[test]
    fn can_be_read_again() {
        let mut writer = BitWriter::default();
        for i in 0..300 {
            writer.ue(i);
            writer.se(150 - i as i32);
            writer.bits(i, 9);
        }
        let data = writer.finish();
        let mut out = Vec::new();
        escape(&data, &mut out);
        assert!(out.windows(3).all(|part| part[..2] != [0, 0] || part[2] > 2));
        let data = unescape(&out);
        let mut bits = Bits::new(&data);
        for i in 0..300 {
            assert_eq!(bits.ue(), Ok(i));
            assert_eq!(bits.se(), Ok(150 - i as i32));
            assert_eq!(bits.bits(9), Ok(i));
        }
    }
}
