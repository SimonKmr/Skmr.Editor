//! Prediction from the samples around a block.

pub const VERTICAL: u8 = 0;
pub const HORIZONTAL: u8 = 1;
pub const DC: u8 = 2;
/// Only for blocks of 4x4 and 8x8
const DOWN_LEFT: u8 = 3;
const DOWN_RIGHT: u8 = 4;
const VERTICAL_RIGHT: u8 = 5;
const HORIZONTAL_DOWN: u8 = 6;
const VERTICAL_LEFT: u8 = 7;

/// Which samples around a block can be used
#[derive(Clone, Copy, Debug, Default)]
pub struct Around {
    pub left: bool,
    pub top: bool,
    pub top_left: bool,
    pub top_right: bool,
}

/// A block in a plane
pub struct Target<'a> {
    pub plane: &'a mut [u16],
    pub pos: usize,
    pub step: usize,
    /// Value in the middle of the range
    pub gray: u16,
}

impl Target<'_> {
    #[inline(always)]
    fn above<const N: usize>(&self) -> [u16; N] {
        let start = self.pos - self.step;
        self.plane[start..start + N].try_into().unwrap()
    }

    #[inline(always)]
    fn left<const N: usize>(&self) -> [u16; N] {
        std::array::from_fn(|y| self.plane[self.pos + y * self.step - 1])
    }

    fn corner(&self) -> u16 {
        self.plane[self.pos - self.step - 1]
    }

    #[inline(always)]
    fn fill<const N: usize>(&mut self, line: impl Fn(usize) -> [u16; N]) {
        for y in 0..N {
            self.plane[self.pos + y * self.step..][..N].copy_from_slice(&line(y));
        }
    }
}

#[inline(always)]
fn sum(samples: &[u16]) -> u32 {
    samples.iter().map(|&sample| sample as u32).sum()
}

/// Smooths three samples.
#[inline(always)]
fn smooth(a: u16, b: u16, c: u16) -> u16 {
    ((a as u32 + 2 * b as u32 + c as u32 + 2) >> 2) as u16
}

#[inline(always)]
fn middle(a: u16, b: u16) -> u16 {
    ((a as u32 + b as u32 + 1) >> 1) as u16
}

/// Returns false if a sample is needed that does not exist, then the data is damaged.
fn is_possible(mode: u8, around: Around) -> bool {
    match mode {
        VERTICAL | DOWN_LEFT | VERTICAL_LEFT => around.top,
        DC => true,
        DOWN_RIGHT | VERTICAL_RIGHT | HORIZONTAL_DOWN => around.left && around.top && around.top_left,
        _ => around.left,
    }
}

#[must_use]
pub fn predict_4x4(target: &mut Target, mode: u8, around: Around) -> bool {
    if !is_possible(mode, around) {
        return false;
    }
    // From the lowest sample to the left over the corner to the last one above
    let mut edge = [0; 13];
    if around.left {
        let left = target.left::<4>();
        for y in 0..4 {
            edge[3 - y] = left[y];
        }
    }
    if around.top_left {
        edge[4] = target.corner();
    }
    if around.top {
        if around.top_right {
            edge[5..].copy_from_slice(&target.above::<8>());
        } else {
            edge[5..9].copy_from_slice(&target.above::<4>());
            let last = edge[8];
            edge[9..].fill(last);
        }
    }
    predict::<4, 13>(target, mode, &edge, around);
    true
}

/// Here the samples around the block are smoothed before.
#[must_use]
pub fn predict_8x8(target: &mut Target, mode: u8, around: Around) -> bool {
    if !is_possible(mode, around) {
        return false;
    }
    let mut raw = [0; 25];
    if around.left {
        let left = target.left::<8>();
        for y in 0..8 {
            raw[7 - y] = left[y];
        }
    }
    if around.top_left {
        raw[8] = target.corner();
    }
    if around.top {
        if around.top_right {
            raw[9..].copy_from_slice(&target.above::<16>());
        } else {
            raw[9..17].copy_from_slice(&target.above::<8>());
            let last = raw[16];
            raw[17..].fill(last);
        }
    }
    let mut edge = [0; 25];
    for i in 1..24 {
        edge[i] = smooth(raw[i - 1], raw[i], raw[i + 1]);
    }
    edge[0] = smooth(raw[1], raw[0], raw[0]);
    edge[24] = smooth(raw[23], raw[24], raw[24]);
    if !around.top_left {
        edge[7] = smooth(raw[6], raw[7], raw[7]);
        edge[9] = smooth(raw[9], raw[9], raw[10]);
    } else if !around.top {
        edge[8] = smooth(raw[7], raw[8], raw[8]);
    } else if !around.left {
        edge[8] = smooth(raw[8], raw[8], raw[9]);
    }
    predict::<8, 25>(target, mode, &edge, around);
    true
}

