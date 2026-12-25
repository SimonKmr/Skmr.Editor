//! In which order the values of a macroblock are stored.
//!
//! The same functions are used for writing, for counting how often every bit is set, and for estimating the size.

use crate::header::Probs;
use crate::modes::{Candidates, MacroblockModes, Motion, Mv, Surroundings};
use crate::tables::*;
use crate::tokens::{BANDS, LARGE};

use super::bits::BoolWriter;

/// Where the probability of a bit comes from.
#[derive(Clone, Copy)]
pub enum Place {
    Fixed(u8),
    /// Kind of block, band, context, branch
    Coeff(usize, usize, usize, usize),
    /// Vertical or horizontal, branch
    Mv(usize, usize),
    YMode(usize),
    UvMode(usize),
}

pub trait Sink {
    fn put(&mut self, place: Place, bit: bool);
}

impl Probs {
    #[inline(always)]
    pub fn at(&self, place: Place) -> u8 {
        match place {
            Place::Fixed(prob) => prob,
            Place::Coeff(kind, band, context, branch) => self.coeffs[kind][band][context][branch],
            Place::Mv(component, branch) => self.mv[component][branch],
            Place::YMode(branch) => self.y_mode[branch],
            Place::UvMode(branch) => self.uv_mode[branch],
        }
    }
}

pub struct Writer<'a> {
    pub bits: BoolWriter,
    pub probs: &'a Probs,
}

impl Sink for Writer<'_> {
    #[inline(always)]
    fn put(&mut self, place: Place, bit: bool) {
        self.bits.write(self.probs.at(place), bit);
    }
}

/// How often a bit was 0 and 1
pub type Count = [u32; 2];

/// Counts all bits whose probabilities can be changed.
#[derive(Default)]
pub struct Counter {
    pub coeffs: [[[[Count; 11]; 3]; 8]; 4],
    pub mv: [[Count; 19]; 2],
    pub y_mode: [Count; 4],
    pub uv_mode: [Count; 3],
}

impl Counter {
    /// Adds the coefficients of another one.
    pub fn add_coeffs(&mut self, other: &Counter) {
        let counts = other.coeffs.as_flattened().as_flattened().as_flattened();
        for (to, from) in self.coeffs.as_flattened_mut().as_flattened_mut().as_flattened_mut().iter_mut().zip(counts) {
            *to = [to[0] + from[0], to[1] + from[1]];
        }
    }
}

impl Sink for Counter {
    #[inline(always)]
    fn put(&mut self, place: Place, bit: bool) {
        let count = match place {
            Place::Fixed(_) => return,
            Place::Coeff(kind, band, context, branch) => &mut self.coeffs[kind][band][context][branch],
            Place::Mv(component, branch) => &mut self.mv[component][branch],
            Place::YMode(branch) => &mut self.y_mode[branch],
            Place::UvMode(branch) => &mut self.uv_mode[branch],
        };
        count[bit as usize] += 1;
    }
}

fn write_tree(sink: &mut impl Sink, tree: &[i8], value: u8, place: impl Fn(usize) -> Place) {
    // The way from the leaf to the root
    let mut path = [(0, false); 9];
    let mut length = 0;
    let mut entry = -(value as i8);
    loop {
        let index = tree.iter().position(|&e| e == entry).expect("all values are in the tree");
        path[length] = (index / 2, index % 2 == 1);
        length += 1;
        if index < 2 {
            break;
        }
        entry = (index & !1) as i8;
    }
    for &(branch, bit) in path[..length].iter().rev() {
        sink.put(place(branch), bit);
    }
}

/// What the header says about the macroblocks of a frame
#[derive(Clone, Copy)]
pub struct ModeProbs {
    pub is_keyframe: bool,
    pub skip: u8,
    pub inter: u8,
    pub last: u8,
    pub golden: u8,
}

impl ModeProbs {
    /// For the next frame, where also something can happen that did not in this one
    pub fn for_estimates(mut self) -> Self {
        for prob in [&mut self.skip, &mut self.inter, &mut self.last, &mut self.golden] {
            *prob = (*prob).clamp(8, 248);
        }
        self
    }
}

