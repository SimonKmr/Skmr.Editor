//! Interpolation between samples with filters of 8 values.

/// Samples from 3 columns and 3 rows before the block
pub struct Source<'a> {
    pub data: &'a [u16],
    pub stride: usize,
}

/// What has to be calculated, and where the result is stored
pub struct Job<'a, 'b> {
    pub rows: &'a mut [&'b mut [u16]],
    pub column: usize,
    pub width: usize,
    /// For every 1/16 of a sample
    pub kernels: &'static [[i16; 8]; 16],
    pub fraction: (usize, usize),
    /// The result is the average with what is there already.
    pub is_second: bool,
    pub max: i32,
}

const MAX_ROWS: usize = 2 * 64 + 8;

pub fn convolve(job: Job, source: Source) {
    let rows = job.rows.len() + 7;
    convolve_scaled(job, source, (16, 16), rows);
}

/// `steps` are the distances of samples in the source, in units of 1/16.
pub fn convolve_scaled(job: Job, source: Source, steps: (usize, usize), source_rows: usize) {
    let mut middle = [[0u16; 64]; MAX_ROWS];
    let filter = |samples: [u16; 8], kernel: &[i16; 8]| {
        let sum: i32 = samples.iter().zip(kernel).map(|(&sample, &factor)| sample as i32 * factor as i32).sum();
        ((sum + 64) >> 7).clamp(0, job.max) as u16
    };
    for (to, from) in middle.iter_mut().zip(source.data.chunks(source.stride)).take(source_rows) {
        for (i, to) in to[..job.width].iter_mut().enumerate() {
            let position = job.fraction.0 + steps.0 * i;
            let samples = from[position >> 4..][..8].try_into().unwrap();
            *to = filter(samples, &job.kernels[position & 15]);
        }
    }
    for (i, row) in job.rows.iter_mut().enumerate() {
        let position = job.fraction.1 + steps.1 * i;
        let from: &[_; 8] = middle[position >> 4..][..8].try_into().unwrap();
        let kernel = &job.kernels[position & 15];
        for (x, to) in row[job.column..][..job.width].iter_mut().enumerate() {
            let value = filter(from.map(|row| row[x]), kernel);
            *to = if job.is_second { (*to + value + 1) >> 1 } else { value };
        }
    }
}
