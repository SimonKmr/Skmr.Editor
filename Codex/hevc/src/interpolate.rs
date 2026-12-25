//! Filters for positions between the samples, and the way from their result back to samples.

/// Distance of the lines in the results
pub const LINE: usize = 64;
type Part = [i16; 64 * LINE];

static LUMA: [[i16; 8]; 4] = [[0, 0, 0, 64, 0, 0, 0, 0], [-1, 4, -10, 58, 17, -5, 1, 0], [-1, 4, -11, 40, 40, -11, 4, -1], [0, 1, -5, 17, 58, -10, 4, -1]];
static CHROMA: [[i16; 4]; 8] = [
    [0, 64, 0, 0],
    [-2, 58, 10, -2],
    [-4, 54, 16, -2],
    [-6, 46, 28, -4],
    [-4, 36, 36, -4],
    [-4, 28, 46, -6],
    [-2, 16, 54, -4],
    [-2, 10, 58, -2],
];

/// `source` begins with the first sample that the filters need, 3 to the left if there is a horizontal part, and 3 above if there is a vertical one.
#[allow(clippy::too_many_arguments)]
pub fn luma(source: &[u16], stride: usize, out: &mut Part, w: usize, h: usize, x: usize, y: usize, bit_depth: u32) {
    filter(source, stride, out, w, h, (x != 0).then(|| &LUMA[x]), (y != 0).then(|| &LUMA[y]), bit_depth);
}

/// The same with parts of 1/8 and one sample before.
#[allow(clippy::too_many_arguments)]
pub fn chroma(source: &[u16], stride: usize, out: &mut Part, w: usize, h: usize, x: usize, y: usize, bit_depth: u32) {
    filter(source, stride, out, w, h, (x != 0).then(|| &CHROMA[x]), (y != 0).then(|| &CHROMA[y]), bit_depth);
}

#[allow(clippy::too_many_arguments)]
fn filter<const N: usize>(source: &[u16], stride: usize, out: &mut Part, w: usize, h: usize, x: Option<&[i16; N]>, y: Option<&[i16; N]>, bit_depth: u32) {
    let shift = bit_depth - 8;
    match (x, y) {
        (None, None) => {
            for (out, line) in out.chunks_exact_mut(LINE).zip(source.chunks(stride)).take(h) {
                for (out, &sample) in out[..w].iter_mut().zip(line) {
                    *out = (sample << (14 - bit_depth)) as i16;
                }
            }
        }
        (Some(x), None) => {
            for (out, line) in out.chunks_exact_mut(LINE).zip(source.chunks(stride)).take(h) {
                horizontal(line, &mut out[..w], x, shift);
            }
        }
        (None, Some(y)) => {
            for (i, out) in out.chunks_exact_mut(LINE).take(h).enumerate() {
                let lines: [&[u16]; N] = std::array::from_fn(|k| &source[(i + k) * stride..][..w]);
                vertical(lines, &mut out[..w], y, shift);
            }
        }
        (Some(x), Some(y)) => {
            let mut middle = [0i16; (64 + 7) * LINE];
            for (out, line) in middle.chunks_exact_mut(LINE).zip(source.chunks(stride)).take(h + N - 1) {
                horizontal(line, &mut out[..w], x, shift);
            }
            for (i, out) in out.chunks_exact_mut(LINE).take(h).enumerate() {
                let lines: [&[i16]; N] = std::array::from_fn(|k| &middle[(i + k) * LINE..][..w]);
                vertical(lines, &mut out[..w], y, 6);
            }
        }
    }
}

trait Sample: Copy {
    fn wide(self) -> i32;
}

impl Sample for u16 {
    #[inline(always)]
    fn wide(self) -> i32 {
        self as i32
    }
}

impl Sample for i16 {
    #[inline(always)]
    fn wide(self) -> i32 {
        self as i32
    }
}

fn horizontal<const N: usize>(line: &[u16], out: &mut [i16], factors: &[i16; N], shift: u32) {
    for (out, samples) in out.iter_mut().zip(line.windows(N)) {
        let sum: i32 = (0..N).map(|k| factors[k] as i32 * samples[k] as i32).sum();
        *out = (sum >> shift) as i16;
    }
}

fn vertical<T: Sample, const N: usize>(lines: [&[T]; N], out: &mut [i16], factors: &[i16; N], shift: u32) {
    let w = out.len();
    let lines = lines.map(|line| &line[..w]);
    for (x, out) in out.iter_mut().enumerate() {
        let sum: i32 = (0..N).map(|k| factors[k] as i32 * lines[k][x].wide()).sum();
        *out = (sum >> shift) as i16;
    }
}

/// Rounds a prediction to samples.
pub fn store(out: &mut [u16], stride: usize, part: &Part, w: usize, h: usize, bit_depth: u32) {
    let shift = 14 - bit_depth;
    let (round, max) = (1 << shift >> 1, (1 << bit_depth) - 1);
    for (out, part) in out.chunks_mut(stride).zip(part.chunks_exact(LINE)).take(h) {
        for (out, &value) in out[..w].iter_mut().zip(part) {
            *out = ((value as i32 + round) >> shift).clamp(0, max) as u16;
        }
    }
}

pub fn average(out: &mut [u16], stride: usize, first: &Part, second: &Part, w: usize, h: usize, bit_depth: u32) {
    let shift = 15 - bit_depth;
    let (round, max) = (1 << (shift - 1), (1 << bit_depth) - 1);
    let parts = first.chunks_exact(LINE).zip(second.chunks_exact(LINE));
    for (out, (first, second)) in out.chunks_mut(stride).zip(parts).take(h) {
        for (out, (&a, &b)) in out[..w].iter_mut().zip(first.iter().zip(second)) {
            *out = ((a as i32 + b as i32 + round) >> shift).clamp(0, max) as u16;
        }
    }
}

/// A weight is a pair of factor and offset.
#[allow(clippy::too_many_arguments)]
pub fn weighted(out: &mut [u16], stride: usize, part: &Part, w: usize, h: usize, bit_depth: u32, denom: u32, weight: (i32, i32)) {
    let shift = denom + 14 - bit_depth;
    let (round, max) = (1 << shift >> 1, (1 << bit_depth) - 1);
    for (out, part) in out.chunks_mut(stride).zip(part.chunks_exact(LINE)).take(h) {
        for (out, &value) in out[..w].iter_mut().zip(part) {
            *out = (((value as i32 * weight.0 + round) >> shift) + weight.1).clamp(0, max) as u16;
        }
    }
}

#[allow(clippy::too_many_arguments)]
pub fn weighted_average(
    out: &mut [u16],
    stride: usize,
    first: &Part,
    second: &Part,
    w: usize,
    h: usize,
    bit_depth: u32,
    denom: u32,
    a: (i32, i32),
    b: (i32, i32),
) {
    let shift = denom + 14 - bit_depth;
    let (round, max) = ((a.1 + b.1 + 1) << shift, (1 << bit_depth) - 1);
    let parts = first.chunks_exact(LINE).zip(second.chunks_exact(LINE));
    for (out, (first, second)) in out.chunks_mut(stride).zip(parts).take(h) {
        for (out, (&x, &y)) in out[..w].iter_mut().zip(first.iter().zip(second)) {
            *out = ((x as i32 * a.0 + y as i32 * b.0 + round) >> (shift + 1)).clamp(0, max) as u16;
        }
    }
}
