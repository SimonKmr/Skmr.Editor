//! Chooses modes and coefficients of a whole picture, with several rows of macroblocks at the same time.
//!
//! Every macroblock depends on the ones on the left and above of it. Therefore each row gets what it needs from the row
//! above through a channel, and can start as soon as a few macroblocks are finished there. The result does not depend on
//! the number of threads.

use std::sync::mpsc::{channel, Receiver, Sender};

use crate::modes::{MacroblockModes, Mv, Neighbor, Surroundings};
use crate::picture::Picture;
use crate::reconstruct::RowAbove;
use crate::tokens::Context;

use super::inter_search::{modes_of, InterSearch};
use super::intra_search::IntraSearch;
use super::macroblock::{Candidate, Coder, FrameSettings, Levels, Position};
use super::quick_search::{activity, quick_choice};

/// How a macroblock is stored
pub struct Macroblock {
    pub modes: MacroblockModes,
    pub levels: Levels,
}

/// What the row below needs to know about a macroblock
struct Finished {
    neighbor: Neighbor,
    context: Context,
    /// The lowest pixels of Y, U and V
    pixels: ([u8; 16], [[u8; 8]; 2]),
}

/// How many macroblocks are given to the row below together, because waking up another thread takes time
const GROUP: usize = 4;

struct Row {
    picture: Picture,
    macroblocks: Vec<Macroblock>,
    /// Sums of the rough costs of the best prediction and of the best intra prediction
    best_sum: u64,
    intra_sum: u64,
}

pub struct Decision {
    /// Before the loop filter
    pub picture: Picture,
    pub macroblocks: Vec<Macroblock>,
    /// How large the difference to the last frames is, from 0 to 1. That is what remains after the prediction,
    /// compared to a prediction only from the same frame.
    pub novelty: f64,
}

pub struct Size {
    pub columns: usize,
    pub rows: usize,
}

/// `before` are the macroblocks of the last frame.
pub fn decide(frame: &FrameSettings, size: &Size, before: &[Macroblock], threads: usize) -> Decision {
    let threads = threads.clamp(1, size.rows);
    // The jobs of every thread: number of the row, input from the row above and output for the one below
    let mut jobs: Vec<Vec<_>> = (0..threads).map(|_| Vec::new()).collect();
    let mut above = None;
    for row in 0..size.rows {
        let (sender, receiver) = channel();
        let below = (row + 1 < size.rows).then_some(sender);
        jobs[row % threads].push((row, above.replace(receiver), below));
    }
    let work = |jobs: Vec<(usize, Option<Receiver<Vec<Finished>>>, Option<Sender<Vec<Finished>>>)>| {
        let mut worker = Worker::new();
        let code = |(row, above, below)| (row, worker.row(frame, size, before, row, above, below));
        jobs.into_iter().map(code).collect::<Vec<(usize, Row)>>()
    };
    let mut rows = std::thread::scope(|scope| {
        let mut jobs = jobs.into_iter();
        let own = jobs.next();
        let others: Vec<_> = jobs.map(|jobs| scope.spawn(|| work(jobs))).collect();
        let mut rows = own.map_or(Vec::new(), work);
        for thread in others {
            rows.extend(thread.join().expect("threads do not panic"));
        }
        rows
    });
    rows.sort_by_key(|row| row.0);

    let mut picture = Picture::new(size.columns, size.rows);
    let mut macroblocks = Vec::with_capacity(size.columns * size.rows);
    let (mut best_sum, mut intra_sum) = (0, 0);
    for (index, row) in rows {
        for (to, from) in picture.planes.iter_mut().zip(&row.picture.planes) {
            to.data[index * from.data.len()..][..from.data.len()].copy_from_slice(&from.data);
        }
        macroblocks.extend(row.macroblocks);
        best_sum += row.best_sum;
        intra_sum += row.intra_sum;
    }
    Decision { picture, macroblocks, novelty: best_sum as f64 / intra_sum.max(1) as f64 }
}

struct Worker {
    coder: Coder,
    intra: IntraSearch,
    inter: InterSearch,
    best: Candidate,
}

impl Worker {
    fn new() -> Self {
        Worker { coder: Coder::new(), intra: IntraSearch::new(), inter: InterSearch::new(), best: Candidate::new() }
    }

