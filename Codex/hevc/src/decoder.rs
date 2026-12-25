//! From NAL units to pictures in the order in which they are shown.

use crate::bits::{unescape, Bits};
use crate::dpb::Dpb;
use crate::nal::{self, Format, Kind};
use crate::picture::{Picture, Pool};
use crate::pps::{Params, Pps};
use crate::slice::{self, Header};
use crate::sps::Sps;
use crate::work::{Job, Reference, Segment};
use crate::workers::Workers;
use codex_common::{Decoder, Error, Frame, Result};
use std::collections::VecDeque;
use std::sync::Arc;

/// Decoder for H.265. `decode` takes one access unit, that is one picture with everything that belongs to it.
///
/// Several pictures are decoded at the same time, therefore they are returned later than necessary by the number of threads.
/// Pictures that are damaged are not returned, `decode` returns an error instead of them.
pub struct HevcDecoder {
    format: Format,
    sps: [Option<(Vec<u8>, Arc<Sps>)>; 16],
    pps: [Option<(Vec<u8>, Arc<Pps>)>; 64],
    params: Option<Arc<Params>>,
    dpb: Dpb,
    pool: Arc<Pool>,
    workers: Workers,
    current: Option<Current>,
    /// The next picture has to be a keyframe
    is_start: bool,
    /// Leading pictures refer to pictures before the keyframe, which do not exist
    is_rasl_skipped: bool,
    /// The rest of the current picture is ignored
    is_skipping: bool,
    count: u64,
    ready: VecDeque<Arc<Frame>>,
    error: Option<Error>,
}

/// The picture whose slices are being collected
struct Current {
    job: Job,
    kind: Kind,
}

impl Default for HevcDecoder {
    fn default() -> Self {
        Self::new()
    }
}

impl HevcDecoder {
    /// For data with start codes (Annex B). Uses as many threads as the processor has, but not more than 8.
    pub fn new() -> Self {
        Self::with_threads(std::thread::available_parallelism().map_or(1, |count| count.get().min(8)))
    }

    /// With one thread every picture is finished when `decode` returns.
    pub fn with_threads(count: usize) -> Self {
        HevcDecoder {
            format: Format::AnnexB,
            sps: std::array::from_fn(|_| None),
            pps: std::array::from_fn(|_| None),
            params: None,
            dpb: Dpb::default(),
            pool: Pool::new(),
            workers: Workers::new(count.clamp(1, 32)),
            current: None,
            is_start: true,
            is_rasl_skipped: false,
            is_skipping: false,
            count: 0,
            ready: VecDeque::new(),
            error: None,
        }
    }

    /// For the samples of MP4 and MOV. Takes the content of the hvcC box, without its size and name.
    /// From now on every NAL unit has its length before it instead of a start code.
    pub fn set_config(&mut self, hvcc: &[u8]) -> Result<()> {
        let (format, nals) = nal::parse_config(hvcc)?;
        self.format = format;
        for nal in nals {
            self.nal(nal, 0)?;
        }
        Ok(())
    }

