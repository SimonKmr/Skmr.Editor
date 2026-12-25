//! Reads the coefficients and builds the picture from prediction and difference (sections 6.4.21 to 6.4.26).

use crate::adapt::CoefCounts;
use crate::block::*;
use crate::boolreader::BoolReader;
use crate::intra;
use crate::prob_tables::PARETO;
use crate::scan::{scan, ScanStep, TxType};
use crate::tile::Tile;
use crate::transform;
use codex_common::Result;

/// Coefficients of one transform block, everything is zero between two blocks.
pub struct Coefs {
    pub values: [i32; 1024],
    contexts: [u8; 1024],
}

impl Default for Coefs {
    fn default() -> Self {
        Coefs { values: [0; 1024], contexts: [0; 1024] }
    }
}

/// Probabilities of the larger values, by the probability that a value is not larger than one
pub static LARGE_VALUES: [[u8; 8]; 256] = {
    let mut all = [[0; 8]; 256];
    let mut prob = 1;
    while prob < 256 {
        let x = (prob - 1) / 2;
        let mut i = 0;
        while i < 8 {
            all[prob][i] =
                if prob & 1 == 1 { PARETO[x][i] } else { ((PARETO[x][i] as u32 + PARETO[x + 1][i] as u32) >> 1) as u8 };
            i += 1;
        }
        prob += 1;
    }
    all
};

/// Bits of large values. The first ones exist only with 10 or 12 bits.
pub static CATEGORY_6: [u8; 18] =
    [255, 255, 255, 255, 254, 254, 254, 252, 249, 243, 230, 196, 177, 153, 140, 133, 130, 129];

#[inline]
fn read_extra(r: &mut BoolReader, probs: &[u8]) -> i32 {
    probs.iter().fold(0, |value, &prob| value << 1 | r.read(prob) as i32)
}

/// Values from 2
#[inline]
pub fn read_large(r: &mut BoolReader, prob: u8, bit_depth: u8) -> i32 {
    let probs = &LARGE_VALUES[prob as usize];
    if !r.read(probs[0]) {
        if !r.read(probs[1]) {
            return 2;
        }
        return 3 + r.read(probs[2]) as i32;
    }
    if !r.read(probs[3]) {
        if !r.read(probs[4]) {
            return 5 + r.read(159) as i32;
        }
        return 7 + read_extra(r, &[165, 145]);
    }
    if !r.read(probs[5]) {
        if !r.read(probs[6]) {
            return 11 + read_extra(r, &[173, 148, 140]);
        }
        return 19 + read_extra(r, &[176, 155, 140, 135]);
    }
    if !r.read(probs[7]) {
        return 35 + read_extra(r, &[180, 157, 141, 134, 130]);
    }
    67 + read_extra(r, &CATEGORY_6[(12 - bit_depth) as usize..])
}

/// What selects the probabilities of all coefficients in a block
struct CoefKind<'a> {
    probs: &'a [[[u8; 3]; 6]; 6],
    steps: &'a [ScanStep],
    quantizers: [i32; 2],
    /// Blocks of 32x32 have half of the size
    shift: u32,
    bit_depth: u8,
}

/// What is known about the coefficients of a block
#[derive(Default)]
pub struct Extent {
    /// Number of coefficients that were read
    pub count: usize,
    /// Sum of all absolute values, no intermediate result of the transform is much larger.
    pub sum: u32,
    /// Everything behind the last position is zero.
    pub last: usize,
    /// All positions combined by "or"
    pub bits: usize,
}

