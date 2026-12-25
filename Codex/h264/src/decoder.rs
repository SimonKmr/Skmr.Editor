//! From NAL units to pictures in the order in which they are shown.

use crate::bits::{unescape, Bits};
use crate::dpb::{Dpb, Output, Position};
use crate::lists;
use crate::nal::{self, Format};
use crate::picture::{Picture, Pool};
use crate::pps::{self, Params};
use crate::slice::{self, Header, Marking, SliceType, Structure};
use crate::sps::Sps;
use crate::work::{weave, Job, Slice};
use crate::workers::Workers;
use codex_common::{Decoder, Error, Frame, Result};
use std::collections::VecDeque;
use std::sync::Arc;

/// Decoder for H.264. `decode` takes one access unit, that is one picture with everything that belongs to it. The fields of an
/// interlaced frame can come together or one after the other, and are returned as one frame.
///
/// Several pictures are decoded at the same time, therefore they are returned later than necessary by the number of threads.
/// Pictures that are damaged are not returned, `decode` returns an error instead of them.
///
/// The decoding can begin with every I picture, or where the video marks a recovery point. Pictures after it that are shown before
/// it and can not be decoded are left out without an error.
pub struct H264Decoder {
    format: Format,
    sps: [Option<(Vec<u8>, Arc<Sps>)>; 32],
    pps: Vec<PpsEntry>,
    active: Option<Arc<Sps>>,
    dpb: Dpb,
    pool: Arc<Pool>,
    workers: Workers,
    current: Option<Current>,
    /// Nothing before the next picture can be used
    is_start: bool,
    recovery: Recovery,
    /// Pictures that are shown before this one can refer to pictures from before the start
    start_poc: i32,
    /// After how many pictures everything is right, from the last recovery point in front of a picture
    recovery_count: Option<u32>,
    /// The rest of the current picture is ignored
    is_skipping: bool,
    /// The last picture if it was a field, with its time
    first_field: Option<(Arc<Picture>, i64)>,
    count: u64,
    ready: VecDeque<Arc<Frame>>,
    error: Option<Error>,
}

#[derive(Default, Clone)]
struct PpsEntry {
    data: Vec<u8>,
    /// Together with the sequence parameter set, after it was used
    params: Option<Arc<Params>>,
}

/// From where on all pictures are right, also if their references are missing
#[derive(Clone, Copy, PartialEq, Eq)]
enum Recovery {
    Unknown,
    /// Number of a frame that is still to come
    Frame(u32),
    /// When it is shown
    Poc(i32),
}

/// The picture whose slices are being collected
struct Current {
    job: Job,
    position: Position,
}

impl Default for H264Decoder {
    fn default() -> Self {
        Self::new()
    }
}

impl H264Decoder {
    /// For data with start codes (Annex B). Uses as many threads as the processor has, but not more than 8.
    pub fn new() -> Self {
        Self::with_threads(std::thread::available_parallelism().map_or(1, |count| count.get().min(8)))
    }

    /// With one thread every picture is finished when `decode` returns.
    pub fn with_threads(count: usize) -> Self {
        H264Decoder {
            format: Format::AnnexB,
            sps: std::array::from_fn(|_| None),
            pps: vec![PpsEntry::default(); 256],
            active: None,
            dpb: Dpb::default(),
            pool: Pool::new(),
            workers: Workers::new(count.clamp(1, 32)),
            current: None,
            is_start: true,
            recovery: Recovery::Unknown,
            start_poc: i32::MIN,
            recovery_count: None,
            is_skipping: false,
            first_field: None,
            count: 0,
            ready: VecDeque::new(),
            error: None,
        }
    }

    /// For the samples of MP4 and MOV. Takes the content of the avcC box, without its size and name.
    /// From now on every NAL unit has its length before it instead of a start code.
    pub fn set_config(&mut self, avcc: &[u8]) -> Result<()> {
        let (format, nals) = nal::parse_config(avcc)?;
        self.format = format;
        for nal in nals {
            self.nal(nal, 0)?;
        }
        Ok(())
    }