    fn nal(&mut self, nal: &[u8], timestamp: i64) -> Result<()> {
        let &[first, second, ref payload @ ..] = nal else {
            return Err(Error::Invalid("a NAL unit is too short"));
        };
        let layer = (first & 1) << 5 | second >> 3;
        let temporal_id = (second & 7).saturating_sub(1);
        if layer != 0 {
            return Ok(());
        }
        match first >> 1 & 63 {
            kind @ (0..=9 | 16..=21) => {
                let result = self.slice(nal, Kind(kind), temporal_id, timestamp);
                if let (Err(error), Some(current)) = (&result, &mut self.current) {
                    current.job.error.get_or_insert(error.clone());
                }
                result
            }
            nal::SPS => {
                let data = unescape(payload);
                let sps = Sps::parse(&data).inspect_err(|error| {
                    // An older set with the same number does not belong to the next pictures.
                    if let (Error::Unsupported(_), Some(id)) = (error, Sps::read_id(&data)) {
                        self.sps[id as usize] = None;
                    }
                })?;
                let place = &mut self.sps[sps.id as usize];
                if place.as_ref().is_none_or(|(old, _)| *old != data) {
                    *place = Some((data, Arc::new(sps)));
                }
                Ok(())
            }
            nal::PPS => {
                let data = unescape(payload);
                let pps = Pps::parse(&data).inspect_err(|error| {
                    if let (Error::Unsupported(_), Some(id)) = (error, Pps::read_id(&data)) {
                        self.pps[id as usize] = None;
                    }
                })?;
                let place = &mut self.pps[pps.id as usize];
                if place.as_ref().is_none_or(|(old, _)| *old != data) {
                    *place = Some((data, Arc::new(pps)));
                }
                Ok(())
            }
            nal::END_OF_SEQUENCE | nal::END_OF_STREAM => {
                self.submit();
                self.is_start = true;
                Ok(())
            }
            // The VPS contains nothing that is needed for one layer. The rest are additional information and types for later versions.
            _ => Ok(()),
        }
    }

    fn slice(&mut self, nal: &[u8], kind: Kind, temporal_id: u8, timestamp: i64) -> Result<()> {
        let data = unescape(&nal[2..]);
        let mut bits = Bits::new(&data);
        let start = slice::parse_start(&mut bits, kind)?;
        if start.is_first {
            self.submit();
            self.is_skipping = false;
        } else if self.is_skipping {
            return Ok(());
        }
        let params = if start.is_first {
            let old = self.params.clone();
            let params = self.activate(start.pps_id)?;
            // A different video begins here if two of them were joined, and its pictures have nothing to do with the ones before.
            if kind.is_irap() && old.is_some_and(|old| !Arc::ptr_eq(&old.sps, &params.sps)) {
                self.is_start = true;
            }
            params
        } else {
            let current = self.current.as_ref().ok_or(Error::Invalid("the first slice of a picture is missing"))?;
            if current.kind != kind || current.job.params.pps.id != start.pps_id {
                return Err(Error::Invalid("slices do not belong together"));
            }
            current.job.params.clone()
        };
        let previous = self.current.as_ref().and_then(|current| current.job.segments.last()).map(|segment| segment.header.clone());
        let (header, address, is_dependent) = slice::parse(&mut bits, kind, start.is_first, &params, previous.as_deref())?;
        if start.is_first {
            self.begin(&header, params, kind, temporal_id, start.no_output_of_prior, timestamp)?;
        }
        let Some(current) = &mut self.current else {
            return Ok(());
        };
        let start = bits.byte_pos();
        let job = &mut current.job;
        let lists = Arc::new([list(&header, 0, &job.references)?, list(&header, 1, &job.references)?]);
        job.segments.push(Segment { header: Arc::new(header), address, is_dependent, lists, data, start });
        Ok(())
    }

    fn activate(&mut self, pps_id: u32) -> Result<Arc<Params>> {
        const MISSING: Error = Error::Invalid("a parameter set is missing");
        let (_, pps) = self.pps[pps_id as usize].as_ref().ok_or(MISSING)?;
        let (_, sps) = self.sps[pps.sps_id as usize].as_ref().ok_or(MISSING)?;
        if let Some(params) = &self.params {
            if Arc::ptr_eq(&params.sps, sps) && Arc::ptr_eq(&params.pps, pps) {
                return Ok(params.clone());
            }
        }
        let params = Arc::new(Params::new(sps.clone(), pps.clone())?);
        self.params = Some(params.clone());
        Ok(params)
    }

