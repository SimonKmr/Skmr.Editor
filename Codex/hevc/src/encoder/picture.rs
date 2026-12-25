//! Encodes one picture with several threads.
//!
//! First every row of CTUs is decided by one thread, which follows the thread of the row above with a distance of two CTUs. When a row
//! is finished its edges are filtered. Then the last filter is chosen, and the rows are written.

use super::bits::escape;
use super::cabac::{Sink, Writer};
use super::decide::{Coder, Original, Prices, Scratch, Task};
use super::headers::CTB;
use super::reference::Reference;
use super::row::{Below, Board, RowData, UNITS};
use super::sao::Chooser;
use super::syntax::{self, Tree};
use super::Effort;
use crate::contexts::Contexts;
use crate::motion::Rules;
use crate::picture::{Picture, Pool};
use crate::pps::Params;
use crate::slice::Header;
use crate::work::{self, Ctb, Job, Sao, Segment, Work};
use codex_common::{Error, Result};
use std::sync::atomic::{AtomicUsize, Ordering};
use std::sync::{Arc, Mutex, MutexGuard};

/// What is wanted for a picture
pub struct Order<'a> {
    pub original: &'a Original,
    pub poc: i32,
    /// The slice, without the decision about SAO
    pub header: Header,
    /// Both parts of `header.short_term` with the pictures that are used, one after the other
    pub references: Vec<Arc<Reference>>,
    /// For every block of 16x16, if they are different
    pub qps: Option<Vec<i8>>,
    pub price_factor: f64,
    pub effort: Effort,
}

/// The result, which is not a complete NAL unit yet
pub struct Coded {
    pub header: Header,
    /// The rows of CTUs one after the other
    pub data: Vec<u8>,
    pub sizes: Vec<usize>,
    pub picture: Arc<Picture>,
}

/// Memory and threads that are used for all pictures
pub struct PictureEncoder {
    params: Arc<Params>,
    rows: Vec<Mutex<RowData>>,
    scratches: Vec<Scratch>,
    work: Work,
    pool: Arc<Pool>,
}

/// Rows of which the edges are filtered one after the other, while others are still decided
struct Filter<'a> {
    work: &'a mut Work,
    is_ready: Vec<bool>,
    next: usize,
}

fn lock<T>(mutex: &Mutex<T>) -> MutexGuard<'_, T> {
    mutex.lock().unwrap_or_else(|error| error.into_inner())
}

impl PictureEncoder {
    pub fn new(params: Arc<Params>, threads: usize) -> Self {
        let sps = &params.sps;
        PictureEncoder {
            rows: (0..sps.height_ctb).map(|_| Mutex::new(RowData::new(sps.width))).collect(),
            scratches: (0..threads.clamp(1, sps.height_ctb)).map(|_| Scratch::default()).collect(),
            work: Work::default(),
            pool: Pool::new(),
            params,
        }
    }

    pub fn threads(&self) -> usize {
        self.scratches.len()
    }

    pub fn encode(&mut self, order: Order) -> Result<Coded> {
        let sps = self.params.sps.clone();
        let picture = Arc::new(Picture::new(order.poc, sps.clone(), false, 0));
        let mut header = order.header;
        header.sao = [true; 3];
        let lists = Arc::new(super::reference_lists(&header));
        let mut job = Job {
            picture: picture.clone(),
            params: self.params.clone(),
            references: order.references.iter().map(|reference| work::Reference { picture: reference.picture.clone(), is_long_term: false }).collect(),
            segments: vec![Segment { header: Arc::new(header.clone()), address: 0, is_dependent: false, lists: lists.clone(), data: Vec::new(), start: 0 }],
            pool: self.pool.clone(),
            error: None,
        };
        let is_low_delay = lists.iter().flatten().all(|&id| order.references[id as usize].picture.poc <= order.poc);
        let min_qp = -6 * (sps.bit_depth as i32 - 8);
        let prices: Vec<Prices> = (min_qp..=51).map(|qp| Prices::new(qp, sps.bit_depth, order.price_factor)).collect();
        let task = Task {
            rules: Rules { job: &job, header: &header, lists: &lists, is_low_delay },
            references: &order.references,
            original: order.original,
            bit_depth: sps.bit_depth,
            prices: &prices,
            min_qp,
            qps: order.qps.as_deref(),
            qp: header.qp,
            effort: order.effort,
        };
        self.work.start(&job);
        self.decide(&task)?;
        let own_price = prices[(header.qp - min_qp) as usize];
        self.choose_sao(&task, &own_price)?;
        let used = |components: std::ops::Range<usize>| self.work.ctbs.iter().any(|ctb| ctb.sao[components.clone()].iter().any(|sao| *sao != Sao::Off));
        let (has_luma, has_chroma) = (used(0..1), used(1..3));
        header.sao = [has_luma, has_chroma, has_chroma];
        job.segments[0].header = Arc::new(header.clone());
        let rows = self.write(&job, &header)?;
        job.picture.finish(Ok(None), &self.pool);

        let mut data = Vec::with_capacity(rows.iter().map(|row| row.len() + row.len() / 64 + 1).sum());
        let mut sizes = Vec::with_capacity(rows.len());
        for row in rows {
            let start = data.len();
            // Every row ends with a byte that is not 0
            escape(&row, &mut data);
            sizes.push(data.len() - start);
        }
        Ok(Coded { header, data, sizes, picture })
    }

