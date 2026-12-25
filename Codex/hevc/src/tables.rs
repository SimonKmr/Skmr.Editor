//! Orders in which the coefficients are stored.

/// Position (x, y) for every index
type Scan<const N: usize> = [(u8, u8); N];

const fn diagonal<const N: usize>(size: i32) -> Scan<N> {
    let mut out = [(0, 0); N];
    let (mut x, mut y, mut i) = (0i32, 0i32, 0);
    while i < N {
        while y >= 0 {
            if x < size && y < size {
                out[i] = (x as u8, y as u8);
                i += 1;
            }
            y -= 1;
            x += 1;
        }
        y = x;
        x = 0;
    }
    out
}

const fn horizontal<const N: usize>(size: usize) -> Scan<N> {
    let mut out = [(0, 0); N];
    let mut i = 0;
    while i < N {
        out[i] = ((i % size) as u8, (i / size) as u8);
        i += 1;
    }
    out
}

const fn vertical<const N: usize>(size: usize) -> Scan<N> {
    let mut out = [(0, 0); N];
    let mut i = 0;
    while i < N {
        out[i] = ((i / size) as u8, (i % size) as u8);
        i += 1;
    }
    out
}

pub static DIAGONAL_2: Scan<4> = diagonal(2);
pub const DIAGONAL_4: Scan<16> = diagonal(4);
pub static DIAGONAL_8: Scan<64> = diagonal(8);
static HORIZONTAL_2: Scan<4> = horizontal(2);
pub const HORIZONTAL_4: Scan<16> = horizontal(4);
static VERTICAL_2: Scan<4> = vertical(2);
pub const VERTICAL_4: Scan<16> = vertical(4);
static SINGLE: Scan<1> = [(0, 0)];

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum Order {
    Diagonal,
    Horizontal,
    Vertical,
}

/// Order of the coefficients in a group of 4x4
pub fn positions(order: Order) -> &'static Scan<16> {
    match order {
        Order::Diagonal => &DIAGONAL_4,
        Order::Horizontal => &HORIZONTAL_4,
        Order::Vertical => &VERTICAL_4,
    }
}

/// Order of the groups of 4x4 in a block
pub fn groups(order: Order, log2: usize) -> &'static [(u8, u8)] {
    match (log2, order) {
        (2, _) => &SINGLE,
        (3, Order::Diagonal) => &DIAGONAL_2,
        (3, Order::Horizontal) => &HORIZONTAL_2,
        (3, Order::Vertical) => &VERTICAL_2,
        (4, _) => &DIAGONAL_4,
        _ => &DIAGONAL_8,
    }
}

/// Decoding order of the units of 4x4 in a CTU of 64x64, by `y * 16 + x`
pub static Z_ORDER: [u8; 256] = {
    let mut out = [0; 256];
    let mut i = 0;
    while i < 256 {
        let mut bit = 0;
        while bit < 4 {
            out[i] |= ((i >> bit & 1) << (2 * bit)) as u8 | ((i >> (bit + 4) & 1) << (2 * bit + 1)) as u8;
            bit += 1;
        }
        i += 1;
    }
    out
};

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn diagonal_goes_up() {
        assert_eq!(DIAGONAL_4[..6], [(0, 0), (0, 1), (1, 0), (0, 2), (1, 1), (2, 0)]);
        assert_eq!(DIAGONAL_4[15], (3, 3));
        assert_eq!(DIAGONAL_8[63], (7, 7));
    }

    #[test]
    fn z_order() {
        assert_eq!([Z_ORDER[1], Z_ORDER[16], Z_ORDER[17], Z_ORDER[2], Z_ORDER[255]], [1, 2, 3, 4, 255]);
    }
}
