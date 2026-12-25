//! Finds out how a CTU is divided and predicted, by comparing error and size of several possibilities.

use super::cabac::{length, Adapt, Estimate, BIT};
use super::coeffs;
use super::headers::{CTB, LOG2_CB, LOG2_CTB};
use super::metrics::{sse, Source};
use super::quantize::{self, Quantizer, Shape};
use super::reference::{Buffers, Place, Reference};
use super::row::{first_coeff, Cu, Kind, RowData};
use super::syntax::{self, Tree};
use super::{transform, Effort, LOG2_QP_GROUP};
use crate::contexts::{self as ctx, Contexts};
use crate::motion::Rules;
use crate::picture::Mv;
use crate::slice::SliceType;
use crate::tables::Z_ORDER;
use crate::transform::Middle;
use crate::work::{Motion, CODED, INTRA, LEFT_TU, SKIPPED, TOP_TU};
use std::sync::Arc;

/// What bits cost with a QP
#[derive(Clone, Copy)]
pub struct Prices {
    /// Squared error that is as bad as one unit of `Estimate`
    pub bit: f64,
    /// The same for sums of absolute differences
    pub bit_sad: f32,
    /// Weight of errors in chroma, which has a different QP
    pub chroma_weight: f64,
    /// For luma and chroma
    pub quantizers: [Quantizer; 2],
}

impl Prices {
    pub fn new(qp: i32, bit_depth: u32, factor: f64) -> Self {
        let lambda = factor * 2f64.powf((qp - 12) as f64 / 3.0) * 4f64.powi(bit_depth as i32 - 8);
        let offset = 6 * (bit_depth as i32 - 8);
        let chroma_qp = crate::residual::chroma_qp(qp.clamp(-offset, 57), codex_common::Chroma::Yuv420);
        let chroma_weight = 2f64.powf((qp - chroma_qp) as f64 / 3.0);
        Prices {
            bit: lambda / BIT as f64,
            bit_sad: (lambda.sqrt() / BIT as f64) as f32,
            chroma_weight,
            quantizers: [Quantizer::new(qp, bit_depth, lambda), Quantizer::new(chroma_qp, bit_depth, lambda / chroma_weight)],
        }
    }
}

/// The picture that has to be encoded. Its size is a multiple of the smallest coding block.
pub struct Original {
    pub width: usize,
    pub height: usize,
    pub planes: [Vec<u16>; 3],
}

impl Original {
    /// Samples of a component, the position is in luma samples.
    #[inline]
    pub fn at(&self, component: usize, x: usize, y: usize) -> Source<'_> {
        let shift = (component > 0) as usize;
        let stride = self.width >> shift;
        Source::new(&self.planes[component][(y >> shift) * stride + (x >> shift)..], stride)
    }
}

/// Everything about a picture that does not change while it is encoded
pub struct Task<'a> {
    pub rules: Rules<'a>,
    /// In the order of `Job::references`
    pub references: &'a [Arc<Reference>],
    pub original: &'a Original,
    pub bit_depth: u32,
    /// By QP, the first one is for `min_qp`
    pub prices: &'a [Prices],
    pub min_qp: i32,
    /// For every block of 16x16, if they are different
    pub qps: Option<&'a [i8]>,
    pub qp: i32,
    pub effort: Effort,
}

impl Task<'_> {
    pub fn is_inter(&self) -> bool {
        self.rules.header.kind != SliceType::I
    }

    /// QP for a block, the average of its parts
    fn qp_at(&self, x: usize, y: usize, size: usize) -> i32 {
        let Some(qps) = self.qps else { return self.qp };
        let stride = self.original.width.div_ceil(16);
        let count = size.div_ceil(16);
        let sum: i32 = (0..count).flat_map(|dy| &qps[(y / 16 + dy) * stride + x / 16..][..count]).map(|&qp| qp as i32).sum();
        (sum as f32 / (count * count) as f32).round() as i32
    }
}