    fn begin(&mut self, header: &Header, params: Arc<Params>, kind: Kind, temporal_id: u8, no_output_of_prior: bool, timestamp: i64) -> Result<()> {
        let is_start = kind.is_irap() && (self.is_start || kind.is_idr() || kind.is_bla());
        if self.is_start && !is_start {
            self.is_skipping = true;
            return Err(Error::Invalid("the video does not begin with a keyframe"));
        }
        if kind.is_irap() {
            self.is_rasl_skipped = is_start;
        }
        if kind.is_rasl() && self.is_rasl_skipped {
            self.is_skipping = true;
            return Ok(());
        }
        let sps = &params.sps;
        let poc = self.dpb.poc(header, sps, kind, temporal_id, is_start);
        if is_start {
            // After the end of a sequence everything is shown, although a strict decoder would drop it.
            self.dpb.restart(no_output_of_prior && !self.is_start);
        }
        self.is_start = false;
        let (references, is_missing) = self.dpb.references(header, poc, sps, &self.pool);
        self.dpb.make_space(sps);

        let picture = Arc::new(Picture::new(poc, sps.clone(), header.is_output, timestamp));
        self.count += 1;
        self.dpb.insert(picture.clone(), self.count, sps);
        let error = is_missing.then_some(Error::Invalid("a reference picture is missing"));
        let job = Job { picture, params, references, segments: Vec::new(), pool: self.pool.clone(), error };
        self.current = Some(Current { job, kind });
        Ok(())
    }

    /// Gives the current picture to the threads.
    fn submit(&mut self) {
        if let Some(current) = self.current.take() {
            self.workers.submit(current.job);
        }
    }

    /// Collects the pictures that are at least `delay` pictures old, and waits for them if necessary.
    fn collect(&mut self, delay: u64) {
        while let Some((index, picture)) = self.dpb.output.front() {
            if index + delay > self.count {
                return;
            }
            match picture.result() {
                Ok(frame) => self.ready.extend(frame),
                Err(error) => {
                    self.error.get_or_insert(error);
                }
            }
            self.dpb.output.pop_front();
        }
    }
}

/// Pictures to which the indices of a slice refer, as positions in `references`
fn list(header: &Header, list: usize, references: &[Reference]) -> Result<Vec<u8>> {
    let count = header.ref_count[list];
    if count == 0 {
        return Ok(Vec::new());
    }
    let is_used = |entry: &&(i32, bool)| entry.1;
    let before = header.short_term.before.iter().filter(is_used).count();
    let short = before + header.short_term.after.iter().filter(is_used).count();
    let total = short + header.long_term.iter().filter(|entry| entry.is_used).count();
    if total != references.len() || total == 0 {
        return Err(Error::Invalid("the slices have different reference pictures"));
    }
    let order: Vec<u8> = if list == 0 {
        (0..total as u8).collect()
    } else {
        (before..short).chain(0..before).chain(short..total).map(|i| i as u8).collect()
    };
    Ok(match &header.modifications[list] {
        Some(entries) => entries.iter().map(|&entry| order[entry]).collect(),
        None => (0..count).map(|i| order[i % total]).collect(),
    })
}

impl Decoder for HevcDecoder {
    fn decode(&mut self, data: &[u8], timestamp: i64) -> Result<Vec<Arc<Frame>>> {
        let (nals, result) = nal::split(data, self.format);
        for nal in nals {
            if let Err(error) = self.nal(nal, timestamp) {
                self.error.get_or_insert(error);
            }
        }
        if let Err(error) = result {
            self.error.get_or_insert(error);
        }
        self.submit();
        self.collect(self.workers.delay() as u64);
        match self.error.take() {
            // The frames follow with the next call
            Some(error) => Err(error),
            None => Ok(self.ready.drain(..).collect()),
        }
    }

    /// If there was an error too, it is returned by the next call.
    fn flush(&mut self) -> Result<Vec<Arc<Frame>>> {
        self.submit();
        self.dpb.restart(false);
        self.collect(0);
        self.is_start = true;
        match self.error.take_if(|_| self.ready.is_empty()) {
            Some(error) => Err(error),
            None => Ok(self.ready.drain(..).collect()),
        }
    }

    fn reset(&mut self) {
        self.current = None;
        self.dpb.clear();
        self.ready.clear();
        self.error = None;
        self.is_start = true;
        self.is_skipping = false;
    }
}
