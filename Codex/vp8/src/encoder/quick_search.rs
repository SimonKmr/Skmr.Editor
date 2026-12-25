//! Finds a prediction with few attempts, for recording while something happens.

use crate::modes::Mv;

use super::cost::{bit_cost, Cost};
use super::inter_search::{modes_of, reference_bits, target, Choice, InterSearch};
use super::macroblock::{from, Candidate, Coder, FrameSettings, Position};
use super::syntax::write_motion;

impl InterSearch {
    /// The same as `search`, but only with the vector that looks best.
    pub fn quick(
        &mut self,
        frame: &FrameSettings,
        position: &Position,
        coder: &mut Coder,
        result: &mut Candidate,
        before: &[Mv],
        activity: u64,
    ) -> u64 {
        let Some(&(number, reference)) = frame.references.first() else { return u64::MAX };
        let near = position.surroundings.candidates(position.column, position.row, number, &[false; 4]);
        let target = target::<16>(frame, position, reference, near.best, &[(0, 0)]);
        let reference_bits = reference_bits(frame, number);
        let choice = |mv| {
            let bits = reference_bits + Cost::of(frame.probs, |cost| write_motion(cost, &near, mv));
            Choice { cost: frame.lambda.rough_cost(target.sad(mv), bits), reference: 0, mv }
        };
        let mut best = choice(Mv::ZERO);
        for mv in [near.nearest, near.near] {
            if mv != Mv::ZERO && mv != best.mv {
                best = best.min(choice(mv));
            }
        }
        // In areas without details there is nothing to find
        if best.cost > frame.quiet && activity > frame.quiet {
            if let Some((mv, cost)) = target.quick_search([best.mv, near.best].into_iter().chain(before.iter().copied())) {
                let kind_bits = near.probs.iter().enumerate().map(|(i, &prob)| bit_cost(prob, i < 3)).sum::<u32>();
                let cost = cost + frame.lambda.rough_cost(0, reference_bits + kind_bits);
                best = best.min(Choice { cost, reference: 0, mv });
            }
        }
        self.attempt(frame, position, coder, result, best.reference, modes_of(frame, best));
        best.cost
    }
}

/// Sums of the differences to the average of the macroblock and between neighboring pixels. A prediction from the same
/// picture is rarely better than the first one.
pub fn activity(frame: &FrameSettings, position: &Position) -> (u32, u32) {
    let (source, stride) = from(&frame.source.planes[0], position.column * 16, position.row * 16);
    let mut pixels = [0; 256];
    for (to, from) in pixels.chunks_exact_mut(16).zip(source.chunks(stride)) {
        to.copy_from_slice(&from[..16]);
    }
    let average = (pixels.iter().map(|&pixel| pixel as u32).sum::<u32>() + 128) / 256;
    let sum = pixels.iter().map(|pixel| pixel.abs_diff(average as u8) as u32).sum();
    // With the one below, which is easier than the one on the right because all rows have it except the last one
    let roughness = pixels[..240].iter().zip(&pixels[16..]).map(|(a, b)| a.abs_diff(*b) as u32).sum::<u32>();
    (sum, roughness * 16 / 15)
}