/// One way to code a block. The samples are the prediction at first, the difference is only added if this is the best way. They and
/// the coefficients are without gaps.
pub struct Candidate {
    pub cu: Cu,
    pub planes: [Vec<u16>; 3],
    pub coeffs: [Vec<i16>; 3],
    pub cost: f64,
    /// Rough error of the prediction
    pub error: f32,
    /// Whether the luma samples are the final ones and not the prediction
    pub is_luma_finished: bool,
}

impl Default for Candidate {
    fn default() -> Self {
        Candidate { cu: Cu::default(), planes: Default::default(), coeffs: Default::default(), cost: f64::MAX, error: f32::MAX, is_luma_finished: false }
    }
}

impl Candidate {
    fn new(log2: usize) -> Self {
        let size = 1usize << (2 * log2);
        Candidate {
            planes: [size, size / 4, size / 4].map(|size| vec![0; size]),
            coeffs: [size, size / 4, size / 4].map(|size| vec![0; size]),
            ..Candidate::default()
        }
    }
}

/// Memory of a thread
pub struct Scratch {
    /// For every size of a coding block the best candidate and two others
    pub candidates: [[Candidate; 3]; 4],
    pub values: Box<[i16; 1024]>,
    pub middle: Box<Middle>,
    prices: Box<quantize::Prices>,
    pub buffers: Box<Buffers>,
    /// Predictions of a component
    pub samples: [Vec<u16>; 3],
    /// Coefficients of a transform block
    pub levels: Vec<i16>,
    /// Best vectors of the larger block around the current one, for both lists and all references
    pub vectors: [[[Mv; 4]; 2]; 5],
}

impl Default for Scratch {
    fn default() -> Self {
        Scratch {
            candidates: std::array::from_fn(|i| std::array::from_fn(|_| Candidate::new(i + LOG2_CB))),
            values: Box::new([0; 1024]),
            middle: Box::new([0; 1024]),
            prices: quantize::Prices::new(),
            buffers: Buffers::new(),
            samples: std::array::from_fn(|_| vec![0; CTB * CTB]),
            levels: vec![0; 1024],
            vectors: Default::default(),
        }
    }
}

/// Encodes the CTUs of one row.
pub struct Coder<'a> {
    pub task: &'a Task<'a>,
    pub row: &'a mut RowData,
    pub scratch: &'a mut Scratch,
    /// State before the current CTU. Inside of it the estimation does not change them.
    pub contexts: Contexts,
    /// First line of the row
    pub top: usize,
    /// First column of the CTU
    pub left: usize,
    pub prices: Prices,
    /// QP of the coding block before
    last_qp: i32,
}

impl<'a> Coder<'a> {
    pub fn new(task: &'a Task<'a>, row: &'a mut RowData, scratch: &'a mut Scratch, contexts: Contexts, top: usize) -> Self {
        Coder { task, row, scratch, contexts, top, left: 0, prices: task.prices[0], last_qp: task.qp }
    }

    /// Encodes a CTU. What it needs from the row above has to be there already.
    pub fn ctu(&mut self, index: usize) {
        self.left = index * CTB;
        self.scratch.vectors = Default::default();
        self.divide(self.left, 0, LOG2_CTB);
        let end = self.end();
        self.finish_qp(index, end);
        let tree = Tree { header: self.task.rules.header, row: self.row, ctu: index, has_above: self.top > 0, end };
        tree.write(&mut Adapt(&mut self.contexts));
    }

    /// End of the picture relative to the CTU
    fn end(&self) -> (usize, usize) {
        (self.task.original.width - self.left, self.task.original.height - self.top)
    }

    /// Whether the block with a position was already coded and can be used by the block at `x`, `y`. The lines are relative to the row.
    pub fn is_available(&self, x: usize, y: usize, other_x: isize, other_y: isize) -> bool {
        let original = self.task.original;
        if other_x < 0 || other_x >= original.width as isize || other_y >= (original.height - self.top).min(CTB) as isize {
            return false;
        }
        if other_y < 0 {
            return self.top > 0;
        }
        let Some(dx) = (other_x as usize).checked_sub(self.left) else { return true };
        let order = |x: usize, y: usize| Z_ORDER[(y >> 2) * 16 + (x >> 2)];
        dx < CTB && order(dx, other_y as usize) <= order(x - self.left, y)
    }

