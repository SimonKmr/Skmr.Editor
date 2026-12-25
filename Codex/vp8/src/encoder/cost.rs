//! How many bits something needs, in 256ths of a bit.

use std::sync::LazyLock;

use crate::header::Probs;
use crate::modes::Mv;
use crate::tokens::BANDS;

use super::syntax::*;

/// For a 0 bit by its probability
static COSTS: LazyLock<[u16; 257]> =
    LazyLock::new(|| std::array::from_fn(|prob| (-(prob.max(1) as f64 / 256.0).log2() * 256.0).round() as u16));

#[inline]
pub fn bit_cost(prob: u8, bit: bool) -> u32 {
    COSTS[if bit { 256 - prob as usize } else { prob as usize }] as u32
}

/// Sums up the size.
pub struct Cost<'a> {
    pub probs: &'a Probs,
    pub total: u32,
}

impl<'a> Cost<'a> {
    pub fn of(probs: &'a Probs, write: impl FnOnce(&mut Self)) -> u32 {
        let mut cost = Cost { probs, total: 0 };
        write(&mut cost);
        cost.total
    }
}

impl Sink for Cost<'_> {
    #[inline(always)]
    fn put(&mut self, place: Place, bit: bool) {
        self.total += bit_cost(self.probs.at(place), bit);
    }
}

/// Largest coefficient which can be stored, it is limited by the decoder and not by the syntax
pub const MAX_LEVEL: i32 = 2047;

/// Class and bits after the class, with the sign
static LEVELS: LazyLock<Vec<(u8, u16)>> = LazyLock::new(|| {
    let probs = Probs::default();
    (0..=MAX_LEVEL)
        .map(|size| {
            let class = class_of(size);
            let sign = if size > 0 { 256 } else { 0 };
            (class as u8, (Cost::of(&probs, |cost| write_extra(cost, class, size)) + sign) as u16)
        })
        .collect()
});

/// Costs of coefficients at one position of a block after a certain context
#[derive(Clone, Copy, Default)]
pub struct PositionCosts {
    classes: [u16; 11],
    /// Whether there is another coefficient. That is not stored after a zero.
    pub more: u16,
    pub end: u16,
}

impl PositionCosts {
    #[inline(always)]
    pub fn level(&self, size: i32) -> u32 {
        let (class, extra) = LEVELS[size as usize];
        self.classes[class as usize] as u32 + extra as u32
    }
}

/// By kind of block, position and context. The end of the block is a position too.
pub type TokenCosts = [[[PositionCosts; 3]; 17]; 4];

pub fn token_costs(probs: &Probs) -> Box<TokenCosts> {
    let mut costs = Box::new([[[PositionCosts::default(); 3]; 17]; 4]);
    for (kind, positions) in costs.iter_mut().enumerate() {
        for (position, contexts) in positions[..16].iter_mut().enumerate() {
            let band = BANDS[position] as usize;
            for (context, costs) in contexts.iter_mut().enumerate() {
                let first = probs.coeffs[kind][band][context][0];
                *costs = PositionCosts {
                    classes: std::array::from_fn(|class| {
                        Cost::of(probs, |cost| write_class(cost, kind, band, context, class)) as u16
                    }),
                    more: bit_cost(first, true) as u16,
                    end: bit_cost(first, false) as u16,
                };
            }
        }
    }
    costs
}

/// Costs of differences between vectors
pub struct MvCosts([Vec<u16>; 2]);

impl MvCosts {
    pub fn new(probs: &Probs) -> Self {
        MvCosts([0, 1].map(|component| {
            let cost = |value| Cost::of(probs, |cost| write_mv_component(cost, component, value)) as u16;
            (-MAX_MV..=MAX_MV).map(cost).collect()
        }))
    }

    /// None if the difference is too large.
    #[inline]
    pub fn get(&self, difference: Mv) -> Option<u32> {
        let y = *self.0[0].get((difference.y + MAX_MV) as usize)?;
        let x = *self.0[1].get((difference.x + MAX_MV) as usize)?;
        Some(y as u32 + x as u32)
    }
}
