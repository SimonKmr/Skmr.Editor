//! Sample adaptive offset, the last filter.

use crate::picture::Row;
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
                        let mut table = [0; 32];
                        for (k, offset) in offsets.into_iter().enumerate() {
                            table[(first as usize + k) & 31] = offset;
                        }
                        let max = (1 << sps.bit_depth) - 1;
                        for line in out.chunks_exact_mut(w) {
                            for sample in &mut line[area.x..area.end_x] {
                                let offset = table[(*sample >> (sps.bit_depth - 5)) as usize & 31];
                                *sample = (*sample as i16 + offset).clamp(0, max) as u16;
                            }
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
        // Offsets for a minimum, a corner below, nothing, a corner above and a maximum
        let table = [offsets[0], offsets[1], 0, offsets[2], offsets[3]];
        let (dx, dy): (isize, isize) = [(-1, 0), (0, -1), (-1, -1), (1, -1)][class as usize & 3];

        // Whether the samples of the neighbours can be used, with the position relative to the CTU
        let usable = |dx: isize, dy: isize| self.is_filtered_across(job, address, dx, dy);
        let sides = [usable(-1, 0), usable(1, 0), usable(0, -1), usable(0, 1)];
        let corners = [usable(-1, -1), usable(1, -1), usable(-1, 1), usable(1, 1)];
        let (last_x, last_y) = (area.end_x - 1, area.end_y - 1);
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
        let distance = dy * w as isize + dx;
        for y in area.y..area.end_y {
            // The samples at the border are checked one by one, all between them in the same way.
            let is_free = |x: usize| {
                can_read(x as isize + dx, y as isize + dy) && can_read(x as isize - dx, y as isize - dy)
            };
            let mut start = area.x;
            let mut end = area.end_x;
            let line = (y - area.y) * w;
            let base = y * w;
            if end - start > 2 {
                let mut single = |x: usize| {
                    if is_free(x) {
                        let at = (base + x) as isize;
                        let sample = plane[base + x];
                        out[line + x] = apply(sample, plane[(at + distance) as usize], plane[(at - distance) as usize], &table, max);
                    }
                };
                single(start);
                single(end - 1);
                start += 1;
                end -= 1;
            }
            if !is_free(start) {
                continue;
            }
            let samples = &plane[base + start..base + end];
            let before = &plane[((base + start) as isize + distance) as usize..][..samples.len()];
            let after = &plane[((base + start) as isize - distance) as usize..][..samples.len()];
            edge_line(&mut out[line + start..line + end], samples, before, after, &table, max);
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

#[inline(always)]
fn apply(sample: u16, before: u16, after: u16, table: &[i16; 5], max: i16) -> u16 {
    let compare = |other: u16| (sample > other) as i16 - (sample < other) as i16;
    let index = compare(before) + compare(after) + 2;
    (sample as i16 + table[index as usize]).clamp(0, max) as u16
}

fn edge_line(out: &mut [u16], samples: &[u16], before: &[u16], after: &[u16], table: &[i16; 5], max: i16) {
    for (out, (&sample, (&before, &after))) in out.iter_mut().zip(samples.iter().zip(before.iter().zip(after))) {
        *out = apply(sample, before, after, table, max);
    }
}
