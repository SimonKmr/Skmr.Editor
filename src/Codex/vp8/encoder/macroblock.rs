//! Codes a macroblock with given modes, and tells how much that costs.

use crate::header::Probs;
use crate::modes::{MacroblockModes, Surroundings};
use crate::picture::{Picture, Pixels};
use crate::reconstruct::{add_chroma, add_luma, RowAbove};
use crate::tokens::{BlockFactors, Coefficients, Context, Factors};

use super::cost::{bit_cost, Cost, MvCosts, TokenCosts};
use super::metrics::sse;
use super::quantize::{BlockSettings, Lambda, QuickFactors, Rounded};
use super::syntax::{write_modes, ModeProbs};
use super::transform::{forward_walsh, Blocks};
use super::Effort;

/// What stays the same for a whole frame
pub struct FrameSettings<'a> {
    pub source: &'a Picture,
    /// The different ones among last, golden and altref, with their numbers
    pub references: Vec<(u8, &'a Picture)>,
    pub mode_probs: ModeProbs,
    pub probs: &'a Probs,
    pub tokens: Box<TokenCosts>,
    pub mvs: MvCosts,
    pub factors: Factors,
    pub lambda: Lambda,
    /// By kind of block, only for `Effort::is_quick`
    pub quick: Option<[QuickFactors; 4]>,
    /// Below this cost a macroblock without coefficients is accepted immediately.
    pub good_enough: u64,
    /// Below this rough cost the predicted vectors are not improved, only for `Effort::is_quick`.
    pub quiet: u64,
    pub effort: Effort,
}

impl FrameSettings<'_> {
    pub fn block(&self, factors: BlockFactors, kind: usize) -> BlockSettings<'_> {
        let scale = if kind == 1 { 4 } else { 2 };
        BlockSettings { factors, costs: &self.tokens[kind], first: (kind == 0) as usize, scale, lambda: self.lambda, quick: self.quick.as_ref().map(|quick| &quick[kind]) }
    }
}

/// Where the encoder is in the picture, and what is known from the macroblocks before
pub struct Position<'a> {
    pub column: usize,
    pub row: usize,
    pub surroundings: &'a Surroundings,
    pub above: Context,
    pub left: Context,
    pub row_above: &'a RowAbove,
}

/// The rounded coefficients of a macroblock, in the order of the scan
#[derive(Clone)]
pub struct Levels {
    pub blocks: [[i16; 16]; 25],
    pub ends: [u8; 25],
}

impl Levels {
    pub const EMPTY: Levels = Levels { blocks: [[0; 16]; 25], ends: [0; 25] };

    /// Changes the contexts in the same way as `Coefficients::read`.
    pub fn update_contexts(&self, above: &mut Context, left: &mut Context, has_y2: bool) {
        let any = |i: usize| (self.ends[i] > 0) as u8;
        for i in 0..4 {
            above.0[i] = any(12 + i);
            left.0[i] = any(i * 4 + 3);
        }
        for (i, plane) in [(16, 4), (20, 6)] {
            for side in 0..2 {
                above.0[plane + side] = any(i + 2 + side);
                left.0[plane + side] = any(i + side * 2 + 1);
            }
        }
        if has_y2 {
            above.0[8] = any(24);
            left.0[8] = any(24);
        }
    }
}

/// Error and size of the brightness or the color of a macroblock
#[derive(Clone, Copy, Default)]
pub struct Part {
    pub error: u32,
    pub bits: u32,
    /// Error without any coefficients
    pub empty_error: u32,
}

/// One way to code a macroblock
pub struct Candidate {
    pub modes: MacroblockModes,
    pub levels: Levels,
    /// Only one macroblock
    pub picture: Picture,
    prediction: Picture,
    pub cost: u64,
}

impl Candidate {
    pub fn new() -> Self {
        Candidate {
            modes: MacroblockModes::new(0),
            levels: Levels::EMPTY,
            picture: Picture::new(1, 1),
            prediction: Picture::new(1, 1),
            cost: u64::MAX,
        }
    }

