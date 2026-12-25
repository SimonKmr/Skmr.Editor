//! Choice of the sample adaptive offsets for a CTU.

use super::cabac::{Estimate, BIT};
use super::decide::{Original, Prices};
use super::headers::CTB;
use super::syntax;
use crate::contexts::Contexts;
use crate::simd::wide;
use crate::slice::Header;
use crate::work::{Sao, Work};

/// Differences between the original and the coded samples of one group
#[derive(Clone, Copy, Default)]
struct Sum {
    count: i32,
    difference: i32,
}

impl Sum {
    /// Change of the squared error if the offset is added
    fn change(&self, offset: i32) -> f64 {
        (self.count as i64 * (offset * offset) as i64 - 2 * offset as i64 * self.difference as i64) as f64
    }

    /// The offset with the lowest costs in a range that contains 0, with its costs. A larger offset needs more bits.
    fn best(&self, min: i32, max: i32, bit: f64) -> (i32, f64) {
        if self.count == 0 {
            return (0, 0.0);
        }
        let mean = (self.difference as f32 / self.count as f32).round() as i32;
        let mut best = (0, 0.0);
        for size in 1..=mean.abs() {
            let offset = size * mean.signum();
            if offset < min || offset > max {
                break;
            }
            let cost = self.change(offset) + bit * size as f64;
            if cost < best.1 {
                best = (offset, cost);
            }
        }
        best
    }
}

#[derive(Clone, Copy, Default)]
struct Stats {
    /// By class and category, in the order of the offsets
    edges: [[Sum; 5]; 4],
    bands: [Sum; 32],
}

impl Stats {
    fn change(&self, sao: &Sao) -> f64 {
        match *sao {
            Sao::Off => 0.0,
            Sao::Band { first, offsets } => (0..4).map(|i| self.bands[(first as usize + i) & 31].change(offsets[i] as i32)).sum(),
            Sao::Edge { class, offsets } => {
                (0..4).map(|i| self.edges[class as usize][[0, 1, 3, 4][i]].change(offsets[i] as i32)).sum()
            }
        }
    }
}

wide! {
    /// Number and sum of the differences for the four kinds of edges in a line
    pub fn sum_edges(own: &[u16], before: &[u16], after: &[u16], differences: &[i16], sums: &mut [[i32; 2]; 4]) {
        let mut counts = [0i16; 4];
        let mut totals = [0i32; 4];
        for ((&own, &difference), (&before, &after)) in own.iter().zip(differences).zip(before.iter().zip(after)) {
            let compare = |other: u16| (own > other) as i16 - (own < other) as i16;
            let kind = compare(before) + compare(after);
            for (i, value) in [-2, -1, 1, 2].into_iter().enumerate() {
                let mask = -((kind == value) as i16);
                counts[i] -= mask;
                totals[i] += (difference & mask) as i32;
            }
        }
        for i in 0..4 {
            sums[i] = [counts[i] as i32, totals[i]];
        }
    }
}

/// Collects the differences of a component of a CTU.
fn collect(work: &Work, original: &Original, component: usize, x: usize, y: usize, bit_depth: u32) -> Stats {
    let shift = (component > 0) as usize;
    let (w, h) = (original.width >> shift, original.height >> shift);
    let size = CTB >> shift;
    let (left, top) = (x * size, y * size);
    let (right, bottom) = ((left + size).min(w), (top + size).min(h));
    let coded = &work.planes[component];
    let mut stats = Stats::default();
    let mut differences = [0i16; CTB];
    for y in top..bottom {
        let line = &coded[y * w..][..w];
        let source = &original.planes[component][y * w..][..w];
        for (i, x) in (left..right).enumerate() {
            differences[i] = source[x] as i16 - line[x] as i16;
            let band = &mut stats.bands[(line[x] >> (bit_depth - 5)) as usize & 31];
            band.count += 1;
            band.difference += differences[i] as i32;
        }
        for (class, (dx, dy)) in [(1, 0), (0, 1), (1, 1), (-1, 1)].into_iter().enumerate() {
            if dy == 1 && (y == 0 || y + 1 == h) {
                continue;
            }
            // Without the samples at the border of the picture
            let start = if dx != 0 { left.max(1) } else { left };
            let end = if dx != 0 { right.min(w - 1) } else { right };
            let distance = (dy * w as isize + dx) as usize;
            let base = y * w + start;
            let own = &coded[base..y * w + end];
            let before = &coded[base.wrapping_sub(distance)..][..own.len()];
            let after = &coded[base.wrapping_add(distance)..][..own.len()];
            let mut sums = [[0; 2]; 4];
            sum_edges(own, before, after, &differences[start - left..][..own.len()], &mut sums);
            for (i, sum) in sums.into_iter().enumerate() {
                let place = &mut stats.edges[class][[0, 1, 3, 4][i]];
                place.count += sum[0];
                place.difference += sum[1];
            }
        }
    }
    stats
}