    fn decide(&mut self, task: &Task) -> Result<()> {
        let sps = &self.params.sps;
        let (w, h) = (sps.width_ctb, sps.height_ctb);
        let board: Board<Below> = Board::new(w * h);
        let next = AtomicUsize::new(0);
        let filter = Mutex::new(Filter { work: &mut self.work, is_ready: vec![false; h], next: 0 });
        let rows = &self.rows;
        let header = task.rules.header;
        let fresh = Contexts::new(header.kind, false, header.qp);
        run(&mut self.scratches, |scratch| {
            let _guard = board.guard();
            loop {
                let y = next.fetch_add(1, Ordering::Relaxed);
                if y >= h {
                    return;
                }
                let mut row = lock(&rows[y]);
                let mut coder = Coder::new(task, &mut row, scratch, fresh.clone(), y * CTB);
                for x in 0..w {
                    if y > 0 {
                        for other in if x == 0 { 0 } else { x + 1 }..(x + 2).min(w) {
                            let Some(below) = board.get((y - 1) * w + other) else { return };
                            coder.row.enter(other, below);
                            if let (0, Some(contexts)) = (x, &below.contexts) {
                                coder.contexts = contexts.clone();
                            }
                        }
                    }
                    coder.ctu(x);
                    let contexts = (x == 1).then_some(&coder.contexts);
                    board.set(y * w + x, coder.row.leave(x, contexts));
                }
                lock(&filter).add(task.rules.job, y, &row);
            }
        })
    }

    fn choose_sao(&mut self, task: &Task, prices: &Prices) -> Result<()> {
        let sps = &self.params.sps;
        let (w, h) = (sps.width_ctb, sps.height_ctb);
        let board: Board<[Sao; 3]> = Board::new(w * h);
        if task.effort.sao {
            let next = AtomicUsize::new(0);
            let header = task.rules.header;
            let contexts = Contexts::new(header.kind, false, header.qp);
            let chooser = Chooser { work: &self.work, original: task.original, header, contexts: &contexts, bit_depth: task.bit_depth };
            run(&mut self.scratches, |_| {
                let _guard = board.guard();
                loop {
                    let y = next.fetch_add(1, Ordering::Relaxed);
                    if y >= h {
                        return;
                    }
                    let mut left: Option<[Sao; 3]> = None;
                    for x in 0..w {
                        let above = if y > 0 { board.get((y - 1) * w + x) } else { None };
                        let own = chooser.choose(x, y, prices, left.as_ref(), above);
                        board.set(y * w + x, own);
                        left = Some(own);
                    }
                }
            })?;
            for (address, ctb) in self.work.ctbs.iter_mut().enumerate() {
                ctb.sao = *board.get(address).ok_or(FAILED)?;
            }
        }
        Ok(())
    }

