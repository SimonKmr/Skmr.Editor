//! Threads that decode one picture each. A picture waits for the rows of its references that it needs.

use crate::inter::Buffers;
use crate::macroblock;
use crate::picture::{Outcome, Picture};
use crate::work::{Job, Work};
use codex_common::{Error, Result};
use std::collections::VecDeque;
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::sync::mpsc::{channel, Receiver, Sender};
use std::sync::{Arc, Mutex};
use std::thread::JoinHandle;

/// What a thread keeps from one picture to the next
#[derive(Default)]
pub struct State {
    work: Work,
    buffers: Buffers,
}

pub enum Workers {
    /// Pictures are decoded immediately
    Single(Box<State>),
    Threads(Pipeline),
}

pub struct Pipeline {
    sender: Option<Sender<Job>>,
    threads: Vec<JoinHandle<()>>,
    running: VecDeque<Arc<Picture>>,
}

impl Workers {
    pub fn new(count: usize) -> Self {
        let (sender, receiver) = channel();
        let receiver = Arc::new(Mutex::new(receiver));
        let mut threads = Vec::new();
        if count > 1 {
            for _ in 0..count {
                let receiver = receiver.clone();
                threads.extend(std::thread::Builder::new().name("h264".into()).spawn(move || work(&receiver)));
            }
        }
        if threads.is_empty() {
            return Workers::Single(Box::default());
        }
        Workers::Threads(Pipeline { sender: Some(sender), threads, running: VecDeque::new() })
    }

    /// How many pictures can be decoded at the same time, apart from the current one
    pub fn delay(&self) -> usize {
        match self {
            Workers::Single(_) => 0,
            Workers::Threads(pipeline) => pipeline.threads.len(),
        }
    }

    /// Starts to decode a picture. Waits if there are already enough of them.
    pub fn submit(&mut self, job: Job) {
        match self {
            Workers::Single(work) => run(&job, work),
            Workers::Threads(pipeline) => {
                while pipeline.running.len() > pipeline.threads.len() {
                    if let Some(picture) = pipeline.running.pop_front() {
                        let _ = picture.outcome();
                    }
                }
                pipeline.running.push_back(job.picture.clone());
                if let Some(sender) = &pipeline.sender {
                    // The threads run as long as the sender exists
                    let _ = sender.send(job);
                }
            }
        }
    }
}

impl Drop for Pipeline {
    fn drop(&mut self) {
        self.sender = None;
        for thread in self.threads.drain(..) {
            let _ = thread.join();
        }
    }
}

fn work(receiver: &Mutex<Receiver<Job>>) {
    let mut state = State::default();
    loop {
        let job = match receiver.lock() {
            Ok(receiver) => receiver.recv(),
            Err(_) => return,
        };
        match job {
            Ok(job) => run(&job, &mut state),
            Err(_) => return,
        }
    }
}

fn run(job: &Job, state: &mut State) {
    // Other threads wait for this picture, therefore it is finished in any case.
    let outcome = catch_unwind(AssertUnwindSafe(|| decode(job, state))).unwrap_or_else(|_| {
        *state = State::default();
        Outcome { error: Some(Error::Invalid("the picture could not be decoded")), ..Outcome::default() }
    });
    job.picture.finish(outcome, &job.pool);
}

fn decode(job: &Job, State { work, buffers }: &mut State) -> Outcome {
    work.start(job);
    let mut result: Result<()> = job.error.clone().map_or(Ok(()), Err);
    for number in 0..job.slices.len() {
        result = result.and(macroblock::decode(job, number, work, buffers));
    }
    work.filter(job, false);
    if !work.is_complete(job) {
        result = result.and(Err(Error::Invalid("a part of the picture is missing")));
        work.conceal(job);
    }
    work.outcome(job, result.err())
}