/// `edge` contains N samples to the left, the corner and 2 * N samples above.
#[inline(always)]
fn predict<const N: usize, const E: usize>(target: &mut Target<'_>, mode: u8, edge: &[u16; E], around: Around) {
    // The largest index is the last sample above. With the corner as 0 the ones to the left are negative.
    let at = |i: isize| edge[(N as isize + i) as usize];
    let smooth_at = |i: isize| smooth(at(i - 1), at(i), at(i + 1));
    let (n, last) = (N as isize, 2 * N as isize);
    match mode {
        VERTICAL => target.fill::<N>(|_| edge[N + 1..=2 * N].try_into().unwrap()),
        HORIZONTAL => target.fill::<N>(|y| [edge[N - 1 - y]; N]),
        DC => {
            let (left, above) = (sum(&edge[..N]), sum(&edge[N + 1..=2 * N]));
            let size = N as u32;
            let value = match (around.left, around.top) {
                (true, true) => (left + above + size) / (2 * size),
                (true, false) => (left + size / 2) / size,
                (false, true) => (above + size / 2) / size,
                _ => target.gray as u32,
            };
            target.fill::<N>(|_| [value as u16; N]);
        }
        DOWN_LEFT => {
            let line: [u16; 16] = std::array::from_fn(|i| match i as isize + 2 {
                i if i < last => smooth_at(i),
                i if i == last => smooth(at(last - 1), at(last), at(last)),
                _ => 0,
            });
            target.fill::<N>(|y| line[y..y + N].try_into().unwrap());
        }
        DOWN_RIGHT => {
            let line: [u16; 16] = std::array::from_fn(|i| if (i as isize) < last - 1 { smooth_at(i as isize - n + 1) } else { 0 });
            target.fill::<N>(|y| line[N - 1 - y..2 * N - 1 - y].try_into().unwrap());
        }
        VERTICAL_RIGHT => target.fill::<N>(|y| {
            let y = y as isize;
            std::array::from_fn(|x| {
                let x = x as isize;
                match 2 * x - y {
                    z if z >= 0 && z & 1 == 0 => middle(at(x - (y >> 1)), at(x - (y >> 1) + 1)),
                    z if z >= -1 => smooth_at(x - (y >> 1)),
                    _ => smooth_at(2 * x - y + 1),
                }
            })
        }),
        HORIZONTAL_DOWN => target.fill::<N>(|y| {
            let y = y as isize;
            std::array::from_fn(|x| {
                let x = x as isize;
                match 2 * y - x {
                    z if z >= 0 && z & 1 == 0 => middle(at(-(y - (x >> 1))), at(-(y - (x >> 1)) - 1)),
                    z if z >= -1 => smooth_at(-(y - (x >> 1))),
                    _ => smooth_at(x - 2 * y - 1),
                }
            })
        }),
        VERTICAL_LEFT => target.fill::<N>(|y| {
            let y = y as isize;
            std::array::from_fn(|x| {
                let i = x as isize + (y >> 1) + 1;
                if y & 1 == 0 { middle(at(i), at(i + 1)) } else { smooth_at(i + 1) }
            })
        }),
        // Horizontal up
        _ => target.fill::<N>(|y| {
            let y = y as isize;
            std::array::from_fn(|x| {
                let z = x as isize + 2 * y;
                let i = -(y + (x as isize >> 1)) - 1;
                match z {
                    z if z > 2 * n - 3 => at(-n),
                    z if z == 2 * n - 3 => smooth(at(-n + 1), at(-n), at(-n)),
                    z if z & 1 == 0 => middle(at(i), at(i - 1)),
                    _ => smooth_at(i - 1),
                }
            })
        }),
    }
}