    /// Finds the best way for an area, and writes it to the row. Returns the costs.
    fn divide(&mut self, x: usize, y: usize, log2: usize) -> f64 {
        let size = 1 << log2;
        let depth = LOG2_CTB - log2;
        let end = self.end();
        let children = [(0, 0), (size / 2, 0), (0, size / 2), (size / 2, size / 2)].map(|(dx, dy)| (x + dx, y + dy));
        let is_usable = |&(x, y): &(usize, usize)| x - self.left < end.0 && y < end.1;
        if x - self.left + size > end.0 || y + size > end.1 {
            return children.into_iter().filter(is_usable).collect::<Vec<_>>().into_iter().map(|(x, y)| self.divide(x, y, log2 - 1)).sum();
        }
        let (split_context, skip_context) = self.row.contexts(x, y, self.top > 0, depth as u8);
        let flag = |coder: &Self, value: bool| {
            if log2 == LOG2_CB { 0.0 } else { length(&coder.contexts, ctx::SPLIT_CU + split_context, value) as f64 * coder.prices.bit }
        };
        let qp = self.task.qp_at(x, self.top + y, size);
        self.prices = self.task.prices[(qp - self.task.min_qp) as usize];

        let [mut best, mut other, mut third] = std::mem::take(&mut self.scratch.candidates[log2 - LOG2_CB]);
        best.cost = f64::MAX;
        let place = Place { x, y: self.top + y, size };
        if self.task.is_inter() {
            self.inter(place, skip_context, &mut best, &mut other, &mut third);
        }
        let is_skipped = best.cost < f64::MAX && (best.cu.kind == Kind::Skip || (super::knob("cbf", 0.0) > 0.0 && best.cu.coded[0] == 0));
        if log2 < LOG2_CTB && !is_skipped && self.is_intra_useful(&best) {
            self.intra(place, skip_context, &mut best, &mut other);
        }
        best.cu.qp = qp as i8;
        best.cost += flag(self, false);

        let mut cost = best.cost;
        let mut is_divided = false;
        if log2 > LOG2_CB && !is_skipped {
            let mut sum = flag(self, true);
            let prices = self.prices;
            for (x, y) in children {
                self.scratch.vectors[depth + 1] = self.scratch.vectors[depth];
                sum += self.divide(x, y, log2 - 1);
                if sum >= best.cost {
                    break;
                }
            }
            self.prices = prices;
            if sum < best.cost {
                cost = sum;
                is_divided = true;
            }
        }
        if !is_divided {
            self.finish(&mut best);
            self.commit(place, &best);
        }
        self.scratch.candidates[log2 - LOG2_CB] = [best, other, third];
        cost
    }

    /// Writes a block to the row.
    fn commit(&mut self, place: Place, best: &Candidate) {
        let Place { x, y, size } = place;
        let y = y - self.top;
        let row = &mut *self.row;
        for i in 0..3 {
            let (x, y, size) = if i == 0 { (x, y, size) } else { (x / 2, y / 2, size / 2) };
            let stride = row.stride[i];
            for (to, from) in row.planes[i][(y + 1) * stride..].chunks_mut(stride).zip(best.planes[i].chunks_exact(size)) {
                to[x..x + size].copy_from_slice(from);
            }
        }
        let cu = &best.cu;
        let units = size / 4;
        let unit = row.unit(x, y as isize);
        let info = match cu.kind {
            Kind::Skip => SKIPPED,
            Kind::Inter => 0,
            Kind::Intra => INTRA,
        };
        let has_upper_edge = self.top + y > 0;
        let part = if cu.is_split { units / 2 } else { units };
        for line in 0..units {
            let start = unit + line * row.units;
            row.depth[start..start + units].fill((LOG2_CTB - cu.log2 as usize) as u8);
            row.motion[start..start + units].fill(cu.motion);
            for column in 0..units {
                let index = (line / part) * 2 + column / part;
                let mut info = info;
                if cu.coded[0] >> index & 1 != 0 {
                    info |= CODED;
                }
                // Only edges with a distance of 8 are filtered.
                if column % part == 0 && column % 2 == 0 && x + column > 0 {
                    info |= LEFT_TU;
                }
                if line % part == 0 && line % 2 == 0 && (line > 0 || has_upper_edge) {
                    info |= TOP_TU;
                }
                row.info[start + column] = info;
                row.modes[start + column] = cu.modes[if cu.is_split && size == 8 { index } else { 0 }];
            }
        }
        let ctu = &mut row.ctus[self.left / CTB];
        let (x, y) = (x - self.left, y);
        ctu.cus[(y >> 3) * 8 + (x >> 3)] = *cu;
        for i in 0..3 {
            if cu.coded[i] != 0 {
                let first = first_coeff(x, y) >> if i > 0 { 2 } else { 0 };
                ctu.coeffs[i][first..first + best.coeffs[i].len()].copy_from_slice(&best.coeffs[i]);
            }
        }
    }