    pub fn copy_plane(&mut self, other: &Candidate, plane: usize) {
        self.picture.planes[plane].data.copy_from_slice(&other.picture.planes[plane].data);
        self.prediction.planes[plane].data.copy_from_slice(&other.prediction.planes[plane].data);
    }
}

/// The difference between a 4x4 block of the source and one of the prediction
#[inline]
pub fn difference(source: &[u8], source_stride: usize, prediction: &[u8], stride: usize) -> [i16; 16] {
    let mut output = [0; 16];
    for (y, output) in output.chunks_exact_mut(4).enumerate() {
        let (a, b) = (&source[y * source_stride..][..4], &prediction[y * stride..][..4]);
        for x in 0..4 {
            output[x] = a[x] as i16 - b[x] as i16;
        }
    }
    output
}

/// Codes everything that has already a prediction in `candidate.picture`.
pub struct Coder {
    coefficients: Coefficients,
}

impl Coder {
    pub fn new() -> Self {
        Coder { coefficients: Coefficients::new() }
    }

    /// For all modes except the intra modes of single blocks
    pub fn luma(&mut self, frame: &FrameSettings, position: &Position, candidate: &mut Candidate) -> Part {
        let Candidate { modes, levels, picture, prediction, .. } = candidate;
        let pixels = &mut picture.planes[0];
        prediction.planes[0].data.copy_from_slice(&pixels.data);
        let (source, stride) = from(&frame.source.planes[0], position.column * 16, position.row * 16);
        let empty_error = sse::<16>(source, stride, &pixels.data, 16);

        self.coefficients.clear();
        let mut transformed = Blocks::new();
        transformed.load::<16>(source, stride, &pixels.data, 0);
        transformed.forward();
        let (mut above, mut left) = (position.above, position.left);
        let mut bits = 0;
        let mut kind = 3;
        if modes.has_y2() {
            kind = 0;
            let input = forward_walsh(&std::mem::take(&mut transformed.0[0]));
            let context = (above.0[8] + left.0[8]) as usize;
            bits += self.block(&frame.block(frame.factors.y2, 1), &input, context, levels, 24);
        }
        let settings = frame.block(frame.factors.y, kind);
        let rounded = settings.quick.map(|factors| factors.round(&transformed.0, settings.first));
        for i in 0..16 {
            let (above, left) = (&mut above.0[i % 4], &mut left.0[i / 4]);
            bits += self.one_of(&settings, &transformed, rounded.as_ref(), i, (*above + *left) as usize, levels, i);
            *above = (levels.ends[i] > 0) as u8;
            *left = *above;
        }
        add_luma(modes, &mut self.coefficients, pixels, 0, 0);
        Part { error: sse::<16>(source, stride, &pixels.data, 16), bits, empty_error }
    }

    pub fn chroma(&mut self, frame: &FrameSettings, position: &Position, candidate: &mut Candidate) -> Part {
        let Candidate { levels, picture, prediction, .. } = candidate;
        self.coefficients.clear();
        let settings = frame.block(frame.factors.uv, 2);
        let mut part = Part::default();
        let (mut above, mut left) = (position.above, position.left);
        let mut transformed = Blocks::new();
        for plane in [1, 2] {
            let pixels = &picture.planes[plane];
            prediction.planes[plane].data.copy_from_slice(&pixels.data);
            let (source, stride) = from(&frame.source.planes[plane], position.column * 8, position.row * 8);
            part.empty_error += sse::<8>(source, stride, &pixels.data, 8);
            transformed.load::<8>(source, stride, &pixels.data, plane * 4 - 4);
        }
        transformed.forward();
        let rounded = settings.quick.map(|factors| factors.round(&transformed.0, 0));
        for plane in [1, 2] {
            for i in 0..4 {
                let (above, left) = (&mut above.0[plane * 2 + 2 + i % 2], &mut left.0[plane * 2 + 2 + i / 2]);
                let index = 12 + plane * 4 + i;
                let context = (*above + *left) as usize;
                part.bits += self.one_of(&settings, &transformed, rounded.as_ref(), index - 16, context, levels, index);
                *above = (levels.ends[index] > 0) as u8;
                *left = *above;
            }
        }
        let [_, u, v] = &mut picture.planes;
        add_chroma(&self.coefficients, u, v, 0, 0);
        for plane in [1, 2] {
            let (source, stride) = from(&frame.source.planes[plane], position.column * 8, position.row * 8);
            part.error += sse::<8>(source, stride, &picture.planes[plane].data, 8);
        }
        part
    }

