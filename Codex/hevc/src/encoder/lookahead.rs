//! A rough look at pictures with half of the size, to find changes of the scene and to guess how difficult a picture is.

use super::decide::Original;
use super::metrics::{sad, satd, Source};

/// Size of the blocks, which are twice as large in the real picture
const SIZE: usize = 8;

/// Luma with half of the width and height
pub struct Small {
    pub width: usize,
    pub height: usize,
    data: Vec<u16>,
}

/// Rough costs of all blocks
#[derive(Clone, Copy, Debug, Default)]
pub struct Costs {
    /// If the picture is predicted from itself
    pub intra: f64,
    /// If the picture before can be used too
    pub inter: f64,
}

impl Costs {
    /// How much the picture before does not help, from 0 to 1
    pub fn novelty(&self) -> f64 {
        if self.intra > 0.0 { self.inter / self.intra } else { 0.0 }
    }

    /// Whether the picture has nothing to do with the one before. With a lot of noise or motion this is normal, therefore the
    /// costs of the picture before are compared too.
    pub fn is_new_scene(&self, before: &Costs) -> bool {
        let old = if before.inter < before.intra { before.novelty() } else { 1.0 };
        self.novelty() > 0.6 && self.novelty() > 1.3 * old
    }
}

impl Small {
    pub fn new(original: &Original) -> Self {
        let (width, height) = (original.width / 2, original.height / 2);
        let mut data = Vec::with_capacity(width * height);
        for lines in original.planes[0].chunks_exact(2 * original.width) {
            let (upper, lower) = lines.split_at(original.width);
            let pairs = upper.chunks_exact(2).zip(lower.chunks_exact(2));
            data.extend(pairs.map(|(a, b)| (a[0] + a[1] + b[0] + b[1] + 2) >> 2));
        }
        Small { width, height, data }
    }

    fn at(&self, x: usize, y: usize) -> Source<'_> {
        Source::new(&self.data[y * self.width + x..], self.width)
    }

    pub fn compare(&self, before: Option<&Small>) -> Costs {
        let mut costs = Costs::default();
        // Vectors of the row above
        let mut vectors = vec![(0isize, 0isize); self.width / SIZE + 1];
        for y in (0..self.height - self.height % SIZE).step_by(SIZE) {
            let mut left = (0, 0);
            for x in (0..self.width - self.width % SIZE).step_by(SIZE) {
                let intra = self.intra(x, y) as f64;
                let mut inter = intra;
                if let Some(before) = before {
                    let starts = [(0, 0), left, vectors[x / SIZE], vectors[x / SIZE + 1]];
                    let (cost, vector) = self.inter(before, x, y, starts);
                    inter = inter.min(cost as f64);
                    left = vector;
                    vectors[x / SIZE] = vector;
                }
                costs.intra += intra;
                costs.inter += inter;
            }
        }
        costs
    }

    fn intra(&self, x: usize, y: usize) -> u32 {
        let own = self.at(x, y);
        if x == 0 || y == 0 {
            let mean = (0..SIZE).flat_map(|line| &own.data[line * own.stride..][..SIZE]).map(|&value| value as u32).sum::<u32>() / 64;
            return satd(own, Source::new(&[mean as u16; 64], SIZE), SIZE, SIZE);
        }
        let above = &self.at(x, y - 1).data[..SIZE];
        let left: [u16; SIZE] = std::array::from_fn(|line| self.at(x - 1, y + line).data[0]);
        let mean = (above.iter().chain(&left).map(|&value| value as u32).sum::<u32>() / 16) as u16;
        let mut blocks = [[mean; 64]; 3];
        for i in 0..64 {
            blocks[1][i] = above[i % 8];
            blocks[2][i] = left[i / 8];
        }
        blocks.iter().map(|block| satd(own, Source::new(block, SIZE), SIZE, SIZE)).min().unwrap_or(0)
    }

    fn inter(&self, before: &Small, x: usize, y: usize, starts: [(isize, isize); 4]) -> (u32, (isize, isize)) {
        let own = self.at(x, y);
        let limit = |value: isize, start: usize, length: usize| value.clamp(-(start as isize), (length - SIZE - start) as isize);
        let at = |(dx, dy): (isize, isize)| before.at((x as isize + dx) as usize, (y as isize + dy) as usize);
        let clamp = |(dx, dy): (isize, isize)| (limit(dx, x, self.width), limit(dy, y, self.height));
        let mut best = (u32::MAX, (0, 0));
        for start in starts.map(clamp) {
            let cost = sad(own, at(start), SIZE, SIZE);
            if cost < best.0 {
                best = (cost, start);
            }
        }
        for step in [4, 2, 1, 1, 1, 1] {
            let (_, (dx, dy)) = best;
            for next in [(dx - step, dy), (dx + step, dy), (dx, dy - step), (dx, dy + step)].map(clamp) {
                let cost = sad(own, at(next), SIZE, SIZE);
                if cost < best.0 {
                    best = (cost, next);
                }
            }
        }
        (satd(own, at(best.1), SIZE, SIZE), best.1)
    }
}
