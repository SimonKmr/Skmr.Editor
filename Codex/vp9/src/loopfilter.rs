//! Smooths the edges of blocks, section 8.8 of the specification.

use crate::block::*;
use crate::frame::{Picture, PicturePlane};
use crate::header::FilterDeltas;
use crate::smooth::{smooth, transpose, Limits, Size};
use crate::tile::FrameContext;
use std::sync::mpsc::{channel, Receiver, Sender};

/// What the filter needs to know about a frame
struct Filter<'a> {
    blocks: &'a [ModeInfo],
    cols: usize,
    rows: usize,
    /// By segment, reference, and if the block has a motion vector other than zero
    levels: [[[u8; 2]; 4]; 8],
    limits: [Limits; 64],
    max: i32,
}

pub fn filter(
    picture: &mut Picture,
    blocks: &[ModeInfo],
    frame: &FrameContext,
    deltas: &FilterDeltas,
    threads: usize,
) {
    let h = frame.header;
    let depth = frame.format.bit_depth;
    let filter = Filter {
        blocks,
        cols: frame.cols,
        rows: frame.rows,
        levels: frame.segments.map(|segment| {
            let level = match segment.filter_level {
                Some(value) if frame.segmentation.is_absolute => value,
                Some(value) => h.filter_level + value,
                None => h.filter_level,
            };
            levels(level.clamp(0, 63), h.filter_level, deltas)
        }),
        limits: std::array::from_fn(|level| Limits::new(level as i32, h.sharpness, depth)),
        max: (1 << depth) - 1,
    };
    let shift = (frame.format.shift_x, frame.format.shift_y);
    let mut lists: Vec<_> = picture.planes.iter_mut().zip([(0, 0), shift, shift]).map(|(p, s)| bands(p, s)).collect();
    // Every band waits for the one above it, so that has to be started first.
    let mut jobs = Vec::new();
    while lists.iter().any(|list| list.len() > 0) {
        for (i, list) in lists.iter_mut().enumerate() {
            jobs.extend(list.next().map(|band| (i, band)));
        }
    }
    let results = crate::threads::run_all(jobs, threads, |(i, band)| (i, band.start, filter.filter_band(band)));
    for (i, start, above) in results {
        picture.planes[i].data[start - above.len()..start].copy_from_slice(&above);
    }
}

/// Lines above a band that the filter needs
const ABOVE: usize = 8;

/// A row of superblocks in one plane. The bands are filtered in parallel, but the filter needs the finished last lines
/// of the band above. They are sent for every superblock, so the threads work one behind the other.
struct Band<'a> {
    /// Position in the plane
    start: usize,
    /// In units of 8 samples of the first plane
    row: usize,
    lines: &'a mut [u16],
    stride: usize,
    shift: (u32, u32),
    from_above: Option<Receiver<Vec<u16>>>,
    to_below: Option<Sender<Vec<u16>>>,
    /// Copy of the last lines of the band above, they are written back when all threads are finished.
    above: Vec<u16>,
}

fn bands(plane: &mut PicturePlane, shift: (u32, u32)) -> std::vec::IntoIter<Band<'_>> {
    let stride = plane.stride;
    let size = stride * (64 >> shift.1);
    let mut bands: Vec<Band> = Vec::new();
    for (i, lines) in plane.data.chunks_exact_mut(size).enumerate() {
        let (mut from_above, mut above) = (None, Vec::new());
        if let Some(band) = bands.last_mut() {
            let (sender, receiver) = channel();
            band.to_below = Some(sender);
            from_above = Some(receiver);
            above = vec![0; ABOVE * stride];
        }
        bands.push(Band { start: i * size, row: i * 8, lines, stride, shift, from_above, to_below: None, above });
    }
    bands.into_iter()
}

impl Band<'_> {
    /// Gets the lines above the superblock at column `x`.
    fn receive(&mut self, x: usize) {
        let width = 64 >> self.shift.0;
        // There is an error only if the other thread has panicked, which ends this one too.
        if let Some(lines) = self.from_above.as_ref().and_then(|receiver| receiver.recv().ok()) {
            for (to, from) in self.above.chunks_exact_mut(self.stride).zip(lines.chunks_exact(width)) {
                to[x..x + width].copy_from_slice(from);
            }
        }
    }

    fn send(&self, x: usize) {
        if let Some(sender) = &self.to_below {
            let width = 64 >> self.shift.0;
            let last = &self.lines[self.lines.len() - ABOVE * self.stride..];
            let mut lines = Vec::with_capacity(ABOVE * width);
            for line in last.chunks_exact(self.stride) {
                lines.extend_from_slice(&line[x..x + width]);
            }
            // Nobody receives it if the other thread has panicked.
            let _ = sender.send(lines);
        }
    }
}

