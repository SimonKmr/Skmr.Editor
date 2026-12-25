//! Finds the strength of the loop filter with the smallest error.

use super::metrics::{sse_views, View};
use crate::frame::Picture;
use crate::threads::run_all;

/// Filters `picture` and returns the level. `offset` is the difference between the best level and the guess, which is
/// similar in the next frame.
pub fn choose_filter_level(
    picture: &mut Picture,
    source: &Picture,
    quantizer: f32,
    offset: &mut i32,
    tries: usize,
    threads: usize,
    filter: impl Fn(&mut Picture, i32),
) -> i32 {
    let depth_scale = (1 << (source.format.bit_depth - 8)) as f32;
    let guess = (quantizer / depth_scale * 0.079 + 3.9) as i32;
    let start = (guess + *offset).clamp(0, 63);
    if tries <= 1 {
        filter(picture, start);
        return start;
    }
    let unfiltered = picture.clone();
    let mut current = -1;
    let mut results: Vec<(u64, i32)> = Vec::new();
    let mut try_level = |level: i32, picture: &mut Picture| {
        let level = level.clamp(0, 63);
        if results.iter().all(|result| result.1 != level) {
            picture.copy_from(&unfiltered);
            filter(picture, level);
            current = level;
            results.push((error(picture, source, threads), level));
        }
        *results.iter().min().unwrap()
    };
    let mut best = try_level(start, picture);
    let mut step = (guess / 4).clamp(2, 6);
    for _ in 1..tries {
        let before = best.1;
        for level in [before - step, before + step] {
            best = try_level(level, picture);
        }
        if best.1 == before {
            step /= 2;
            if step == 0 {
                break;
            }
        }
    }
    if current != best.1 {
        picture.copy_from(&unfiltered);
        filter(picture, best.1);
    }
    *offset = best.1 - guess;
    best.1
}

/// Squared error of the first plane
fn error(picture: &Picture, source: &Picture, threads: usize) -> u64 {
    const LINES: usize = 64;
    let (a, b) = (&source.planes[0], &picture.planes[0]);
    let bands = a.data.chunks(LINES * a.stride).zip(b.data.chunks(LINES * b.stride)).enumerate().collect();
    let errors = run_all(bands, threads, |(i, (a_band, b_band))| {
        let height = LINES.min(a.height - (i * LINES).min(a.height));
        sse_views(View { data: a_band, stride: a.stride }, View { data: b_band, stride: b.stride }, a.width, height)
    });
    errors.into_iter().sum()
}
