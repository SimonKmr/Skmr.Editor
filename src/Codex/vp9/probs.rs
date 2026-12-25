//! Probabilities of all syntax elements, and their changes in the compressed header (section 6.3).

use crate::boolreader::BoolReader;
use crate::header::{Header, SWITCHABLE};
use crate::prob_tables as default;

/// By size of the transform, color, inter prediction, band and context
pub type CoefProbs = [[[[[[u8; 3]; 6]; 6]; 2]; 2]; 4];

#[derive(Clone)]
pub struct Probs {
    pub tx_8: [[u8; 1]; 2],
    pub tx_16: [[u8; 2]; 2],
    pub tx_32: [[u8; 3]; 2],
    pub coef: CoefProbs,
    pub skip: [u8; 3],
    pub inter_mode: [[u8; 3]; 7],
    pub filter: [[u8; 2]; 4],
    pub is_inter: [u8; 4],
    pub is_compound: [u8; 5],
    pub single_reference: [[u8; 2]; 5],
    pub compound_reference: [u8; 5],
    pub y_mode: [[u8; 9]; 4],
    pub uv_mode: [[u8; 9]; 10],
    pub partition: [[u8; 3]; 16],
    pub mv_joint: [u8; 3],
    /// Rows, then columns
    pub mv: [MvProbs; 2],
}

#[derive(Clone)]
pub struct MvProbs {
    pub sign: u8,
    pub class: [u8; 10],
    pub class0_bit: u8,
    pub bits: [u8; 10],
    pub class0_fraction: [[u8; 3]; 2],
    pub fraction: [u8; 3],
    pub class0_eighth: u8,
    pub eighth: u8,
}

impl Default for Probs {
    fn default() -> Self {
        let mv = MvProbs {
            sign: 128,
            class: [224, 144, 192, 168, 192, 176, 192, 198, 198, 245],
            class0_bit: 216,
            bits: [136, 140, 148, 160, 176, 192, 224, 234, 234, 240],
            class0_fraction: [[128, 128, 64], [96, 112, 64]],
            fraction: [64, 96, 64],
            class0_eighth: 160,
            eighth: 128,
        };
        let mv_col =
            MvProbs { class: [216, 128, 176, 160, 176, 176, 192, 198, 198, 208], class0_bit: 208, ..mv.clone() };
        Probs {
            tx_8: [[100], [66]],
            tx_16: [[20, 152], [15, 101]],
            tx_32: [[3, 136, 37], [5, 52, 13]],
            coef: default::COEF,
            skip: [192, 128, 64],
            inter_mode: default::INTER_MODE,
            filter: [[235, 162], [36, 255], [34, 3], [149, 144]],
            is_inter: [9, 102, 187, 225],
            is_compound: [239, 183, 119, 96, 41],
            single_reference: [[33, 16], [77, 74], [142, 142], [172, 170], [238, 247]],
            compound_reference: [50, 126, 123, 221, 226],
            y_mode: default::Y_MODE,
            uv_mode: default::UV_MODE,
            partition: default::PARTITION,
            mv_joint: [32, 64, 96],
            mv: [mv, mv_col],
        }
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Default)]
pub enum TxMode {
    /// The largest size that is possible, but at most this one
    Largest(u8),
    #[default]
    Select,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Default)]
pub enum ReferenceMode {
    #[default]
    Single,
    Compound,
    Select,
}

/// Which references are used together
#[derive(Clone, Copy, Debug, Default)]
pub struct CompoundReferences {
    pub fixed: i8,
    pub variable: [i8; 2],
}

impl CompoundReferences {
    pub fn new(sign_bias: &[bool; 4]) -> Self {
        let (fixed, variable) = if sign_bias[1] == sign_bias[2] {
            (3, [1, 2])
        } else if sign_bias[1] == sign_bias[3] {
            (2, [1, 3])
        } else {
            (1, [2, 3])
        };
        CompoundReferences { fixed, variable }
    }
}