fn levels(level: i32, frame_level: i32, deltas: &FilterDeltas) -> [[u8; 2]; 4] {
    if !deltas.is_enabled {
        return [[level as u8; 2]; 4];
    }
    let factor = 1 << (frame_level >> 5);
    std::array::from_fn(|reference| {
        let level = level + deltas.by_reference[reference] * factor;
        deltas.by_mode.map(|delta| {
            // The mode has no influence on blocks with intra prediction.
            let delta = if reference > 0 { delta * factor } else { 0 };
            (level + delta).clamp(0, 63) as u8
        })
    })
}

/// An edge that has to be filtered, with the strength of the block behind it
#[derive(Clone, Copy, PartialEq, Eq)]
struct Edge {
    size: Size,
    level: u8,
}

impl Filter<'_> {
    /// Returns the changed lines above the band.
    fn filter_band(&self, band: Band) -> Vec<u16> {
        #[cfg(target_arch = "x86_64")]
        if is_x86_feature_detected!("avx2") {
            // SAFETY: the processor has AVX2.
            return unsafe { self.filter_band_avx2(band) };
        }
        self.filter_band_any(band)
    }

    #[cfg(target_arch = "x86_64")]
    #[target_feature(enable = "avx2")]
    fn filter_band_avx2(&self, band: Band) -> Vec<u16> {
        self.filter_band_any(band)
    }

    #[inline(always)]
    fn filter_band_any(&self, mut band: Band) -> Vec<u16> {
        let width = 64 >> band.shift.0;
        for (i, col) in (0..self.cols).step_by(8).enumerate() {
            band.receive(i * width);
            self.filter_superblock(&mut band, col);
            // The next superblock has changed the last columns of the one before.
            if i > 0 {
                band.send((i - 1) * width);
            }
        }
        band.send(band.stride - width);
        band.above
    }

    /// First all vertical edges, then all horizontal ones. The order of the superblocks is important, because the
    /// first edge changes samples of the block before.
    #[inline(always)]
    fn filter_superblock(&self, band: &mut Band, col: usize) {
        let (shift, stride) = (band.shift, band.stride);
        // In units of 8 samples of this plane
        let rows = ((self.rows - band.row).min(8) + shift.1 as usize) >> shift.1;
        let cols = ((self.cols - col).min(8) + shift.0 as usize) >> shift.0;
        let start = col * 8 >> shift.0;
        let edges = |is_horizontal| {
            let mut all = [[(None, None); 8]; 8];
            for (y, line) in all.iter_mut().enumerate().take(rows) {
                for (x, edges) in line.iter_mut().enumerate().take(cols) {
                    *edges = self.edges(band.row + (y << shift.1), col + (x << shift.0), shift, is_horizontal);
                }
            }
            all
        };
        // If two neighbors have the same edges, they are filtered together.
        let all = edges(false);
        for y in (0..rows).step_by(2) {
            for (x, (&one, &other)) in all[y].iter().zip(&all[y + 1]).enumerate().take(cols) {
                let at = y * 8 * stride + start + x * 8;
                for (at, one, other) in [(at, one.0, other.0), (at + 4, one.1, other.1)] {
                    if one == other {
                        self.filter_vertical::<16>(band.lines, at, stride, one);
                    } else {
                        self.filter_vertical::<8>(band.lines, at, stride, one);
                        self.filter_vertical::<8>(band.lines, at + 8 * stride, stride, other);
                    }
                }
            }
        }
        let all = edges(true);
        for (y, line) in all.iter().enumerate().take(rows) {
            for is_inner in [false, true] {
                let (above, below) = match y * 8 + is_inner as usize * 4 {
                    0 => (&mut band.above[..], &mut band.lines[..]),
                    y => band.lines.split_at_mut(y * stride),
                };
                for x in (0..cols).step_by(2) {
                    let [one, other] = [line[x], line[x + 1]].map(|edges| if is_inner { edges.1 } else { edges.0 });
                    let x = start + x * 8;
                    if one == other {
                        self.filter_horizontal::<16>(above, below, x, stride, one);
                    } else {
                        self.filter_horizontal::<8>(above, below, x, stride, one);
                        self.filter_horizontal::<8>(above, below, x + 8, stride, other);
                    }
                }
            }
        }
    }

    /// Returns the edge at the start and the one in the middle of 8x8 samples of a plane. `row` and `col` are the
    /// position in the first plane in units of 8 samples.
    fn edges(&self, row: usize, col: usize, shift: (u32, u32), is_horizontal: bool) -> (Option<Edge>, Option<Edge>) {
        let block = &self.blocks[row * self.cols + col];
        let has_motion = matches!(block.mode, NEAREST | NEAR | NEW);
        let level = self.levels[block.segment as usize][block.references[0] as usize][has_motion as usize];
        if level == 0 {
            return (None, None);
        }
        let is_color = shift != (0, 0);
        let tx = if is_color { block.uv_tx(shift.0, shift.1) } else { block.tx };
        // Position and size in the direction of the filter
        let (position, end, shift_here, sizes) = match is_horizontal {
            true => (row, self.rows, shift.1, &HEIGHT_8),
            false => (col, self.cols, shift.0, &WIDTH_8),
        };
        let block_size = (block.size as usize).max(if shift_here > 0 { BLOCK_16X16 } else { 0 });
        let has_inner_edges = !block.is_inter() || !block.is_skipped;
        // In units of 4 samples of this plane
        let in_superblock = (position & 7) >> shift_here << 1;

        let is_block_edge = position % sizes[block_size] == 0;
        let is_tx_edge = in_superblock & ((1 << tx) - 1) == 0;
        let first = (position > 0 && (is_block_edge || (is_tx_edge && has_inner_edges))).then(|| {
            let size = match tx {
                0 if in_superblock & 7 > 0 => Size::Four,
                0 | 1 => Size::Eight,
                // The wide filter would need samples outside of the frame.
                _ if shift_here > 0 && position == end - 1 => Size::Eight,
                _ => Size::Sixteen,
            };
            Edge { size, level }
        });

        // Half of the samples in the color planes can be outside of the frame.
        let is_last_col = shift.0 > 0 && col == self.cols - 1;
        let is_last_row = is_horizontal && shift.1 > 0 && row == self.rows - 1;
        let has_middle = tx == 0 && has_inner_edges && !is_last_col && !is_last_row;
        (first, has_middle.then_some(Edge { size: Size::Four, level }))
    }

    /// The edge is before the sample at `at`, `L` lines are filtered.
    #[inline(always)]
    fn filter_vertical<const L: usize>(&self, data: &mut [u16], at: usize, stride: usize, edge: Option<Edge>) {
        let Some(edge) = edge else { return };
        // Groups of 8 columns
        let (start, groups) = if edge.size == Size::Sixteen { (0, 2) } else { (4, 1) };
        let data = &mut data[at + start - 8..];
        let mut lines = [[0; L]; 16];
        for part in 0..L / 8 {
            for group in 0..groups {
                let mut block = [[0; 8]; 8];
                for (i, row) in block.iter_mut().enumerate() {
                    row.copy_from_slice(&data[(part * 8 + i) * stride + group * 8..][..8]);
                }
                for (line, column) in lines[start + group * 8..].iter_mut().zip(transpose(&block)) {
                    line[part * 8..part * 8 + 8].copy_from_slice(&column);
                }
            }
        }
        if smooth(&mut lines, edge.size, &self.limits[edge.level as usize], self.max) == 0 {
            return;
        }
        for part in 0..L / 8 {
            for group in 0..groups {
                let mut block = [[0; 8]; 8];
                for (column, line) in block.iter_mut().zip(&lines[start + group * 8..]) {
                    column.copy_from_slice(&line[part * 8..part * 8 + 8]);
                }
                for (i, row) in transpose(&block).iter().enumerate() {
                    data[(part * 8 + i) * stride + group * 8..][..8].copy_from_slice(row);
                }
            }
        }
    }

    /// The edge is between `above` and `below`, `L` samples from column `x` are filtered.
    #[inline(always)]
    fn filter_horizontal<const L: usize>(
        &self,
        above: &mut [u16],
        below: &mut [u16],
        x: usize,
        stride: usize,
        edge: Option<Edge>,
    ) {
        let Some(edge) = edge else { return };
        let half = edge.size.reach();
        let mut lines = [[0; L]; 16];
        let (lines_above, lines_below) = lines.split_at_mut(8);
        for (line, from) in lines_above.iter_mut().rev().zip(above.rchunks_exact(stride)).take(half) {
            line.copy_from_slice(&from[x..x + L]);
        }
        for (line, from) in lines_below.iter_mut().zip(below.chunks_exact(stride)).take(half) {
            line.copy_from_slice(&from[x..x + L]);
        }
        let changed = smooth(&mut lines, edge.size, &self.limits[edge.level as usize], self.max);
        let (lines_above, lines_below) = lines.split_at(8);
        for (line, to) in lines_above.iter().rev().zip(above.rchunks_exact_mut(stride)).take(changed) {
            to[x..x + L].copy_from_slice(line);
        }
        for (line, to) in lines_below.iter().zip(below.chunks_exact_mut(stride)).take(changed) {
            to[x..x + L].copy_from_slice(line);
        }
    }
}
