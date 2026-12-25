//! The same functions write the syntax elements, count them and calculate their size.

use super::cost::bit_cost;
use crate::adapt::Counts;
use crate::trees;

pub trait Sink {
    /// `prob` is the probability of `false`.
    fn bit(&mut self, value: bool, prob: u8);

    /// The numbers that the decoder uses to adapt the probabilities
    #[inline(always)]
    fn count(&mut self, _change: impl FnOnce(&mut Counts)) {}

    fn literal(&mut self, value: u32, count: u32) {
        for i in (0..count).rev() {
            self.bit(value >> i & 1 == 1, 128);
        }
    }

    #[inline(always)]
    fn tree(&mut self, tree: &Tree, probs: &[u8], value: usize) {
        let path = &tree[value];
        for &(node, bit) in &path.steps[..path.length as usize] {
            self.bit(bit, probs[node as usize]);
        }
    }
}

/// Only counts
#[derive(Default)]
pub struct Counter(pub Box<Counts>);

impl Sink for Counter {
    #[inline(always)]
    fn bit(&mut self, _value: bool, _prob: u8) {}

    #[inline(always)]
    fn count(&mut self, change: impl FnOnce(&mut Counts)) {
        change(&mut self.0);
    }
}

/// Sum of the costs of all bits
#[derive(Default)]
pub struct Cost(pub u32);

impl Sink for Cost {
    #[inline(always)]
    fn bit(&mut self, value: bool, prob: u8) {
        self.0 += bit_cost(value, prob);
    }
}

/// The way from the root of a tree to one value: the index of the probability and the bit
#[derive(Clone, Copy)]
pub struct Path {
    length: u8,
    steps: [(u8, bool); 10],
}

pub type Tree = [Path; 11];

const fn paths(tree: &[i8]) -> Tree {
    let mut all = [Path { length: 0, steps: [(0, false); 10] }; 11];
    let mut leaf = 0;
    while leaf < tree.len() {
        if tree[leaf] <= 0 {
            // From the leaf to the root, and then in the other direction
            let mut steps = [(0, false); 10];
            let mut length = 0;
            let mut at = leaf;
            loop {
                steps[length] = ((at / 2) as u8, at & 1 == 1);
                length += 1;
                if at < 2 {
                    break;
                }
                let node = at as i8 & !1;
                at = 0;
                while tree[at] != node {
                    at += 1;
                }
            }
            let path = &mut all[-tree[leaf] as usize];
            path.length = length as u8;
            let mut i = 0;
            while i < length {
                path.steps[i] = steps[length - 1 - i];
                i += 1;
            }
        }
        leaf += 1;
    }
    all
}

pub static PARTITION: Tree = paths(&trees::PARTITION);
pub static INTRA_MODE: Tree = paths(&trees::INTRA_MODE);
pub static TX_8: Tree = paths(&trees::TX_8);
pub static TX_16: Tree = paths(&trees::TX_16);
pub static TX_32: Tree = paths(&trees::TX_32);
pub static INTER_MODE: Tree = paths(&trees::INTER_MODE);
pub static FILTER: Tree = paths(&trees::FILTER);
pub static MV_JOINT: Tree = paths(&trees::MV_JOINT);
pub static MV_CLASS: Tree = paths(&trees::MV_CLASS);
pub static MV_FRACTION: Tree = paths(&trees::MV_FRACTION);