    /// Calculates the difference of QP for every group. Blocks before the first coefficients of a group have the predicted QP.
    fn finish_qp(&mut self, index: usize, end: (usize, usize)) {
        if self.task.qps.is_none() {
            for cu in &mut self.row.ctus[index].cus {
                cu.qp = self.task.qp as i8;
                cu.qp_delta = None;
            }
            return;
        }
        let mut qps = [0i8; 64];
        let mut base = 0;
        let mut is_coded = false;
        let mut place = 0;
        const GROUP: usize = 1 << LOG2_QP_GROUP;
        while place < 64 {
            let (x, y) = (0..64).map(|i| (i % 8, i / 8)).find(|&(x, y)| Z_ORDER[y * 2 * 16 + x * 2] as usize == place * 4).unwrap_or((0, 0));
            if x * 8 >= end.0 || y * 8 >= end.1 {
                place += 1;
                continue;
            }
            let cu = &mut self.row.ctus[index].cus[y * 8 + x];
            if x * 8 % GROUP == 0 && y * 8 % GROUP == 0 {
                let left = if x > 0 { qps[y * 8 + x - 1] as i32 } else { self.last_qp };
                let above = if y > 0 { qps[(y - 1) * 8 + x] as i32 } else { self.last_qp };
                base = (left + above + 1) >> 1;
                is_coded = false;
            }
            cu.qp_delta = None;
            if !is_coded {
                if cu.has_coeffs() {
                    cu.qp_delta = Some((cu.qp as i32 - base) as i8);
                    is_coded = true;
                } else {
                    cu.qp = base as i8;
                }
            }
            self.last_qp = cu.qp as i32;
            let size = cu.size() / 8;
            for line in 0..size {
                qps[(y + line) * 8 + x..][..size].fill(cu.qp);
            }
            place += size * size;
        }
    }

