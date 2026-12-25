//! Order in which coefficients are stored.

use crate::scan_tables as tables;
use std::sync::LazyLock;

/// Horizontal and vertical transforms, by the mode of intra prediction
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum TxType {
    /// DCT in both directions
    Dct = 0,
    /// ADST for the columns
    AdstDct = 1,
    /// ADST for the rows
    DctAdst = 2,
    Adst = 3,
}

impl TxType {
    pub fn of_mode(mode: u8) -> Self {
        use crate::block::*;
        match mode {
            V | D117 | D63 => TxType::AdstDct,
            H | D153 | D207 => TxType::DctAdst,
            D135 | TM => TxType::Adst,
            _ => TxType::Dct,
        }
    }
}

#[derive(Clone, Copy)]
pub struct ScanStep {
    /// The coefficients are stored by columns, not by rows.
    pub position: u16,
    /// Positions that were read before and select the probabilities
    pub neighbors: [u16; 2],
    pub band: u8,
}

type Scan = Box<[ScanStep]>;

static SCANS: LazyLock<[[Scan; 3]; 4]> = LazyLock::new(|| {
    let small = |tables: [&[u16]; 3], size| {
        [TxType::Dct, TxType::AdstDct, TxType::DctAdst].map(|kind| build(tables[kind as usize], size, kind))
    };
    [
        small([&tables::DEFAULT_4X4, &tables::ROW_4X4, &tables::COL_4X4], 4),
        small([&tables::DEFAULT_8X8, &tables::ROW_8X8, &tables::COL_8X8], 8),
        small([&tables::DEFAULT_16X16, &tables::ROW_16X16, &tables::COL_16X16], 16),
        small([&tables::DEFAULT_32X32; 3].map(|table| &table[..]), 32),
    ]
});

/// `tx` is the logarithm of the width in units of 4 samples.
pub fn scan(tx: usize, kind: TxType) -> &'static [ScanStep] {
    &SCANS[tx][if kind == TxType::Adst { 0 } else { kind as usize }]
}

fn build(positions: &[u16], size: u16, kind: TxType) -> Scan {
    let band = |i: usize| match i {
        0 => 0,
        1..=2 => 1,
        3..=5 => 2,
        6..=9 => 3,
        10..=12 => 4,
        13..=20 if size > 4 => 4,
        _ => 5,
    };
    let step = |(i, &position): (usize, &u16)| {
        let (above, left) = (position.wrapping_sub(size), position.wrapping_sub(1));
        let neighbors = match (position / size > 0, position % size > 0) {
            (true, true) => match kind {
                TxType::DctAdst => [above, above],
                TxType::AdstDct => [left, left],
                _ => [above, left],
            },
            (true, false) => [above, above],
            (false, true) => [left, left],
            (false, false) => [0, 0],
        };
        let by_columns = |position: u16| position % size * size + position / size;
        ScanStep { position: by_columns(position), neighbors: neighbors.map(by_columns), band: band(i) }
    };
    positions.iter().enumerate().map(step).collect()
}
