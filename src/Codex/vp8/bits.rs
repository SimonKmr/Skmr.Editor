//! The arithmetic decoder which reads every value of a frame.

pub struct BoolReader<'a> {
    data: &'a [u8],
    /// The next bits, aligned to the top
    value: u64,
    /// How many bits of `value` are valid, without the 8 which are always needed
    count: i32,
    range: u32,
}

impl<'a> BoolReader<'a> {
    pub fn new(data: &'a [u8]) -> Self {
        BoolReader { data, value: 0, count: -8, range: 255 }
    }

    /// After the end of the data there are only zeros.
    #[inline]
    fn fill(&mut self) {
        if let Some((bytes, rest)) = self.data.split_first_chunk::<4>() {
            self.value |= (u32::from_be_bytes(*bytes) as u64) << (24 - self.count);
            self.count += 32;
            self.data = rest;
        } else {
            for _ in 0..4 {
                let byte = match self.data.split_first() {
                    Some((&byte, rest)) => {
                        self.data = rest;
                        byte
                    }
                    None => 0,
                };
                self.value |= (byte as u64) << (48 - self.count);
                self.count += 8;
            }
        }
    }

    /// Reads one bit that is 0 with the given probability of 256.
    #[inline(always)]
    pub fn read(&mut self, probability: u8) -> bool {
        if self.count < 0 {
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
        self.count -= shift as i32;
        bit
    }

    #[inline]
    pub fn flag(&mut self) -> bool {
        self.read(128)
    }

    pub fn literal(&mut self, bits: u32) -> u32 {
        (0..bits).fold(0, |value, _| value << 1 | self.flag() as u32)
    }

    /// The sign follows after the absolute value.
    pub fn signed(&mut self, bits: u32) -> i32 {
        let value = self.literal(bits) as i32;
        if self.flag() { -value } else { value }
    }

    /// A signed value which is only there if the flag before it is set.
    pub fn optional_signed(&mut self, bits: u32) -> Option<i32> {
        if self.flag() { Some(self.signed(bits)) } else { None }
    }

    /// Positive entries of a tree are the index of the next pair, others are the negative result.
    #[inline]
    pub fn tree(&mut self, tree: &[i8], probabilities: &[u8]) -> u8 {
        let mut index = 0;
        loop {
            let next = tree[index + self.read(probabilities[index >> 1]) as usize];
            if next <= 0 {
                return -next as u8;
            }
            index = next as usize;
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn end_of_data_gives_zeros() {
        let mut reader = BoolReader::new(&[]);
        assert!((0..1000).all(|_| !reader.flag()));
    }

    /// The encoder of RFC 6386, with the whole result as one long number
    fn write(bits: &[(u8, bool)]) -> Vec<u8> {
        let mut bytes = vec![0u8; 2];
        let (mut range, mut position) = (255u32, 0);
        let add = |bytes: &mut Vec<u8>, value: u32, position: usize| {
            bytes.resize(bytes.len().max(position / 8 + 3), 0);
            let mut carry = value << (8 - position % 8);
            for i in (0..position / 8 + 2).rev() {
                carry += bytes[i] as u32;
                bytes[i] = carry as u8;
                carry >>= 8;
            }
        };
        for &(probability, bit) in bits {
            let split = 1 + (((range - 1) * probability as u32) >> 8);
            if bit {
                add(&mut bytes, split, position);
                range -= split;
            } else {
                range = split;
            }
            while range < 128 {
                range <<= 1;
                position += 1;
            }
        }
        bytes
    }

    #[test]
    fn reads_what_was_written() {
        let mut random = 1u32;
        let bits: Vec<(u8, bool)> = (0..5000)
            .map(|_| {
                random = random.wrapping_mul(1664525).wrapping_add(1013904223);
                let probability = (random >> 24) as u8;
                (probability, (random >> 12 & 255) as u8 >= probability)
            })
            .collect();
        let data = write(&bits);
        let mut reader = BoolReader::new(&data);
        for (i, &(probability, bit)) in bits.iter().enumerate() {
            assert_eq!(reader.read(probability), bit, "bit {i}");
        }
    }
}
