//! The coefficients of a macroblock.

use crate::bits::BoolReader;
use crate::coeff_tables::CoeffProbs;
use crate::header::{Quantizers, Segmentation};
use crate::tables::{AC_QUANT, DC_QUANT};

pub const ZIGZAG: [u8; 16] = [0, 1, 4, 8, 5, 2, 3, 6, 9, 12, 13, 10, 7, 11, 14, 15];
pub const BANDS: [u8; 16] = [0, 1, 2, 3, 6, 4, 5, 6, 6, 6, 6, 6, 6, 6, 6, 7];

/// Ranges of larger values: the smallest one and the probabilities of the bits that are added to it
pub const LARGE: [(i32, &[u8]); 6] = [
    (5, &[159]),
    (7, &[165, 145]),
    (11, &[173, 148, 140]),
    (19, &[176, 155, 140, 135]),
    (35, &[180, 157, 141, 134, 130]),
    (67, &[254, 254, 243, 230, 196, 177, 153, 140, 133, 130, 129]),
];

/// Factors for DC and the other coefficients
#[derive(Clone, Copy, Default)]
pub struct BlockFactors {
    pub dc: i32,
    pub ac: i32,
}

#[derive(Clone, Copy, Default)]
pub struct Factors {
    pub y: BlockFactors,
    pub y2: BlockFactors,
    pub uv: BlockFactors,
}

impl Factors {
    pub fn for_segments(quantizers: &Quantizers, segmentation: &Segmentation) -> [Factors; 4] {
        std::array::from_fn(|segment| {
            let base = match (segmentation.is_enabled, segmentation.is_absolute) {
                (false, _) => quantizers.y_ac,
                (true, true) => segmentation.quantizer[segment],
                (true, false) => quantizers.y_ac + segmentation.quantizer[segment],
            }
            .clamp(0, 127);
            let dc = |delta: i32| DC_QUANT[(base + delta).clamp(0, 127) as usize] as i32;
            let ac = |delta: i32| AC_QUANT[(base + delta).clamp(0, 127) as usize] as i32;
            Factors {
                y: BlockFactors { dc: dc(quantizers.y_dc), ac: ac(0) },
                y2: BlockFactors { dc: dc(quantizers.y2_dc) * 2, ac: (ac(quantizers.y2_ac) * 155 / 100).max(8) },
                uv: BlockFactors { dc: dc(quantizers.uv_dc).min(132), ac: ac(quantizers.uv_ac) },
            }
        })
    }
}

/// Which blocks at the edge of a macroblock contain coefficients: 4 of Y, 2 of U, 2 of V and Y2
#[derive(Clone, Copy, Default)]
pub struct Context(pub [u8; 9]);

impl Context {
    /// For a macroblock without coefficients. Y2 is only changed by the ones which can have it.
    pub fn clear(&mut self, has_y2: bool) {
        self.0[..8].fill(0);
        if has_y2 {
            self.0[8] = 0;
        }
    }
}

pub struct Coefficients {
    /// 16 blocks of Y, 4 of U, 4 of V and Y2, already multiplied with the factors
    pub blocks: [[i16; 16]; 25],
    /// Position after the last coefficient, 0 for an empty block
    pub ends: [u8; 25],
}

impl Coefficients {
    pub fn new() -> Self {
        Coefficients { blocks: [[0; 16]; 25], ends: [0; 25] }
    }

    pub fn clear(&mut self) {
        for (block, end) in self.blocks.iter_mut().zip(&mut self.ends) {
            if *end > 0 {
                *block = [0; 16];
                *end = 0;
            }
        }
    }

    /// Must be cleared before. Returns whether there is any coefficient.
    pub fn read(
        &mut self,
        reader: &mut BoolReader,
        probs: &CoeffProbs,
        factors: &Factors,
        has_y2: bool,
        above: &mut Context,
        left: &mut Context,
    ) -> bool {
        let mut any = 0;
        let mut read = |index: usize, kind: usize, factors, above: &mut u8, left: &mut u8| {
            let context = (*above + *left) as usize;
            let end = read_block(reader, &probs[kind], context, (kind == 0) as usize, factors, &mut self.blocks[index]);
            self.ends[index] = end;
            any |= end;
            *above = (end > 0) as u8;
            *left = *above;
        };
        let mut y_kind = 3;
        if has_y2 {
            read(24, 1, factors.y2, &mut above.0[8], &mut left.0[8]);
            y_kind = 0;
        }
        for i in 0..16 {
            read(i, y_kind, factors.y, &mut above.0[i % 4], &mut left.0[i / 4]);
        }
        for i in 0..8 {
            let plane = 4 + i / 4 * 2;
            read(16 + i, 2, factors.uv, &mut above.0[plane + i % 2], &mut left.0[plane + i / 2 % 2]);
        }
        any > 0
    }
}

fn read_block(
    reader: &mut BoolReader,
    probs: &[[[u8; 11]; 3]; 8],
    context: usize,
    first: usize,
    factors: BlockFactors,
    block: &mut [i16; 16],
) -> u8 {
    let mut i = first;
    let mut p = &probs[BANDS[i] as usize][context];
    if !reader.read(p[0]) {
        return 0;
    }
    loop {
        // There is no end after a zero, so that only the other branches are possible
        while !reader.read(p[1]) {
            i += 1;
            if i == 16 {
                return 16;
            }
            p = &probs[BANDS[i] as usize][0];
        }
        let (value, context) = if reader.read(p[2]) { (read_large(reader, p), 2) } else { (1, 1) };
        let value = if reader.flag() { -value } else { value };
        let factor = if i == 0 { factors.dc } else { factors.ac };
        // Only damaged data does not fit, there the reference decoder also keeps the lower bits
        block[ZIGZAG[i] as usize] = (value * factor) as i16;
        i += 1;
        if i == 16 {
            return 16;
        }
        p = &probs[BANDS[i] as usize][context];
        if !reader.read(p[0]) {
            return i as u8;
        }
    }
}

/// Values from 2
fn read_large(reader: &mut BoolReader, p: &[u8; 11]) -> i32 {
    if !reader.read(p[3]) {
        return if !reader.read(p[4]) { 2 } else { 3 + reader.read(p[5]) as i32 };
    }
    let category = if !reader.read(p[6]) {
        reader.read(p[7]) as usize
    } else if !reader.read(p[8]) {
        2 + reader.read(p[9]) as usize
    } else {
        4 + reader.read(p[10]) as usize
    };
    let (base, bits) = LARGE[category];
    base + bits.iter().fold(0, |value, &prob| value << 1 | reader.read(prob) as i32)
}