    fn nal(&mut self, nal: &[u8], timestamp: i64) -> Result<()> {
        let Some((&first, payload)) = nal.split_first() else {
            return Ok(());
        };
        match first & 31 {
            kind @ (nal::SLICE | nal::IDR) => {
                let result = self.slice(payload, kind == nal::IDR, first >> 5 & 3 != 0, timestamp);
                if let (Err(error), Some(current)) = (&result, &mut self.current) {
                    current.job.error.get_or_insert(error.clone());
                }
                result
            }
            nal::PARTITION_A..=nal::PARTITION_C => Err(Error::Unsupported("data partitioning")),
            nal::SEI => {
                if let Some(count) = recovery_point(&unescape(payload)) {
                    // It belongs to the next picture
                    self.submit();
                    self.recovery_count = Some(count);
                }
                Ok(())
            }
            nal::SPS => {
                let data = unescape(payload);
                let (id, new, result) = match Sps::parse(&data) {
                    Ok(sps) => (Some(sps.id), Some(Arc::new(sps)), Ok(())),
                    // An older set with the same number does not belong to the next pictures.
                    Err(error @ Error::Unsupported(_)) => (Sps::read_id(&data), None, Err(error)),
                    Err(error) => (None, None, Err(error)),
                };
                if let Some(id) = id {
                    let place = &mut self.sps[id as usize];
                    if place.as_ref().is_none_or(|(old, _)| *old != data) {
                        *place = new.map(|sps| (data, sps));
                        for entry in &mut self.pps {
                            entry.params.take_if(|params| params.sps.id == id);
                        }
                    }
                }
                result
            }
            nal::PPS => {
                let data = unescape(payload);
                let (id, _) = pps::read_ids(&data)?;
                let entry = &mut self.pps[id as usize];
                if entry.data != data {
                    *entry = PpsEntry { data, params: None };
                }
                Ok(())
            }
            nal::END_OF_SEQUENCE | nal::END_OF_STREAM => {
                self.submit();
                self.is_start = true;
                Ok(())
            }
            // Additional information, and types for several layers or views
            _ => Ok(()),
        }
    }

    fn slice(&mut self, payload: &[u8], is_idr: bool, is_reference: bool, timestamp: i64) -> Result<()> {
        let data = unescape(payload);
        let params = self.params(slice::read_pps_id(&data)?)?;
        let mut bits = Bits::new(&data);
        let header = slice::parse(&mut bits, is_idr, is_reference, &params)?;
        if header.is_redundant {
            return Ok(());
        }
        let is_new = self.current.as_ref().is_none_or(|current| is_new_picture(&current.job.slices[0].header, &header));
        if is_new {
            if self.is_skipping && self.current.is_none() {
                return Ok(());
            }
            self.submit();
            self.begin(&header, &params, timestamp)?;
        }
        let Some(current) = &mut self.current else {
            return Ok(());
        };
        if !Arc::ptr_eq(&current.job.picture.sps, &params.sps) {
            return Err(Error::Invalid("slices do not belong together"));
        }
        let poc = match header.structure {
            Structure::Frame => current.job.poc[0].min(current.job.poc[1]),
            structure => current.job.poc[structure.parity()],
        };
        let lists = lists::build(&self.dpb, &header, &params.sps, poc);
        let start = bits.bit_pos();
        current.job.slices.push(Slice { header, params, lists, data, start });
        Ok(())
    }

    fn params(&mut self, pps_id: u32) -> Result<Arc<Params>> {
        const MISSING: Error = Error::Invalid("a parameter set is missing");
        let entry = &mut self.pps[pps_id as usize];
        if let Some(params) = &entry.params {
            return Ok(params.clone());
        }
        if entry.data.is_empty() {
            return Err(MISSING);
        }
        let (_, sps_id) = pps::read_ids(&entry.data)?;
        let (_, sps) = self.sps[sps_id as usize].as_ref().ok_or(MISSING)?;
        let params = Arc::new(Params::new(sps.clone(), &entry.data)?);
        entry.params = Some(params.clone());
        Ok(params)
    }

    fn begin(&mut self, header: &Header, params: &Params, timestamp: i64) -> Result<()> {
        let sps = &params.sps;
        let recovery_count = self.recovery_count.take();
        let is_entry = header.is_idr || header.kind == SliceType::I || recovery_count.is_some();
        // A different video begins here if two of them were joined, and its pictures have nothing to do with the ones before.
        if let Some(old) = self.active.as_ref().filter(|old| !Arc::ptr_eq(old, sps)) {
            self.is_start |= is_entry || !old.is_same_format(sps);
        }
        if self.is_start && !is_entry {
            self.is_skipping = true;
            return Err(Error::Invalid("the video does not begin with a keyframe"));
        }
        self.active = Some(sps.clone());
        let is_start = std::mem::take(&mut self.is_start);
        let position = self.dpb.begin(header, sps, is_start, &self.pool);
        let poc = match header.structure {
            Structure::Frame => position.poc[0].min(position.poc[1]),
            structure => position.poc[structure.parity()],
        };
        if is_start || header.is_idr {
            self.start_poc = if header.is_idr { i32::MIN } else { poc };
        }
        if is_start || header.is_idr || position.has_gap {
            self.recovery = Recovery::Unknown;
        }
        let numbers = 1 << sps.log2_max_frame_num;
        match (recovery_count, self.recovery) {
            (None, _) => {}
            (Some(0), _) => self.recovery = Recovery::Poc(poc),
            // The next refresh can begin before this one is finished, then the first one counts.
            (Some(_), Recovery::Poc(_)) => {}
            (Some(count), Recovery::Frame(frame)) if frame.wrapping_sub(header.frame_num) % numbers <= count => {}
            (Some(count), _) => self.recovery = Recovery::Frame(header.frame_num.wrapping_add(count) % numbers),
        }
        if self.recovery == Recovery::Frame(header.frame_num) {
            // Not before pictures that were already decoded, otherwise one of them would be missing in between.
            self.recovery = Recovery::Poc(poc.max(self.start_poc));
        }
        let is_waiting = matches!(self.recovery, Recovery::Frame(_));
        if is_waiting && self.start_poc != i32::MIN {
            self.start_poc = self.start_poc.max(poc.saturating_add(1));
        }
        let is_leading = poc < self.start_poc;
        let picture = Arc::new(Picture::new(sps.clone(), header.structure, is_leading));
        let first_field = self.first_field.take().filter(|_| position.is_second_field);
        let job = Job {
            picture,
            poc: position.poc,
            is_reference: header.is_reference,
            references: self.dpb.references(sps, &self.pool),
            slices: Vec::new(),
            pool: self.pool.clone(),
            timestamp: first_field.as_ref().map_or(timestamp, |(_, timestamp)| *timestamp),
            first_field: first_field.map(|(picture, _)| picture),
            error: None,
            is_recovered: matches!(self.recovery, Recovery::Poc(first) if poc >= first),
        };
        self.current = Some(Current { job, position });
        Ok(())
    }