fn read_coefs(
    r: &mut BoolReader,
    coefs: &mut Coefs,
    counts: &mut CoefCounts,
    kind: &CoefKind,
    mut context: usize,
) -> Extent {
    let mut has_zero_before = false;
    let mut quantizer = kind.quantizers[0];
    let mut extent = Extent { count: kind.steps.len(), ..Default::default() };
    for (i, step) in kind.steps.iter().enumerate() {
        let band = step.band as usize;
        if i > 0 {
            let [a, b] = step.neighbors.map(|position| coefs.contexts[position as usize & 1023]);
            context = (1 + a as usize + b as usize) >> 1;
        }
        let probs = &kind.probs[band][context];
        if !has_zero_before {
            let has_more = r.read(probs[0]);
            counts.has_more[band][context][has_more as usize] += 1;
            if !has_more {
                extent.count = i;
                return extent;
            }
        }
        let position = step.position as usize & 1023;
        let token = &mut counts.token[band][context];
        if !r.read(probs[1]) {
            token[0] += 1;
            coefs.contexts[position] = 0;
            has_zero_before = true;
        } else {
            let value;
            if !r.read(probs[2]) {
                token[1] += 1;
                value = 1;
                coefs.contexts[position] = 1;
            } else {
                token[2] += 1;
                value = read_large(r, probs[2], kind.bit_depth);
                coefs.contexts[position] = match value {
                    2 => 2,
                    3 | 4 => 3,
                    5..=10 => 4,
                    _ => 5,
                };
            }
            // Damaged data can have larger values than those for which the transform is made.
            let value = ((value as i64 * quantizer as i64) >> kind.shift).min(1 << 22) as i32;
            extent.sum = extent.sum.saturating_add(value as u32);
            extent.last = extent.last.max(position);
            extent.bits |= position;
            coefs.values[position] = if r.bit() { -value } else { value };
            has_zero_before = false;
        }
        quantizer = kind.quantizers[1];
    }
    extent
}

/// `part` is the index of a 4x4 block in a block of 8x8.
pub fn tx_type(block: &ModeInfo, plane: usize, tx: usize, part: usize, is_lossless: bool) -> TxType {
    match (plane, tx) {
        (1.., _) | (_, 3) => TxType::Dct,
        (_, 0) if is_lossless || block.is_inter() => TxType::Dct,
        (_, 0) if (block.size as usize) < BLOCK_8X8 => TxType::of_mode(block.sub_modes[part]),
        _ => TxType::of_mode(block.mode),
    }
}

/// Position of a transform block, in units of 4 samples
struct Place {
    plane: usize,
    /// Relative to the tile
    x: usize,
    y: usize,
    /// Row relative to the superblock
    left: usize,
}

impl Tile<'_, '_> {
    /// Predicts a block and adds the difference. Returns if there were coefficients.
    pub fn reconstruct(&mut self, at: Position, block: &ModeInfo) -> Result<bool> {
        let frame = self.frame;
        let mut has_coefs = false;
        for plane in 0..3 {
            let (shift_x, shift_y) = if plane > 0 { (frame.format.shift_x, frame.format.shift_y) } else { (0, 0) };
            let tx = if plane > 0 { block.uv_tx(shift_x, shift_y) } else { block.tx } as usize;
            let size = at.size.max(BLOCK_8X8);
            let (width, height) = (WIDTH_4[size] >> shift_x, HEIGHT_4[size] >> shift_y);
            // Position of the block, in units of 4 samples
            let (start_x, start_y) = ((at.col * 2) >> shift_x, (at.row * 2) >> shift_y);
            if block.is_inter() {
                self.predict_inter(at, block, plane)?;
            }
            let above_start = start_x - ((self.area.col * 2) >> shift_x);
            let left_start = start_y & ((16 >> shift_y) - 1);
            if block.is_skipped {
                self.neighbors.above_coefs[plane][above_start..above_start + width].fill(0);
                self.neighbors.left_coefs[plane][left_start..left_start + height].fill(0);
                if block.is_inter() {
                    continue;
                }
            }
            // Transform blocks outside of the frame are not stored.
            let end_x = ((frame.cols * 2) >> shift_x) - start_x;
            let end_y = ((frame.rows * 2) >> shift_y) - start_y;
            let step = 1 << tx;
            for y in (0..height.min(end_y)).step_by(step) {
                for x in (0..width.min(end_x)).step_by(step) {
                    let part = (y * 2 + x) & 3;
                    if !block.is_inter() {
                        let mode = match plane {
                            0 if at.size < BLOCK_8X8 => block.sub_modes[part],
                            0 => block.mode,
                            _ => block.uv_mode,
                        };
                        let edges = intra::Available {
                            left: at.has_left || x > 0,
                            above: at.has_above || y > 0,
                            above_right: x + step < width,
                        };
                        let last_x = ((frame.cols * 8) >> shift_x) - 1;
                        let last_y = ((frame.rows * 8) >> shift_y) - 1;
                        let plane = &mut self.planes[plane];
                        let position = ((above_start + x) * 4, (start_y + y) * 4);
                        let last = (last_x - plane.start, last_y);
                        intra::predict(&mut plane.rows, position, last, tx, mode, edges, frame.format.bit_depth);
                    }
                    if block.is_skipped {
                        continue;
                    }
                    let kind = tx_type(block, plane, tx, part, frame.header.is_lossless);
                    let place = Place { plane, x: above_start + x, y: start_y + y, left: left_start + y };
                    // Contexts beyond the edge of the frame stay zero.
                    let visible = (step.min(end_x - x), step.min(end_y - y));
                    has_coefs |= self.add_residual(block, tx, kind, place, visible);
                }
            }
        }
        Ok(has_coefs)
    }