    /// Applies the last filter and returns the data of the rows.
    fn write(&mut self, job: &Job, header: &Header) -> Result<Vec<Vec<u8>>> {
        let sps = &*self.params.sps;
        let (w, h) = (sps.width_ctb, sps.height_ctb);
        let (rows, pool, work) = (&self.rows, &self.pool, &self.work);
        let states: Board<Contexts> = Board::new(h);
        let out = Mutex::new(vec![Vec::new(); h]);
        let next = AtomicUsize::new(0);
        let fresh = Contexts::new(header.kind, false, header.qp);
        run(&mut self.scratches, |_| {
            let _guard = states.guard();
            loop {
                let y = next.fetch_add(1, Ordering::Relaxed);
                if y >= h {
                    return;
                }
                let contexts = if y > 0 && w > 1 { states.get(y - 1) } else { Some(&fresh) };
                let Some(contexts) = contexts else { return };
                let mut writer = Writer::new(contexts.clone());
                let data = lock(&rows[y]);
                for x in 0..w {
                    if header.sao[0] || header.sao[1] {
                        let sao = |address: usize| &work.ctbs[address].sao;
                        let address = y * w + x;
                        let left = (x > 0).then(|| sao(address - 1));
                        let above = (y > 0).then(|| sao(address - w));
                        syntax::sao(&mut writer, header, sps.bit_depth, sao(address), left, above);
                    }
                    let end = (sps.width - x * CTB, sps.height - y * CTB);
                    Tree { header, row: &data, ctu: x, has_above: y > 0, end }.write(&mut writer);
                    if x == 1 {
                        states.set(y, writer.contexts.clone());
                    }
                    let is_last = x + 1 == w;
                    writer.terminate(is_last && y + 1 == h);
                    if is_last && y + 1 < h {
                        writer.terminate(true);
                    }
                }
                lock(&out)[y] = writer.finish();
                drop(data);
                let mut row = pool.row(sps, y);
                work.sao_row(job, y, &mut row);
                work.old_motion(job, y, &mut row);
                job.picture.publish(y, Arc::new(row));
            }
        })?;
        Ok(out.into_inner().unwrap_or_else(|error| error.into_inner()))
    }
}

impl Filter<'_> {
    /// Copies a row, and filters the edges of all rows that are complete.
    fn add(&mut self, job: &Job, y: usize, row: &RowData) {
        let sps = &*job.params.sps;
        let work = &mut *self.work;
        for i in 0..3 {
            let stride = work.stride[i];
            let size = if i == 0 { CTB } else { CTB / 2 };
            let to = &mut work.planes[i][y * size * stride..];
            let count = to.len().min(size * stride);
            to[..count].copy_from_slice(&row.planes[i][stride..stride + count]);
        }
        let start = y * UNITS * work.units;
        let count = (work.info.len() - start).min(UNITS * work.units);
        work.info[start..start + count].copy_from_slice(&row.info[work.units..work.units + count]);
        work.motion[start..start + count].copy_from_slice(&row.motion[work.units..work.units + count]);
        for (x, ctu) in row.ctus.iter().enumerate() {
            work.ctbs[y * sps.width_ctb + x] = Ctb { segment: 1, ..Ctb::default() };
            for i in 0..64 {
                let (dx, dy) = (x * 8 + i % 8, y * 8 + i / 8);
                let cu = &ctu.cus[i];
                let size = cu.size() / 8;
                // The other entries are old ones.
                if dx < work.blocks && dy * 8 < sps.height && is_origin(row, x, i) {
                    for line in dy..dy + size {
                        work.qp[line * work.blocks + dx..][..size].fill(cu.qp);
                    }
                }
            }
        }
        self.is_ready[y] = true;
        while self.next < self.is_ready.len() && self.is_ready[self.next] {
            work.deblock_row(job, self.next);
            self.next += 1;
        }
    }
}

/// Whether a coding block begins at a block of 8x8.
fn is_origin(row: &RowData, ctu: usize, index: usize) -> bool {
    let (x, y) = (index % 8 * 8, index / 8 * 8);
    let size = CTB >> row.depth[row.unit(ctu * CTB + x, y as isize)];
    x % size == 0 && y % size == 0
}

const FAILED: Error = Error::Invalid("the encoder has failed");

/// Calls the function in one thread for every memory.
fn run(scratches: &mut [Scratch], function: impl Fn(&mut Scratch) + Sync) -> Result<()> {
    if let [single] = scratches {
        function(single);
        return Ok(());
    }
    let function = &function;
    std::thread::scope(|scope| {
        let threads: Vec<_> = scratches.iter_mut().map(|scratch| scope.spawn(move || function(scratch))).collect();
        threads.into_iter().map(|thread| thread.join().map_err(|_| FAILED)).fold(Ok(()), Result::and)
    })
}