/// Changes `probs` and returns the other content of the compressed header.
pub fn read_compressed_header(r: &mut BoolReader, h: &Header, probs: &mut Probs) -> (TxMode, ReferenceMode) {
    let mut tx_mode = TxMode::Largest(0);
    if !h.is_lossless {
        let size = r.literal(2) as u8;
        tx_mode = if size == 3 && r.bit() { TxMode::Select } else { TxMode::Largest(size) };
    }
    if tx_mode == TxMode::Select {
        update_all(r, probs.tx_8.as_flattened_mut());
        update_all(r, probs.tx_16.as_flattened_mut());
        update_all(r, probs.tx_32.as_flattened_mut());
    }
    let max_tx = if let TxMode::Largest(size) = tx_mode { size as usize } else { 3 };
    for by_size in &mut probs.coef[..=max_tx] {
        if !r.bit() {
            continue;
        }
        for bands in by_size.as_flattened_mut() {
            update_all(r, bands[0][..3].as_flattened_mut());
            update_all(r, bands[1..].as_flattened_mut().as_flattened_mut());
        }
    }
    update_all(r, &mut probs.skip);
    if h.is_intra {
        return (tx_mode, ReferenceMode::Single);
    }
    update_all(r, probs.inter_mode.as_flattened_mut());
    if h.filter == SWITCHABLE {
        update_all(r, probs.filter.as_flattened_mut());
    }
    update_all(r, &mut probs.is_inter);
    let mut mode = ReferenceMode::Single;
    if h.sign_bias[2] != h.sign_bias[1] || h.sign_bias[3] != h.sign_bias[1] {
        mode = match r.bit() {
            false => ReferenceMode::Single,
            true if r.bit() => ReferenceMode::Select,
            true => ReferenceMode::Compound,
        };
    }
    if mode == ReferenceMode::Select {
        update_all(r, &mut probs.is_compound);
    }
    if mode != ReferenceMode::Compound {
        update_all(r, probs.single_reference.as_flattened_mut());
    }
    if mode != ReferenceMode::Single {
        update_all(r, &mut probs.compound_reference);
    }
    update_all(r, probs.y_mode.as_flattened_mut());
    update_all(r, probs.partition.as_flattened_mut());
    read_mv_probs(r, h.has_eighths, probs);
    (tx_mode, mode)
}

fn read_mv_probs(r: &mut BoolReader, has_eighths: bool, probs: &mut Probs) {
    replace_all(r, &mut probs.mv_joint);
    for mv in &mut probs.mv {
        replace_all(r, std::slice::from_mut(&mut mv.sign));
        replace_all(r, &mut mv.class);
        replace_all(r, std::slice::from_mut(&mut mv.class0_bit));
        replace_all(r, &mut mv.bits);
    }
    for mv in &mut probs.mv {
        replace_all(r, mv.class0_fraction.as_flattened_mut());
        replace_all(r, &mut mv.fraction);
    }
    if has_eighths {
        for mv in &mut probs.mv {
            replace_all(r, std::slice::from_mut(&mut mv.class0_eighth));
            replace_all(r, std::slice::from_mut(&mut mv.eighth));
        }
    }
}

fn replace_all(r: &mut BoolReader, probs: &mut [u8]) {
    for prob in probs {
        if r.read(252) {
            *prob = (r.literal(7) << 1 | 1) as u8;
        }
    }
}

fn update_all(r: &mut BoolReader, probs: &mut [u8]) {
    for prob in probs {
        if r.read(252) {
            *prob = changed(*prob, read_change(r));
        }
    }
}

pub fn read_change(r: &mut BoolReader) -> usize {
    let value = if !r.bit() {
        r.literal(4)
    } else if !r.bit() {
        r.literal(4) + 16
    } else if !r.bit() {
        r.literal(5) + 32
    } else {
        match r.literal(7) {
            value @ ..65 => value + 64,
            value => (value << 1) - 1 + r.bit() as u32,
        }
    };
    value as usize
}

/// The new value of a probability
pub fn changed(prob: u8, change: usize) -> u8 {
    let around = |value: i32, middle: i32| match value {
        _ if value > 2 * middle => value,
        _ if value & 1 == 1 => middle - ((value + 1) >> 1),
        _ => middle + (value >> 1),
    };
    let change = default::INV_MAP[change] as i32;
    let prob = prob as i32 - 1;
    let new = if prob << 1 <= 255 { 1 + around(change, prob) } else { 255 - around(change, 254 - prob) };
    new as u8
}