/// Modes for 16x16 are different from the ones for smaller blocks: vertical, horizontal, DC and plane.
#[must_use]
pub fn predict_16x16(target: &mut Target, mode: u8, around: Around) -> bool {
    match mode {
        VERTICAL if around.top => {
            let above = target.above::<16>();
            target.fill(|_| above);
        }
        HORIZONTAL if around.left => {
            let left = target.left::<16>();
            target.fill(|y| [left[y]; 16]);
        }
        DC => {
            let mut total = 0;
            if around.top {
                total += sum(&target.above::<16>());
            }
            if around.left {
                total += sum(&target.left::<16>());
            }
            let value = match (around.left, around.top) {
                (true, true) => (total + 16) >> 5,
                (false, false) => target.gray as u32,
                _ => (total + 8) >> 4,
            };
            target.fill(|_| [value as u16; 16]);
        }
        3 if around.left && around.top && around.top_left => plane::<16, 16>(target, 5, 6, 5, 6),
        _ => return false,
    }
    true
}

/// The sums are multiplied by `factor` and divided by 2 to the power of `shift`.
fn plane<const W: usize, const H: usize>(target: &mut Target, factor_x: i32, shift_x: u32, factor_y: i32, shift_y: u32) {
    let above = target.above::<W>();
    let left = target.left::<H>();
    let corner = target.corner() as i32;
    let at = |line: &[u16], i: isize| if i < 0 { corner } else { line[i as usize] as i32 };
    let slope = |line: &[u16]| {
        let half = line.len() as isize / 2;
        (0..half).map(|i| (i as i32 + 1) * (at(line, half + i) - at(line, half - 2 - i))).sum::<i32>()
    };
    let b = (factor_x * slope(&above) + (1 << (shift_x - 1))) >> shift_x;
    let c = (factor_y * slope(&left) + (1 << (shift_y - 1))) >> shift_y;
    let a = 16 * (left[H - 1] as i32 + above[W - 1] as i32);
    let max = target.gray as i32 * 2 - 1;
    for y in 0..H {
        let start = a + c * (y as i32 + 1 - H as i32 / 2) + b * (1 - W as i32 / 2) + 16;
        for (x, out) in target.plane[target.pos + y * target.step..][..W].iter_mut().enumerate() {
            *out = ((start + b * x as i32) >> 5).clamp(0, max) as u16;
        }
    }
}

/// Predicts 8x8 or 8x16 samples of chroma. The modes are DC, horizontal, vertical and plane. `left` says for every 4 lines whether
/// the samples to the left can be used.
#[must_use]
pub fn predict_chroma<const H: usize>(target: &mut Target, mode: u8, around: Around, left: [bool; 4]) -> bool {
    match mode {
        0 => {
            for block in 0..H / 2 {
                let (x, y) = (block % 2 * 4, block / 2 * 4);
                let start = target.pos + y * target.step + x;
                let has_left = left[y / 4];
                let above = |target: &Target| sum(&target.plane[target.pos + x - target.step..][..4]);
                let side = |target: &Target| (0..4).map(|i| target.plane[target.pos + (y + i) * target.step - 1] as u32).sum::<u32>();
                let is_left_first = x == 0 && y > 0;
                let is_top_first = x > 0 && y == 0;
                let value = match (has_left, around.top) {
                    (true, true) if !is_left_first && !is_top_first => (above(target) + side(target) + 4) >> 3,
                    (true, is_top) if !(is_top && is_top_first) => (side(target) + 2) >> 2,
                    (_, true) => (above(target) + 2) >> 2,
                    _ => target.gray as u32,
                };
                for line in 0..4 {
                    target.plane[start + line * target.step..][..4].fill(value as u16);
                }
            }
        }
        1 if around.left => {
            for y in 0..H {
                let start = target.pos + y * target.step;
                let value = target.plane[start - 1];
                target.plane[start..start + 8].fill(value);
            }
        }
        2 if around.top => {
            let above = target.above::<8>();
            for y in 0..H {
                target.plane[target.pos + y * target.step..][..8].copy_from_slice(&above);
            }
        }
        3 if around.left && around.top && around.top_left => {
            if H == 8 {
                plane::<8, H>(target, 34, 6, 34, 6);
            } else {
                plane::<8, H>(target, 34, 6, 5, 6);
            }
        }
        _ => return false,
    }
    true
}