/// Everything about a macroblock except the coefficients
pub fn write_modes(
    sink: &mut impl Sink,
    probs: &ModeProbs,
    surroundings: &Surroundings,
    modes: &MacroblockModes,
    column: usize,
    row: usize,
) {
    sink.put(Place::Fixed(probs.skip), modes.is_skipped);
    if probs.is_keyframe {
        write_y_mode(sink, modes.y_mode, true);
        if modes.y_mode == BLOCKS {
            for (i, &mode) in modes.b_modes.iter().enumerate() {
                let around = surroundings.b_modes(column, modes, i);
                write_b_mode(sink, mode, Some(around));
            }
        }
        write_uv_mode(sink, modes.uv_mode, true);
        return;
    }
    sink.put(Place::Fixed(probs.inter), modes.reference > 0);
    if modes.reference == 0 {
        write_y_mode(sink, modes.y_mode, false);
        if modes.y_mode == BLOCKS {
            for &mode in &modes.b_modes {
                write_b_mode(sink, mode, None);
            }
        }
        write_uv_mode(sink, modes.uv_mode, false);
        return;
    }
    sink.put(Place::Fixed(probs.last), modes.reference > 1);
    if modes.reference > 1 {
        sink.put(Place::Fixed(probs.golden), modes.reference > 2);
    }
    let candidates = surroundings.candidates(column, row, modes.reference, &[false; 4]);
    if modes.motion == Motion::Split {
        candidates.probs.iter().for_each(|&prob| sink.put(Place::Fixed(prob), true));
        write_split(sink, surroundings, &candidates, modes, column);
    } else {
        write_motion(sink, &candidates, modes.mvs[0]);
    }
}

pub fn write_y_mode(sink: &mut impl Sink, mode: u8, is_keyframe: bool) {
    if is_keyframe {
        write_tree(sink, &KEY_Y_MODE_TREE, mode, |i| Place::Fixed(KEY_Y_MODE_PROBS[i]));
    } else {
        write_tree(sink, &Y_MODE_TREE, mode, Place::YMode);
    }
}

/// `around` are the modes above and on the left, which are only used in keyframes.
pub fn write_b_mode(sink: &mut impl Sink, mode: u8, around: Option<(u8, u8)>) {
    let probs = around.map_or(&B_MODE_PROBS, |(above, left)| &KEY_B_MODE_PROBS[above as usize][left as usize]);
    write_tree(sink, &B_MODE_TREE, mode, |i| Place::Fixed(probs[i]));
}

pub fn write_uv_mode(sink: &mut impl Sink, mode: u8, is_keyframe: bool) {
    let place = |i| if is_keyframe { Place::Fixed(KEY_UV_MODE_PROBS[i]) } else { Place::UvMode(i) };
    write_tree(sink, &UV_MODE_TREE, mode, place);
}

/// One vector for the whole macroblock, in the shortest way
pub fn write_motion(sink: &mut impl Sink, candidates: &Candidates, mv: Mv) {
    for (known, prob) in [Mv::ZERO, candidates.nearest, candidates.near].into_iter().zip(candidates.probs) {
        sink.put(Place::Fixed(prob), mv != known);
        if mv == known {
            return;
        }
    }
    sink.put(Place::Fixed(candidates.probs[3]), false);
    write_mv(sink, mv.minus(candidates.best));
}

fn write_split(sink: &mut impl Sink, surroundings: &Surroundings, candidates: &Candidates, modes: &MacroblockModes, column: usize) {
    write_split_kind(sink, modes.split);
    let parts = &SPLITS[modes.split as usize];
    for part in 0..=parts[15] {
        let first = parts.iter().position(|&p| p == part).unwrap_or(0);
        let (left, above, probs) = surroundings.part_mvs(column, &modes.mvs, first);
        write_part(sink, left, above, probs, candidates.best, modes.mvs[first]);
    }
}

