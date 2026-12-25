//! Different QPs inside of a picture. Errors are easy to see in flat areas, and hidden in areas with a lot of texture.

use super::decide::Original;

/// Change of QP when the variance is twice as large
const STRENGTH: f32 = 0.4;
const LARGEST: f32 = 6.0;

/// How much the QP should change for every block of 16x16. The average is about 0.
pub fn offsets(original: &Original, bit_depth: u32) -> Vec<f32> {
    let (w, h) = (original.width, original.height);
    let mut energies = Vec::with_capacity(w.div_ceil(16) * h.div_ceil(16));
    for y in (0..h).step_by(16) {
        for x in (0..w).step_by(16) {
            let energy: f32 = (0..3).map(|component| {
                let shift = (component > 0) as usize;
                let size = 16 >> shift;
                let (columns, lines) = (size.min((w - x) >> shift), size.min((h - y) >> shift));
                variance(original.at(component, x, y), columns, lines)
            }).sum();
            // The variance of samples with 8 bits. Nobody sees whether it is smaller than 1.
            energies.push((energy / (1 << (2 * (bit_depth - 8))) as f32 + 1.0).log2());
        }
    }
    let average = energies.iter().sum::<f32>() / energies.len().max(1) as f32;
    energies.iter().map(|energy| (STRENGTH * (energy - average)).clamp(-LARGEST, LARGEST)).collect()
}

fn variance(source: super::metrics::Source, w: usize, h: usize) -> f32 {
    let (mut sum, mut squares) = (0u32, 0u64);
    for y in 0..h {
        for &sample in source.line(y, w) {
            sum += sample as u32;
            squares += (sample as u32 * sample as u32) as u64;
        }
    }
    let mean = sum as f32 / (w * h) as f32;
    (squares as f32 / (w * h) as f32 - mean * mean).max(0.0)
}
