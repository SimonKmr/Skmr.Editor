//! Prediction from other frames, section 8.5.2 of the specification.

use crate::block::*;
use crate::convolve::{convolve, convolve_scaled, Job, Middle, Source, MAX_ROWS};
use crate::frame::{Picture, PicturePlane};
use crate::tables::FILTERS;
use crate::tile::Tile;
use codex_common::{Error, Result};

/// A frame from which other frames are predicted
#[derive(Clone, Copy)]
pub struct Reference<'a> {
    pub picture: &'a Picture,
    /// Size compared to the current frame, 1 << 14 is the same size
    scale_x: i64,
    scale_y: i64,
}

impl<'a> Reference<'a> {
    /// Fails if the difference of the sizes is too large.
    pub fn new(picture: &'a Picture, width: usize, height: usize) -> Option<Self> {
        let is_possible = |reference: usize, size: usize| 2 * size >= reference && size <= 16 * reference;
        if !is_possible(picture.width, width) || !is_possible(picture.height, height) {
            return None;
        }
        let scale = |reference: usize, size: usize| ((reference << 14) / size) as i64;
        Some(Reference { picture, scale_x: scale(picture.width, width), scale_y: scale(picture.height, height) })
    }
}

/// Memory for intermediate results
pub struct Prediction {
    /// Samples beyond the edges of a frame. Scaled blocks have at most twice the size.
    source: [u16; SOURCE_SIZE * SOURCE_SIZE],
    middle: Middle,
}

pub const SOURCE_SIZE: usize = 2 * 64 + 8;

impl Default for Prediction {
    fn default() -> Self {
        Prediction { source: [0; SOURCE_SIZE * SOURCE_SIZE], middle: [0; 64 * MAX_ROWS] }
    }
}

/// Returns the samples from column `x` and row `y`, which can be outside of the plane. There the edge is repeated.
pub fn source<'a>(
    plane: &'a PicturePlane,
    memory: &'a mut [u16],
    (x, y): (i32, i32),
    (width, height): (usize, usize),
) -> Source<'a> {
    let (last_x, last_y) = (plane.width as i32 - 1, plane.height as i32 - 1);
    if x >= 0 && y >= 0 && x + width as i32 - 1 <= last_x && y + height as i32 - 1 <= last_y {
        return Source { data: &plane.data[y as usize * plane.stride + x as usize..], stride: plane.stride };
    }
    // Repeated samples on the left, copied ones, and repeated ones on the right
    let left = (-x).clamp(0, width as i32) as usize;
    let right = (x + width as i32 - 1 - last_x).clamp(0, width as i32) as usize;
    for (i, to) in memory.chunks_exact_mut(SOURCE_SIZE).take(height).enumerate() {
        let row = &plane.data[(y + i as i32).clamp(0, last_y) as usize * plane.stride..][..plane.width];
        to[..left].fill(row[0]);
        if left + right < width {
            let start = (x + left as i32) as usize;
            to[left..width - right].copy_from_slice(&row[start..start + width - left - right]);
        }
        to[width - right..width].fill(row[plane.width - 1]);
    }
    Source { data: memory, stride: SOURCE_SIZE }
}

fn average_mv(mvs: &[Mv], parts: &[usize]) -> (i32, i32) {
    let average = |part: &dyn Fn(&Mv) -> i16| {
        let sum: i32 = parts.iter().map(|&i| part(&mvs[i]) as i32).sum();
        let count = parts.len() as i32;
        (sum + sum.signum() * (count / 2)) / count
    };
    (average(&|mv| mv.row), average(&|mv| mv.col))
}

