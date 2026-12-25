//! From differences of pixels to coefficients, the opposite direction of `crate::transform`.

// The two factors of `crate::transform`, times 4096
const SIN: i32 = 2217;
const COS: i32 = 5352;

/// The result is twice as large as the one of a transform which keeps the length.
#[inline]
pub fn forward(input: &[i16; 16]) -> [i16; 16] {
    let mut rows = [[0i32; 4]; 4];
    for (row, input) in rows.iter_mut().zip(input.chunks_exact(4)) {
        let i = [0, 1, 2, 3].map(|x| input[x] as i32 * 8);
        let (a, b, c, d) = (i[0] + i[3], i[1] + i[2], i[1] - i[2], i[0] - i[3]);
        *row = [a + b, (c * SIN + d * COS + 2048) >> 12, a - b, (d * SIN - c * COS + 2048) >> 12];
    }
    let mut output = [0; 16];
    for x in 0..4 {
        let i = [0, 1, 2, 3].map(|y| rows[y][x]);
        let (a, b, c, d) = (i[0] + i[3], i[1] + i[2], i[1] - i[2], i[0] - i[3]);
        output[x] = ((a + b + 8) >> 4) as i16;
        output[4 + x] = ((c * SIN + d * COS + 32768) >> 16) as i16;
        output[8 + x] = ((a - b + 8) >> 4) as i16;
        output[12 + x] = ((d * SIN - c * COS + 32768) >> 16) as i16;
    }
    output
}

/// The same value of up to 16 blocks
type Lanes = [i16; 16];

/// Up to 16 blocks of 4x4 with all operations at the same time, therefore ordered by the position in the block
pub struct Blocks(pub [Lanes; 16]);

impl Blocks {
    pub fn new() -> Self {
        Blocks([[0; 16]; 16])
    }

    /// Loads the differences between the source and a prediction, for a square of N pixels whose stride is N in the prediction.
    /// `first` is the number of the first block.
    #[inline]
    pub fn load<const N: usize>(&mut self, source: &[u8], stride: usize, prediction: &[u8], first: usize) {
        for y in 0..N {
            let (a, b) = (&source[y * stride..][..N], &prediction[y * N..][..N]);
            for x in 0..4 {
                let lanes = &mut self.0[y % 4 * 4 + x][first + y / 4 * (N / 4)..][..N / 4];
                for (lane, (a, b)) in lanes.iter_mut().zip(a.chunks_exact(4).zip(b.chunks_exact(4))) {
                    *lane = a[x] as i16 - b[x] as i16;
                }
            }
        }
    }

    /// The same as the function `forward`
    #[inline]
    pub fn forward(&mut self) {
        let values = &mut self.0;
        values.iter_mut().flatten().for_each(|value| *value *= 8);
        for y in 0..4 {
            pass(values, [0, 1, 2, 3].map(|x| y * 4 + x), 0, 12);
        }
        for x in 0..4 {
            pass(values, [0, 1, 2, 3].map(|y| y * 4 + x), 4, 16);
        }
    }

    #[inline]
    pub fn get(&self, index: usize) -> [i16; 16] {
        std::array::from_fn(|i| self.0[i][index])
    }
}

/// One direction of `forward`. Some results are shifted by `half` and others by `whole`, because their factors have 12 bits.
#[inline(always)]
fn pass(values: &mut [Lanes; 16], places: [usize; 4], half: u32, whole: u32) {
    let i = places.map(|place| values[place]);
    let round = |value: i16| (value + (1 << half >> 1)) >> half;
    let turn = |a: i16, a_factor: i32, b: i16, b_factor: i32| {
        ((a as i32 * a_factor + b as i32 * b_factor + (1 << whole >> 1)) >> whole) as i16
    };
    let mut output = [[0; 16]; 4];
    for lane in 0..16 {
        let (a, b) = (i[0][lane] + i[3][lane], i[1][lane] + i[2][lane]);
        let (c, d) = (i[1][lane] - i[2][lane], i[0][lane] - i[3][lane]);
        output[0][lane] = round(a + b);
        output[1][lane] = turn(c, SIN, d, COS);
        output[2][lane] = round(a - b);
        output[3][lane] = turn(d, SIN, c, -COS);
    }
    for (place, output) in places.into_iter().zip(output) {
        values[place] = output;
    }
}

/// Makes the block Y2 of the DC coefficients of all blocks of Y, it is again scaled by two.
pub fn forward_walsh(input: &[i16; 16]) -> [i16; 16] {
    let butterfly = |i: [i32; 4]| {
        let (a, b, c, d) = (i[0] + i[3], i[1] + i[2], i[1] - i[2], i[0] - i[3]);
        [a + b, c + d, a - b, d - c]
    };
    let mut rows = [[0; 4]; 4];
    for (row, input) in rows.iter_mut().zip(input.chunks_exact(4)) {
        *row = butterfly([0, 1, 2, 3].map(|x| input[x] as i32));
    }
    let mut output = [0; 16];
    for x in 0..4 {
        for (y, value) in butterfly([0, 1, 2, 3].map(|y| rows[y][x])).into_iter().enumerate() {
            output[y * 4 + x] = ((value + (value > 0) as i32) >> 1) as i16;
        }
    }
    output
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::transform::{add_block, inverse_walsh};

    #[test]
    fn inverse_restores_the_block() {
        let mut random = 7u32;
        for _ in 0..1000 {
            let mut next = |range: u32| {
                random = random.wrapping_mul(1664525).wrapping_add(1013904223);
                ((random >> 8) % range) as i16
            };
            let source: [u8; 16] = std::array::from_fn(|_| next(256) as u8);
            let mut pixels: [u8; 16] = std::array::from_fn(|_| next(256) as u8);
            let difference = std::array::from_fn(|i| source[i] as i16 - pixels[i] as i16);
            // The same block at all places
            let wide = |pixels: &[u8; 16]| -> [u8; 256] { std::array::from_fn(|i| pixels[i / 16 % 4 * 4 + i % 4]) };
            let coefficients = forward(&difference);
            let mut blocks = Blocks::new();
            blocks.load::<16>(&wide(&source), 16, &wide(&pixels), 0);
            blocks.forward();
            assert!((0..16).all(|i| blocks.get(i) == coefficients));
            add_block(&coefficients, &mut pixels, 4);
            assert!(source.iter().zip(&pixels).all(|(a, b)| a.abs_diff(*b) <= 1), "{source:?} {pixels:?}");

            let dc: [i16; 16] = std::array::from_fn(|_| next(4000) - 2000);
            let restored = inverse_walsh(&forward_walsh(&dc));
            assert!(dc.iter().zip(&restored).all(|(a, b)| a.abs_diff(*b) <= 1), "{dc:?} {restored:?}");
        }
    }
}
