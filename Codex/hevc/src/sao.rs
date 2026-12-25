//! Sample adaptive offset, the last filter.

use crate::picture::Row;
use crate::simd::wide;
use crate::work::*;

/// The area of a CTU in one component. `end_x` and `end_y` are not part of it.
#[derive(Clone, Copy)]
struct Area {
    x: usize,
    y: usize,
    end_x: usize,
    end_y: usize,
}

impl Work {
    /// Writes a row of CTUs into its final place, with the offsets.
    pub fn sao_row(&self, job: &Job, row: usize, out: &mut Row) {
        let sps = &*job.params.sps;
        for i in 0..sps.components() {
            let (w, h) = sps.plane_size(i);
            let (sx, sy) = sps.shift[i];
            let (size_x, size_y) = ((1 << sps.log2_ctb) >> sx, (1 << sps.log2_ctb) >> sy);
            let (y, end_y) = (row * size_y, ((row + 1) * size_y).min(h));
            let out = &mut out.planes[i][..];
            out.copy_from_slice(&self.planes[i][y * w..end_y * w]);
            for column in 0..sps.width_ctb {
                let address = row * sps.width_ctb + column;
                let ctb = &self.ctbs[address];
                let area = Area { x: column * size_x, y, end_x: ((column + 1) * size_x).min(w), end_y };
                match ctb.sao[i] {
                    Sao::Off => continue,
                    Sao::Band { first, offsets } => {
                        for line in out.chunks_exact_mut(w) {
                            band_line(&mut line[area.x..area.end_x], first as i16, offsets, sps.bit_depth);
                        }
                    }
                    Sao::Edge { class, offsets } => self.sao_edge(job, address, i, area, class, offsets, out),
                }
                if ctb.has_kept {
                    self.restore(i, (sx, sy), area, out);
                }
            }
        }
    }

    /// Puts back the samples that no filter should change.
    fn restore(&self, component: usize, (sx, sy): (u32, u32), area: Area, out: &mut [u16]) {
        let w = self.stride[component];
        for y in area.y..area.end_y {
            for x in area.x..area.end_x {
                if self.info[(y << sy >> 2) * self.units + (x << sx >> 2)] & KEEP != 0 {
                    out[(y - area.y) * w + x] = self.planes[component][y * w + x];
                }
            }
        }
    }

    #[allow(clippy::too_many_arguments)]
    fn sao_edge(&self, job: &Job, address: usize, component: usize, area: Area, class: u8, offsets: [i16; 4], out: &mut [u16]) {
        let sps = &*job.params.sps;
        let w = self.stride[component];
        let plane = &self.planes[component];
        let max = (1 << sps.bit_depth) - 1;
        let (dx, dy): (isize, isize) = [(-1, 0), (0, -1), (-1, -1), (1, -1)][class as usize & 3];

        // Whether the samples of the neighbours can be used, with the position relative to the CTU
        let usable = |dx: isize, dy: isize| self.is_filtered_across(job, address, dx, dy);
        let sides = [usable(-1, 0), usable(1, 0), usable(0, -1), usable(0, 1)];
        let corners = [usable(-1, -1), usable(1, -1), usable(-1, 1), usable(1, 1)];
        let (last_x, last_y) = (area.end_x - 1, area.end_y - 1);
        // From which column to which one all neighbours exist, in lines that are not at the upper or lower border
        let start = area.x + (dx != 0 && !sides[0]) as usize;
        let end = area.end_x - (dx != 0 && !sides[1]) as usize;
        let distance = dy * w as isize + dx;
        for y in area.y..area.end_y {
            let base = y * w;
            let line = &mut out[(y - area.y) * w..][area.x..area.end_x];
            let mut filter = |start: usize, end: usize| {
                if start >= end {
                    return;
                }
                let samples = &plane[base + start..base + end];
                let before = &plane[((base + start) as isize + distance) as usize..][..samples.len()];
                let after = &plane[((base + start) as isize - distance) as usize..][..samples.len()];
                edge_line(&mut line[start - area.x..end - area.x], samples, before, after, offsets, max);
            };
            if dy == 0 || (y > area.y && y < last_y) {
                filter(start, end);
                continue;
            }
            // Here a different CTU can be needed for the first and last sample than for all between them.
            let can_read = |x: isize, y: isize| {
                let outer_x = if x < area.x as isize { 0 } else if x > last_x as isize { 1 } else { 2 };
                let outer_y = if y < area.y as isize { 0 } else if y > last_y as isize { 1 } else { 2 };
                match (outer_x, outer_y) {
                    (2, 2) => true,
                    (_, 2) => sides[outer_x],
                    (2, _) => sides[2 + outer_y],
                    _ => corners[outer_y * 2 + outer_x],
                }
            };
            let is_free = |x: usize| {
                can_read(x as isize + dx, y as isize + dy) && can_read(x as isize - dx, y as isize - dy)
            };
            if last_x - area.x < 2 {
                (area.x..area.end_x).filter(|&x| is_free(x)).for_each(|x| filter(x, x + 1));
            } else {
                let is_inner_free = is_free(area.x + 1);
                let start = if is_free(area.x) && is_inner_free { area.x } else { area.x + 1 };
                let end = if is_free(last_x) && is_inner_free { area.end_x } else { last_x };
                if is_inner_free {
                    filter(start, end);
                } else {
                    [area.x, last_x].into_iter().filter(|&x| is_free(x)).for_each(|x| filter(x, x + 1));
                }
            }
        }
    }