impl Tile<'_, '_> {
    pub fn predict_inter(&mut self, at: Position, block: &ModeInfo, plane: usize) -> Result<()> {
        let format = self.frame.format;
        let (shift_x, shift_y) = if plane > 0 { (format.shift_x, format.shift_y) } else { (0, 0) };
        let (x, y) = ((at.col * 8) >> shift_x, (at.row * 8) >> shift_y);
        for (i, &reference) in block.references.iter().enumerate() {
            if reference <= 0 {
                break;
            }
            let reference = self.frame.references[reference as usize - 1]
                .ok_or(Error::Invalid("a reference is missing or has a wrong size"))?;
            let mvs = &block.mvs[i];
            if at.size >= BLOCK_8X8 {
                // Samples outside of the frame are not needed.
                let width = ((WIDTH_8[at.size] * 8) >> shift_x).min(((self.frame.cols * 8) >> shift_x) - x);
                let height = ((HEIGHT_8[at.size] * 8) >> shift_y).min(((self.frame.rows * 8) >> shift_y) - y);
                let mv = (mvs[0].row as i32, mvs[0].col as i32);
                self.predict_part(at, block, plane, reference, (x, y), (width, height), mv, i > 0);
                continue;
            }
            for part_y in 0..2 >> shift_y {
                for part_x in 0..2 >> shift_x {
                    // For 4:2:2 the specification uses the index in the color plane also for the vectors.
                    let part = part_y * (2 >> shift_x) + part_x;
                    let mv = match (shift_x, shift_y) {
                        (0, 0) => (mvs[part].row as i32, mvs[part].col as i32),
                        (0, _) => average_mv(mvs, &[part, part + 2]),
                        (_, 0) => average_mv(mvs, &[part, part + 1]),
                        _ => average_mv(mvs, &[0, 1, 2, 3]),
                    };
                    let position = (x + 4 * part_x, y + 4 * part_y);
                    self.predict_part(at, block, plane, reference, position, (4, 4), mv, i > 0);
                }
            }
        }
        Ok(())
    }

    /// `is_second` means that the result is the average with what is there already.
    #[allow(clippy::too_many_arguments)]
    fn predict_part(
        &mut self,
        at: Position,
        block: &ModeInfo,
        plane: usize,
        reference: Reference,
        (x, y): (usize, usize),
        (width, height): (usize, usize),
        (mv_row, mv_col): (i32, i32),
        is_second: bool,
    ) {
        let frame = self.frame;
        let (shift_x, shift_y) = if plane > 0 { (frame.format.shift_x, frame.format.shift_y) } else { (0, 0) };
        // In units of 1/16 of a sample. Vectors can not point further away from the frame than the size of the block.
        let limit = |mv: i32, position: usize, size: usize, end: usize, shift: u32| {
            let to_start = -((position * 128) as i32) >> shift;
            let to_end = ((end as i32 - size as i32 - position as i32) * 128) >> shift;
            let border = (4 + ((size as i32 * 8) >> shift)) << 4;
            ((2 * mv) >> shift).min(to_end + border - 16).max(to_start - border)
        };
        let mv_row = limit(mv_row, at.row, HEIGHT_8[at.size], frame.rows, shift_y);
        let mv_col = limit(mv_col, at.col, WIDTH_8[at.size], frame.cols, shift_x);

        let to = &mut self.planes[plane];
        let mut job = Job {
            column: x - to.start,
            rows: &mut to.rows[y..y + height],
            width,
            kernels: &FILTERS[block.filter as usize & 3],
            fraction: (0, 0),
            is_second,
            max: (1 << frame.format.bit_depth) - 1,
        };
        let from = &reference.picture.planes[plane];
        let memory = &mut self.prediction.source;
        if (reference.scale_x, reference.scale_y) == (1 << 14, 1 << 14) {
            let (start_x, start_y) = ((x as i32) * 16 + mv_col, (y as i32) * 16 + mv_row);
            job.fraction = (start_x as usize & 15, start_y as usize & 15);
            let position = ((start_x >> 4) - 3, (start_y >> 4) - 3);
            convolve(job, source(from, memory, position, (width + 7, height + 7)), &mut self.prediction.middle);
            return;
        }
        let scaled = |position: usize, shift: u32, mv: i32, scale: i64| {
            let start = (position as i64 * scale) >> 14;
            // The specification takes the fraction from the position in the first plane.
            let fraction = (((position as i64) << shift) * 16 * scale) >> 14 & 15;
            ((start << 4) + ((mv as i64 * scale) >> 14) + fraction) as i32
        };
        let start_x = scaled(x, shift_x, mv_col, reference.scale_x);
        let start_y = scaled(y, shift_y, mv_row, reference.scale_y);
        let steps = (((16 * reference.scale_x) >> 14) as usize, ((16 * reference.scale_y) >> 14) as usize);
        job.fraction = (start_x as usize & 15, start_y as usize & 15);
        let source_width = ((job.fraction.0 + (width - 1) * steps.0) >> 4) + 8;
        let source_height = ((job.fraction.1 + (height - 1) * steps.1) >> 4) + 8;
        let position = ((start_x >> 4) - 3, (start_y >> 4) - 3);
        let source = source(from, memory, position, (source_width, source_height));
        convolve_scaled(job, source, steps, source_height, &mut self.prediction.middle);
    }
}