    /// The same as `block` for one of several blocks, which are maybe already rounded
    #[allow(clippy::too_many_arguments)]
    fn one_of(
        &mut self,
        settings: &BlockSettings,
        transformed: &Blocks,
        rounded: Option<&Rounded<16>>,
        lane: usize,
        context: usize,
        levels: &mut Levels,
        index: usize,
    ) -> u32 {
        let Some(rounded) = rounded else {
            return self.block(settings, &transformed.get(lane), context, levels, index);
        };
        if levels.ends[index] > 0 {
            levels.blocks[index] = [0; 16];
        }
        let (mut end, mut bits) = (0, settings.costs[settings.first][context].end as u32);
        if rounded.any[lane] != 0 {
            let [found, restored] = [&rounded.levels, &rounded.output].map(|all| all.map(|lanes| lanes[lane]));
            let to = (&mut levels.blocks[index], &mut self.coefficients.blocks[index]);
            (end, bits) = settings.choose(&transformed.get(lane), &found, &restored, context, to.0, to.1);
        }
        levels.ends[index] = end;
        self.coefficients.ends[index] = end;
        bits
    }

    /// Returns the bits.
    fn block(&mut self, settings: &BlockSettings, input: &[i16; 16], context: usize, levels: &mut Levels, index: usize) -> u32 {
        if levels.ends[index] > 0 {
            levels.blocks[index] = [0; 16];
        }
        let (end, bits) = settings.quantize(input, context, &mut levels.blocks[index], &mut self.coefficients.blocks[index]);
        levels.ends[index] = end;
        self.coefficients.ends[index] = end;
        bits
    }
}

/// Adds everything up. If it is better to store no coefficients at all, they are removed.
pub fn finish(frame: &FrameSettings, position: &Position, candidate: &mut Candidate, luma: Part, chroma: Part) {
    let Candidate { modes, levels, picture, prediction, .. } = candidate;
    modes.is_skipped = false;
    let bits = Cost::of(frame.probs, |cost| {
        write_modes(cost, &frame.mode_probs, position.surroundings, modes, position.column, position.row)
    });
    let skipped_bits = bits + bit_cost(frame.mode_probs.skip, true) - bit_cost(frame.mode_probs.skip, false);
    let skipped_cost = frame.lambda.cost(luma.empty_error + chroma.empty_error, skipped_bits);
    let cost = frame.lambda.cost(luma.error + chroma.error, bits + luma.bits + chroma.bits);

    if levels.ends == [0; 25] || (modes.has_y2() && skipped_cost <= cost) {
        modes.is_skipped = true;
        if levels.ends != [0; 25] {
            *levels = Levels::EMPTY;
            for (plane, prediction) in picture.planes.iter_mut().zip(&prediction.planes) {
                plane.data.copy_from_slice(&prediction.data);
            }
        }
        candidate.cost = skipped_cost;
    } else {
        candidate.cost = cost;
    }
}

/// Pixels from a position on, and the stride
#[inline]
pub fn from(pixels: &Pixels, x: usize, y: usize) -> (&[u8], usize) {
    (&pixels.data[y * pixels.width + x..], pixels.width)
}
