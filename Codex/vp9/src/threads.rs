//! Distribution of work.

use std::sync::Mutex;

/// Runs `work` for all jobs and returns the results in the same order.
pub fn run_all<J: Send, R: Send>(jobs: Vec<J>, threads: usize, work: impl Fn(J) -> R + Sync) -> Vec<R> {
    let threads = threads.min(jobs.len());
    if threads <= 1 {
        return jobs.into_iter().map(work).collect();
    }
    let mut results: Vec<Option<R>> = jobs.iter().map(|_| None).collect();
    let queue = Mutex::new(jobs.into_iter().zip(&mut results));
    let run = || loop {
        let next = queue.lock().unwrap().next();
        match next {
            Some((job, result)) => *result = Some(work(job)),
            None => break,
        }
    };
    std::thread::scope(|scope| {
        for _ in 1..threads {
            scope.spawn(run);
        }
        run();
    });
    results.into_iter().flatten().collect()
}
