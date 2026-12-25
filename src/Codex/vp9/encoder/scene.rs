//! Compares small versions of the frames, to find new scenes and to estimate how difficult a frame is.

use crate::frame::Picture;

/// Average brightness of 8x8 samples
pub struct Thumbnail {
    data: Vec<i32>,
    width: usize,
    height: usize,
    /// Average difference of neighboring samples
    detail: f32,
}

/// Size of the compared blocks, and how far they are moved
const BLOCK: usize = 4;
const RANGE: isize = 3;

/// Average difference of the samples in units of 1/16, for 8 bits
#[derive(Clone, Copy, Debug, Default)]
pub struct Difficulty {
    /// To the previous frame, never larger than the one inside of the frame
    pub inter: f32,
    pub is_new_scene: bool,
    /// Between neighboring samples
    pub detail: f32,
}

impl Thumbnail {
    pub fn new(picture: &Picture) -> Self {
        let plane = &picture.planes[0];
        let (width, height) = (plane.width.div_ceil(8), plane.height.div_ceil(8));
        let shift = 2 + picture.format.bit_depth - 8;
        let mut data = vec![0; width * height];
        for (to, rows) in data.chunks_exact_mut(width).zip(plane.data.chunks(8 * plane.stride)) {
            for row in rows.chunks_exact(plane.stride) {
                for (to, samples) in to.iter_mut().zip(row.as_chunks::<8>().0) {
                    *to += samples.iter().map(|&sample| sample as i32).sum::<i32>();
                }
            }
            to.iter_mut().for_each(|sum| *sum >>= shift);
        }
        let mut detail = 0;
        let mut rows = plane.data.chunks_exact(plane.stride).take(plane.height);
        let mut above = rows.next().unwrap_or(&[]);
        for row in rows {
            let mut sum = 0;
            for x in 1..plane.width {
                sum += (row[x].abs_diff(above[x]) + row[x].abs_diff(row[x - 1])) as u32;
            }
            detail += sum as u64;
            above = row;
        }
        let scale = 8.0 / (1 << (picture.format.bit_depth - 8)) as f32;
        let detail = detail as f32 * scale / (plane.width * plane.height) as f32;
        Thumbnail { data, width, height, detail }
    }

    pub fn compare(&self, previous: Option<&Thumbnail>) -> Difficulty {
        let (mut intra_sum, mut inter_sum, mut count) = (0, 0, 0);
        for y in (0..self.height).step_by(BLOCK) {
            for x in (0..self.width).step_by(BLOCK) {
                let (width, height) = (BLOCK.min(self.width - x), BLOCK.min(self.height - y));
                let samples = || (0..height).flat_map(move |i| (0..width).map(move |j| (y + i, x + j)));
                let at = |(y, x): (usize, usize)| self.data[y * self.width + x];
                let size = (width * height) as i32;
                let mean = samples().map(at).sum::<i32>() / size;
                let intra: i32 = samples().map(|p| (at(p) - mean).abs()).sum();
                let mut inter = intra;
                if let Some(previous) = previous {
                    for dy in -RANGE..=RANGE {
                        for dx in -RANGE..=RANGE {
                            let moved = |(y, x): (usize, usize)| {
                                let y = y.saturating_add_signed(dy).min(self.height - 1);
                                let x = x.saturating_add_signed(dx).min(self.width - 1);
                                previous.data[y * self.width + x]
                            };
                            inter = inter.min(samples().map(|p| (at(p) - moved(p)).abs()).sum());
                        }
                    }
                }
                intra_sum += intra as i64;
                inter_sum += inter as i64;
                count += size as i64;
            }
        }
        let average = |sum: i64| sum as f32 / count as f32;
        let (intra, inter) = (average(intra_sum), average(inter_sum));
        // In a new scene nearly no block is similar to one before.
        let is_new_scene = previous.is_none() || (inter > 0.7 * intra && inter > 24.0);
        Difficulty { inter, is_new_scene, detail: self.detail }
    }
}