pub fn write_split_kind(sink: &mut impl Sink, kind: u8) {
    write_tree(sink, &SPLIT_TREE, kind, |i| Place::Fixed(SPLIT_PROBS[i]));
}

/// The vector of one part of a split macroblock
pub fn write_part(sink: &mut impl Sink, left: Mv, above: Mv, probs: &[u8; 3], best: Mv, mv: Mv) {
    for (known, &prob) in [left, above, Mv::ZERO].into_iter().zip(probs) {
        sink.put(Place::Fixed(prob), mv != known);
        if mv == known {
            return;
        }
    }
    write_mv(sink, mv.minus(best));
}

fn write_mv(sink: &mut impl Sink, mv: Mv) {
    write_mv_component(sink, 0, mv.y);
    write_mv_component(sink, 1, mv.x);
}

/// Largest difference which can be stored
pub const MAX_MV: i32 = 1023;

pub fn write_mv_component(sink: &mut impl Sink, component: usize, value: i32) {
    let size = value.abs();
    sink.put(Place::Mv(component, 0), size >= 8);
    if size >= 8 {
        for i in [0, 1, 2, 9, 8, 7, 6, 5, 4] {
            sink.put(Place::Mv(component, 9 + i), size >> i & 1 == 1);
        }
        if size >= 16 {
            sink.put(Place::Mv(component, 9 + 3), size >> 3 & 1 == 1);
        }
    } else {
        write_tree(sink, &MV_SHORT_TREE, size as u8, |i| Place::Mv(component, 2 + i));
    }
    if size > 0 {
        sink.put(Place::Mv(component, 1), value < 0);
    }
}

/// Classes are the values up to 4 and then the ones of `LARGE`.
pub fn class_of(size: i32) -> usize {
    if size < 5 { size as usize } else { 4 + LARGE.iter().take_while(|large| large.0 <= size).count() }
}

/// Without the first branch, which tells whether there are any more coefficients
pub fn write_class(sink: &mut impl Sink, kind: usize, band: usize, context: usize, class: usize) {
    let mut put = |branch, bit| sink.put(Place::Coeff(kind, band, context, branch), bit);
    put(1, class > 0);
    if class == 0 {
        return;
    }
    put(2, class > 1);
    if class == 1 {
        return;
    }
    put(3, class > 4);
    match class {
        2..=4 => {
            put(4, class > 2);
            if class > 2 {
                put(5, class > 3);
            }
        }
        5 | 6 => {
            put(6, false);
            put(7, class == 6);
        }
        _ => {
            put(6, true);
            put(8, class > 8);
            put(if class > 8 { 10 } else { 9 }, class % 2 == 0);
        }
    }
}

/// The bits after the class, without the sign
pub fn write_extra(sink: &mut impl Sink, class: usize, size: i32) {
    if class > 4 {
        let (base, probs) = LARGE[class - 5];
        for (i, &prob) in probs.iter().rev().enumerate().rev() {
            sink.put(Place::Fixed(prob), (size - base) >> i & 1 == 1);
        }
    }
}

/// The coefficients of a block in the order of the scan, from `first` to before `end`
pub fn write_block(sink: &mut impl Sink, kind: usize, mut context: usize, levels: &[i16; 16], end: u8) {
    let first = (kind == 0) as usize;
    let end = (end as usize).max(first);
    let mut is_after_zero = false;
    for i in first..end {
        let band = BANDS[i] as usize;
        if !is_after_zero {
            sink.put(Place::Coeff(kind, band, context, 0), true);
        }
        let size = (levels[i] as i32).abs();
        let class = class_of(size);
        write_class(sink, kind, band, context, class);
        if size > 0 {
            write_extra(sink, class, size);
            sink.put(Place::Fixed(128), levels[i] < 0);
        }
        context = class.min(2);
        is_after_zero = size == 0;
    }
    if end < 16 {
        sink.put(Place::Coeff(kind, BANDS[end] as usize, context, 0), false);
    }
}