    fn row(
        &mut self,
        frame: &FrameSettings,
        size: &Size,
        before: &[Macroblock],
        row: usize,
        above: Option<Receiver<Vec<Finished>>>,
        below: Option<Sender<Vec<Finished>>>,
    ) -> Row {
        let Worker { coder, intra, inter, best } = self;
        let columns = size.columns;
        let mut result =
            Row { picture: Picture::new(columns, 1), macroblocks: Vec::with_capacity(columns), best_sum: 0, intra_sum: 0 };
        let mut surroundings = Surroundings::new(columns, size.rows);
        let mut row_above = RowAbove::new(columns);
        let mut contexts = vec![Context::default(); columns];
        let mut left = Context::default();
        if row > 0 {
            row_above.start_row();
        }
        let mut received = 0;
        let mut group = Vec::with_capacity(GROUP);
        for column in 0..columns {
            // 4x4 blocks also use pixels above and on the right
            while let (Some(above), true) = (&above, received < (column + 2).min(columns)) {
                let Ok(finished) = above.recv() else { break };
                for finished in finished {
                    surroundings.set_above(received, finished.neighbor);
                    contexts[received] = finished.context;
                    row_above.set(received, &finished.pixels.0, &finished.pixels.1);
                    received += 1;
                }
            }
            let position =
                Position { column, row, surroundings: &surroundings, above: contexts[column], left, row_above: &row_above };
            best.cost = u64::MAX;
            let mut with_intra = true;
            let mut with_parts = frame.effort.has_parts;
            if !frame.references.is_empty() {
                let vectors = vectors_before(before, size, column, row);
                let (estimate, intra_estimate) = if frame.effort.is_quick {
                    let (activity, roughness) = activity(frame, column, row);
                    // In noise the pixels next to a block do not predict more than the average of the macroblock
                    let has_details = roughness < activity;
                    with_parts &= has_details;
                    let activity = frame.lambda.rough_cost(activity, 0);
                    let choice = quick_choice(frame, &position, &vectors, activity, has_details);
                    let is_new = choice.cost > activity;
                    if !is_new || has_details || choice.cost <= intra.estimate(frame, &position, &result.picture) {
                        inter.attempt(frame, &position, coder, best, choice.reference, modes_of(frame, choice));
                    }
                    (choice.cost, activity)
                } else {
                    let estimate = inter.search(frame, &position, coder, best, &vectors);
                    (estimate, intra.estimate(frame, &position, &result.picture))
                };
                result.best_sum += estimate.min(intra_estimate);
                result.intra_sum += intra_estimate;
                let limit = (estimate as f64 * frame.effort.intra_limit) as u64;
                with_intra = intra_estimate < if best.modes.is_skipped { estimate } else { limit };
            }
            if with_intra {
                intra.search(frame, &position, coder, &mut result.picture, best, with_parts);
            }

            best.levels.update_contexts(&mut contexts[column], &mut left, best.modes.has_y2());
            store(&best.picture, &mut result.picture, column);
            surroundings.remember(column, &best.modes);
            if let Some(below) = &below {
                let [y, u, v] = &best.picture.planes;
                group.push(Finished {
                    neighbor: surroundings.above(column).clone(),
                    context: contexts[column],
                    pixels: (last_row(&y.data), [last_row(&u.data), last_row(&v.data)]),
                });
                if group.len() == GROUP || column + 1 == columns {
                    // Can only fail if the other thread does not exist any more
                    let _ = below.send(std::mem::replace(&mut group, Vec::with_capacity(GROUP)));
                }
            }
            result.macroblocks.push(Macroblock { modes: best.modes.clone(), levels: best.levels.clone() });
        }
        result
    }
}

fn last_row<const N: usize>(pixels: &[u8]) -> [u8; N] {
    *pixels.last_chunk().expect("a macroblock has several rows")
}

/// Vectors of the last frame at the same place, and right and below where the current frame has none yet
fn vectors_before(before: &[Macroblock], size: &Size, column: usize, row: usize) -> [Mv; 3] {
    [(0, 0), (1, 0), (0, 1)].map(|(x, y)| {
        let (column, row) = ((column + x).min(size.columns - 1), (row + y).min(size.rows - 1));
        before.get(row * size.columns + column).map_or(Mv::ZERO, |macroblock| macroblock.modes.mvs[0])
    })
}

/// Copies a macroblock into its row.
fn store(from: &Picture, to: &mut Picture, column: usize) {
    for (from, to) in from.planes.iter().zip(to.macroblock(column, 0)) {
        for (from, to) in from.data.chunks_exact(from.width).zip(to.data.chunks_mut(to.stride)) {
            to[..from.len()].copy_from_slice(from);
        }
    }
}