    /// Whether the filter of a CTU can read samples of a neighbour.
    fn is_filtered_across(&self, job: &Job, address: usize, dx: isize, dy: isize) -> bool {
        let params = &*job.params;
        let w = params.sps.width_ctb;
        let x = (address % w) as isize + dx;
        let y = (address / w) as isize + dy;
        if x < 0 || y < 0 || x >= w as isize || y >= params.sps.height_ctb as isize {
            return false;
        }
        let other = y as usize * w + x as usize;
        let (a, b) = (&self.ctbs[address], &self.ctbs[other]);
        if a.slice != b.slice {
            // The slice that comes later decides
            let later = if params.places[address].order > params.places[other].order { a } else { b };
            if later.segment == 0 || !job.segments[later.segment as usize - 1].header.filter_across {
                return false;
            }
        }
        params.pps.filter_across_tiles || params.places[address].tile == params.places[other].tile
    }
}

/// The offsets are for a minimum, a corner below, a corner above and a maximum.
#[inline(always)]
fn apply(sample: u16, before: u16, after: u16, offsets: [i16; 4], max: i16) -> u16 {
    let compare = |other: u16| (sample > other) as i16 - (sample < other) as i16;
    let sum = compare(before) + compare(after);
    // Without a table, so that several samples can be calculated at once
    let select = |value: i16, offset: i16| if sum == value { offset } else { 0 };
    let offset = select(-2, offsets[0]) | select(-1, offsets[1]) | select(1, offsets[2]) | select(2, offsets[3]);
    (sample as i16 + offset).clamp(0, max) as u16
}

wide! {
    pub fn edge_line(out: &mut [u16], samples: &[u16], before: &[u16], after: &[u16], offsets: [i16; 4], max: i16) {
        for (out, (&sample, (&before, &after))) in out.iter_mut().zip(samples.iter().zip(before.iter().zip(after))) {
            *out = apply(sample, before, after, offsets, max);
        }
    }
}

wide! {
    /// Four of 32 ranges of the values have an offset, starting with the range `first`.
    pub fn band_line(line: &mut [u16], first: i16, offsets: [i16; 4], bit_depth: u32) {
        let max = (1 << bit_depth) - 1;
        for sample in line {
            let band = ((*sample >> (bit_depth - 5)) as i16 - first) & 31;
            let select = |value: i16, offset: i16| if band == value { offset } else { 0 };
            let offset = select(0, offsets[0]) | select(1, offsets[1]) | select(2, offsets[2]) | select(3, offsets[3]);
            *sample = (*sample as i16 + offset).clamp(0, max) as u16;
        }
    }
}
