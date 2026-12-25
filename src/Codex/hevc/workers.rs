//! Threads that decode one picture each. A picture waits for the rows of its references that it needs.

use crate::ctu::{self, Carry};
use crate::picture::Picture;
use crate::work::{Job, Work};
use codex_common::{Error, Frame, Result};
use std::collections::VecDeque;
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::sync::mpsc::{channel, Receiver, Sender};
use std::sync::{Arc, Mutex};
use std::thread::JoinHandle;

pub enum Workers {
    /// Pictures are decoded immediately
    Single(Box<Work>),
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
                threads.extend(std::thread::Builder::new().name("hevc".into()).spawn(move || work(&receiver)));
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
                        let _ = picture.result();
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
    let mut work = Work::default();
    loop {
        let job = match receiver.lock() {
            Ok(receiver) => receiver.recv(),
            Err(_) => return,
        };
        match job {
            Ok(job) => run(&job, &mut work),
            Err(_) => return,
        }
    }
}

fn run(job: &Job, work: &mut Work) {
    // Other threads wait for this picture, therefore it is finished in any case.
    let result = catch_unwind(AssertUnwindSafe(|| decode(job, work))).unwrap_or_else(|_| {
        *work = Work::default();
        Err(Error::Invalid("the picture could not be decoded"))
    });
    job.picture.finish(result, &job.pool);
}

fn decode(job: &Job, work: &mut Work) -> Result<Option<Arc<Frame>>> {
    work.start(job);
    let mut carry = Carry::default();
    let mut result = Ok(());
    for index in 0..job.segments.len() {
        result = result.and(ctu::decode(job, index, work, &mut carry));
    }
    result?;
    if !work.is_complete(&job.params) {
        return Err(Error::Invalid("a part of the picture is missing"));
    }
    match job.error.clone() {
        Some(error) => Err(error),
        None => Ok(work.frame(job)),
    }
}