    /// Codes the difference between the original and a prediction. Returns the costs, as the squared error plus the price of the
    /// coefficients, and whether there are coefficients. The position is the one in luma samples.
    #[allow(clippy::too_many_arguments)]
    pub fn residual(&mut self, component: usize, x: usize, y: usize, shape: Shape, is_dst: bool, prediction: Source, levels: &mut [i16]) -> (f64, bool) {
        let size = 1usize << shape.log2;
        let original = self.task.original.at(component, x, y);
        let bit_depth = self.task.bit_depth;
        let quantizer = &self.prices.quantizers[shape.is_chroma as usize];
        let error = sse(original, prediction, size, size) as f64;
        // No coefficient can be larger than the root of the squared error.
        if error < 0.25 * quantizer.square {
            return (error, false);
        }
        let values = &mut self.scratch.values;
        for y in 0..size {
            let line = original.data[y * original.stride..][..size].iter().zip(&prediction.data[y * prediction.stride..][..size]);
            for (value, (&a, &b)) in values[y * size..][..size].iter_mut().zip(line) {
                *value = a as i16 - b as i16;
            }
        }
        if is_dst {
            transform::dst(values, bit_depth);
        } else {
            transform::dct(values, &mut self.scratch.middle, shape.log2, bit_depth);
        }
        match quantizer.quantize(&self.contexts, values, levels, shape, &mut self.scratch.prices) {
            Some(cost_) if super::knob("dbg", 0.0) > 0.0 => {
                let mut samples: Vec<u16> = (0..size).flat_map(|y| prediction.data[y * prediction.stride..][..size].to_vec()).collect();
                let levels = &levels[..size * size];
                quantizer.restore(levels, shape, is_dst, &mut self.scratch.values, &mut self.scratch.middle, &mut samples, size);
                let real = sse(original, Source::new(&samples, size), size, size) as f64;
                let mut estimate = Estimate::new(&self.contexts);
                coeffs::write(&mut estimate, levels, shape.log2, shape.is_chroma, shape.order);
                let cost = real + estimate.bits as f64 * self.prices.bit;
                if super::knob("dbg", 0.0) == 1.0 {
                    eprintln!("{} {} {:.2} {:.2} {:.2}", shape.log2, shape.is_chroma, cost_ / quantizer.square, cost / quantizer.square, estimate.bits as f64 / 1024.0);
                }
                (cost, true)
            }
            Some(cost) => (cost, true),
            None => (error, false),
        }
    }

    /// Adds what is described by the coefficients to a prediction.
    pub fn restore(&mut self, levels: &[i16], shape: Shape, is_dst: bool, out: &mut [u16], stride: usize) {
        let quantizer = &self.prices.quantizers[shape.is_chroma as usize];
        quantizer.restore(levels, shape, is_dst, &mut self.scratch.values, &mut self.scratch.middle, out, stride);
    }

    /// Replaces the prediction of a candidate by the final samples.
    fn finish(&mut self, best: &mut Candidate) {
        let cu = best.cu;
        for i in 0..3 {
            let is_chroma = i > 0;
            if cu.coded[i] == 0 || (i == 0 && best.is_luma_finished) {
                continue;
            }
            let stride = cu.size() >> is_chroma as usize;
            let is_split = cu.is_split && !(is_chroma && cu.has_one_chroma());
            let size = stride >> is_split as usize;
            let log2 = size.ilog2() as usize;
            let mode = (cu.kind == Kind::Intra).then_some(if is_chroma { cu.chroma_mode } else { cu.modes[0] });
            let shape = Shape { log2, is_chroma, order: coeffs::order(mode, log2, is_chroma) };
            for part in (0..4).filter(|part| cu.coded[i] >> part & 1 != 0) {
                let out = &mut best.planes[i][(part >> 1) * size * stride + (part & 1) * size..];
                self.restore(&best.coeffs[i][part * size * size..], shape, false, out, stride);
            }
        }
    }

    /// Error of a component of a candidate
    pub fn error(&self, place: Place, component: usize, samples: &[u16]) -> f64 {
        let original = self.task.original.at(component, place.x, place.y);
        if component == 0 {
            sse(original, Source::new(samples, place.size), place.size, place.size) as f64
        } else {
            let size = place.size / 2;
            sse(original, Source::new(samples, size), size, size) as f64 * self.prices.chroma_weight
        }
    }

    /// Length of everything but the coefficients
    pub fn flags(&self, cu: &Cu, skip_context: usize) -> u32 {
        let mut estimate = Estimate::new(&self.contexts);
        if syntax::prediction(&mut estimate, self.task.rules.header, cu, skip_context) {
            syntax::transform_tree(&mut estimate, cu, None);
        }
        estimate.bits
    }

    /// Motion at a position in the picture, if it was already coded
    pub fn neighbour(&self, place: Place, x: isize, y: isize) -> Option<Motion> {
        let line = y - self.top as isize;
        if !self.is_available(place.x, place.y - self.top, x, line) {
            return None;
        }
        let unit = self.row.unit(x as usize, line);
        if self.row.info[unit] & INTRA != 0 { None } else { Some(self.row.motion[unit]) }
    }
}