/// Best offsets of one kind for the components of a group, which is luma or both of chroma
fn edge(stats: &[Stats], class: usize, max: i32, bit: f64) -> (f64, [Sao; 2]) {
    let mut out = [Sao::Off; 2];
    // The kind and the class
    let mut cost = 3.0 * bit;
    for (stats, out) in stats.iter().zip(&mut out) {
        let mut offsets = [0; 4];
        for i in 0..4 {
            let sum = &stats.edges[class][[0, 1, 3, 4][i]];
            // The offsets make the picture only smoother.
            let (offset, change) = if i < 2 { sum.best(0, max, bit) } else { sum.best(-max, 0, bit) };
            offsets[i] = offset as i16;
            cost += change + bit;
        }
        *out = Sao::Edge { class: class as u8, offsets };
    }
    (cost, out)
}

fn band(stats: &[Stats], max: i32, bit: f64) -> (f64, [Sao; 2]) {
    let mut out = [Sao::Off; 2];
    let mut cost = bit;
    for (stats, out) in stats.iter().zip(&mut out) {
        let bests: [(i32, f64); 32] = std::array::from_fn(|i| stats.bands[i].best(-max, max, 1.25 * bit));
        let sum = |first: usize| (0..4).map(|i| bests[(first + i) & 31].1).sum::<f64>();
        let (first, change) = (0..32).map(|first| (first, sum(first))).min_by(|a, b| a.1.total_cmp(&b.1)).unwrap_or((0, 0.0));
        cost += change + 9.0 * bit;
        *out = Sao::Band { first: first as u8, offsets: std::array::from_fn(|i| bests[(first + i) & 31].0 as i16) };
    }
    (cost, out)
}

/// What is needed to choose the parameters of the CTUs of a picture
pub struct Chooser<'a> {
    pub work: &'a Work,
    pub original: &'a Original,
    pub header: &'a Header,
    pub contexts: &'a Contexts,
    pub bit_depth: u32,
}

impl Chooser<'_> {
    pub fn choose(&self, x: usize, y: usize, prices: &Prices, left: Option<&[Sao; 3]>, above: Option<&[Sao; 3]>) -> [Sao; 3] {
        let stats: [Stats; 3] = std::array::from_fn(|i| collect(self.work, self.original, i, x, y, self.bit_depth));
        let max = (1 << (self.bit_depth - 5)) - 1;
        let bit = prices.bit * BIT as f64;
        let mut out = [Sao::Off; 3];
        for (group, weight) in [(0..1, 1.0), (1..3, prices.chroma_weight)] {
            let stats = &stats[group.clone()];
            let bit = bit / weight;
            let options = (0..4).map(|class| edge(stats, class, max, bit)).chain([band(stats, max, bit)]);
            let best = options.min_by(|a, b| a.0.total_cmp(&b.0));
            if let Some((cost, best)) = best {
                if cost < 0.0 {
                    out[group.clone()].copy_from_slice(&best[..group.len()]);
                }
            }
        }
        let cost = |sao: &[Sao; 3]| {
            let mut estimate = Estimate::new(self.contexts);
            syntax::sao(&mut estimate, self.header, self.bit_depth, sao, left, above);
            let weights = [1.0, prices.chroma_weight, prices.chroma_weight];
            (0..3).map(|i| stats[i].change(&sao[i]) * weights[i]).sum::<f64>() + estimate.bits as f64 * prices.bit
        };
        let mut best = (cost(&out), out);
        for option in [Some(&[Sao::Off; 3]), left, above].into_iter().flatten() {
            let cost = cost(option);
            if cost < best.0 {
                best = (cost, *option);
            }
        }
        best.1
    }
}