    /// Gives the current picture to the threads.
    fn submit(&mut self) {
        let Some(Current { job, position }) = self.current.take() else {
            return;
        };
        let Some(slice) = job.slices.first() else {
            // Not even the first slice could be used, then the picture is finished with an error by the thread.
            self.workers.submit(job);
            return;
        };
        self.count += 1;
        let header = &slice.header;
        self.dpb.end(header, position, &job.picture, self.count, job.timestamp, &job.picture.sps);
        if header.marking.as_ref().is_some_and(|commands| commands.contains(&Marking::ForgetAll)) {
            // The numbers begin again
            self.start_poc = i32::MIN;
            if matches!(self.recovery, Recovery::Poc(_)) {
                self.recovery = Recovery::Poc(i32::MIN);
            }
        }
        if header.structure.is_field() && !position.is_second_field {
            self.first_field = Some((job.picture.clone(), job.timestamp));
        }
        self.workers.submit(job);
    }

    /// Collects the pictures that are at least `delay` pictures old, and waits for them if necessary.
    fn collect(&mut self, delay: u64) {
        while let Some(output) = self.dpb.output.pop_front() {
            if output.index + delay > self.count {
                self.dpb.output.push_front(output);
                return;
            }
            match finished(&output) {
                Ok(frame) => self.ready.extend(frame),
                Err(error) => {
                    self.error.get_or_insert(error);
                }
            }
        }
    }
}

/// Waits for a frame. There is none if it can not be decoded because of the start.
fn finished(output: &Output) -> Result<Option<Arc<Frame>>> {
    let mut frame = None;
    for picture in output.pictures.iter().flatten() {
        let outcome = picture.outcome();
        if outcome.is_missing {
            return if picture.is_leading { Ok(None) } else { Err(Error::Invalid("a reference picture is missing")) };
        }
        if let Some(error) = &outcome.error {
            return Err(error.clone());
        }
        frame = frame.or(outcome.frame.clone());
    }
    match (&output.pictures, output.is_field_pair) {
        // Only one field exists
        ([Some(field), None] | [None, Some(field)], true) => Ok(Some(Arc::new(weave([field, field], output.timestamp)))),
        _ => Ok(frame),
    }
}

/// Whether a slice belongs to another picture than the one before, chapter 7.4.1.2.4
fn is_new_picture(old: &Header, new: &Header) -> bool {
    old.frame_num != new.frame_num
        || old.structure != new.structure
        || old.is_reference != new.is_reference
        || old.is_idr != new.is_idr
        || old.idr_id != new.idr_id
        || old.poc_lsb != new.poc_lsb
        || old.poc_delta != new.poc_delta
}

/// Number of frames until everything is right if the decoding begins here
fn recovery_point(sei: &[u8]) -> Option<u32> {
    let mut rest = sei;
    // The last byte only marks the end.
    while rest.len() > 2 {
        let mut number = || {
            let count = rest.iter().take_while(|&&byte| byte == 255).count();
            let last = *rest.get(count)?;
            rest = &rest[count + 1..];
            Some(count * 255 + last as usize)
        };
        let (kind, size) = (number()?, number()?);
        if kind == 6 {
            return Some(Bits::new(rest).ue()).filter(|&count| count < 1 << 16);
        }
        rest = rest.get(size..)?;
    }
    None
}

impl Decoder for H264Decoder {
    fn decode(&mut self, data: &[u8], timestamp: i64) -> Result<Vec<Arc<Frame>>> {
        self.is_skipping = false;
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
        self.dpb.finish();
        self.collect(0);
        self.is_start = true;
        match self.error.take_if(|_| self.ready.is_empty()) {
            Some(error) => Err(error),
            None => Ok(self.ready.drain(..).collect()),
        }
    }

    fn reset(&mut self) {
        self.current = None;
        self.dpb = Dpb::default();
        self.first_field = None;
        self.ready.clear();
        self.error = None;
        self.is_start = true;
        self.is_skipping = false;
        self.recovery_count = None;
    }
}
