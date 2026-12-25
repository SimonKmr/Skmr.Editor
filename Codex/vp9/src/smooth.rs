//! The filters for the edges of blocks, section 8.8.5 of the specification.

/// Up to how many samples a filter can change
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Size {
    Four,
    Eight,
    Sixteen,
}

impl Size {
    /// Number of samples on each side which are needed
    pub fn reach(self) -> usize {
        if self == Size::Sixteen {
            8
        } else {
            4
        }
    }
}

/// Differences between samples up to which an edge is filtered
#[derive(Clone, Copy)]
pub struct Limits {
    inner: i32,
    edge: i32,
    /// From this difference on only the samples directly at the edge are changed.
    variance: i32,
    flat: i32,
}

impl Limits {
    pub fn new(level: i32, sharpness: i32, bit_depth: u8) -> Self {
        let shift = match sharpness {
            0 => 0,
            1..=4 => 1,
            _ => 2,
        };
        let max = if sharpness > 0 { 9 - sharpness } else { 63 };
        let inner = (level >> shift).min(max).max(1);
        let scale = bit_depth - 8;
        Limits {
            inner: inner << scale,
            edge: (2 * (level + 2) + inner) << scale,
            variance: (level >> 4) << scale,
            flat: 1 << scale,
        }
    }
}

/// Filters 8 lines in parallel, the edge is between `s[7]` and `s[8]`. Returns if something was changed.
pub fn smooth(s: &mut [[u16; 8]; 16], size: Size, limits: &Limits, max: i32) -> bool {
    let mut has_changed = false;
    for i in 0..8 {
        let line = s.map(|samples| samples[i] as i32);
        let difference = |a: usize, b: usize| (line[a] - line[b]).abs();
        let is_smooth = [(4, 5), (5, 6), (6, 7), (9, 8), (10, 9), (11, 10)];
        if is_smooth.iter().any(|&(a, b)| difference(a, b) > limits.inner)
            || difference(7, 8) * 2 + difference(6, 9) / 2 > limits.edge
        {
            continue;
        }
        has_changed = true;
        let is_flat = |range: std::ops::Range<usize>| {
            range.clone().all(|k| difference(7 - k, 7) <= limits.flat && difference(8 + k, 8) <= limits.flat)
        };
        if size == Size::Four || !is_flat(1..4) {
            narrow(s, i, limits, max);
        } else if size == Size::Eight || !is_flat(4..8) {
            wide::<3>(s, i, &line);
        } else {
            wide::<7>(s, i, &line);
        }
    }
    has_changed
}

fn narrow(s: &mut [[u16; 8]; 16], i: usize, limits: &Limits, max: i32) {
    let middle = (max + 1) / 2;
    let clamp = |value: i32| value.clamp(-middle, middle - 1);
    let [p1, p0, q0, q1] = [6, 7, 8, 9].map(|k| s[k][i] as i32 - middle);
    let has_variance = (p1 - p0).abs() > limits.variance || (q1 - q0).abs() > limits.variance;
    let base = clamp((if has_variance { clamp(p1 - q1) } else { 0 }) + 3 * (q0 - p0));
    let change_q = clamp(base + 4) >> 3;
    let change_p = clamp(base + 3) >> 3;
    s[8][i] = (clamp(q0 - change_q) + middle) as u16;
    s[7][i] = (clamp(p0 + change_p) + middle) as u16;
    if !has_variance {
        let change = (change_q + 1) >> 1;
        s[9][i] = (clamp(q1 - change) + middle) as u16;
        s[6][i] = (clamp(p1 + change) + middle) as u16;
    }
}

/// Average of `2 * N + 1` samples around each one, which counts twice. The last sample on each side is repeated.
fn wide<const N: usize>(s: &mut [[u16; 8]; 16], i: usize, line: &[i32; 16]) {
    let (first, last) = (7 - N, 8 + N);
    for k in first + 1..last {
        let sum: i32 = (0..=2 * N).map(|j| line[(k + j).saturating_sub(N).clamp(first, last)]).sum();
        let size = 2 * N as i32 + 2;
        s[k][i] = ((sum + line[k] + size / 2) / size) as u16;
    }
}