    fn add_residual(
        &mut self,
        block: &ModeInfo,
        tx: usize,
        kind: TxType,
        place: Place,
        visible: (usize, usize),
    ) -> bool {
        let Place { plane, x, y, left } = place;
        let frame = self.frame;
        let step = 1 << tx;
        let is_color = (plane > 0) as usize;
        let above = &mut self.neighbors.above_coefs[plane][x..x + step];
        let left = &mut self.neighbors.left_coefs[plane][left..left + step];
        let context = above.iter().any(|&c| c != 0) as usize + left.iter().any(|&c| c != 0) as usize;
        let coef_kind = CoefKind {
            probs: &frame.probs.coef[tx][is_color][block.is_inter() as usize],
            steps: scan(tx, kind),
            quantizers: frame.quantizers[block.segment as usize][is_color],
            shift: (tx == 3) as u32,
            bit_depth: frame.format.bit_depth,
        };
        let counts = &mut self.counts.coef[tx][is_color][block.is_inter() as usize];
        let extent = read_coefs(&mut self.r, &mut self.coefs, counts, &coef_kind, context);
        let has_coefs = extent.count > 0;
        above[visible.0..].fill(0);
        left[visible.1..].fill(0);
        above[..visible.0].fill(has_coefs as u8);
        left[..visible.1].fill(has_coefs as u8);
        if has_coefs {
            let rows = &mut self.planes[plane].rows[y * 4..][..step * 4];
            let max = (1 << frame.format.bit_depth) - 1;
            let coefs = &mut self.coefs.values;
            if frame.header.is_lossless {
                transform::add_lossless(rows, x * 4, coefs, max);
            } else {
                transform::add(rows, x * 4, coefs, tx, kind, &extent, max);
            }
        }
        has_coefs
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::encoder::sink::Sink;
    use crate::encoder::BoolWriter;

    /// Damaged data can have the largest value in every coefficient of a block.
    #[test]
    fn largest_sum() {
        let probs = [[[128; 3]; 6]; 6];
        let mut writer = BoolWriter::new();
        for _ in 0..1024 {
            // There is a value, it is larger than one, and it belongs to the last category.
            let large = &LARGE_VALUES[128];
            let probs = [128, 128, 128, large[0], large[3], large[5], large[7]];
            probs.iter().chain(&CATEGORY_6[4..]).for_each(|&prob| writer.bit(true, prob));
            writer.bit(false, 128);
        }
        let data = writer.finish();
        let steps = scan(3, TxType::Dct);
        let kind = CoefKind { probs: &probs, steps, quantizers: [1828; 2], shift: 1, bit_depth: 8 };
        let mut coefs = Coefs::default();
        let mut reader = BoolReader::new(&data).unwrap();
        let extent = read_coefs(&mut reader, &mut coefs, &mut CoefCounts::default(), &kind, 0);
        assert_eq!((extent.count, extent.sum), (1024, u32::MAX));
        assert!(coefs.values.iter().all(|&value| value == 1 << 22));
    }
}
