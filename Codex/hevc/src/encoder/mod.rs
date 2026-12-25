//! Encodes H.265 with the profiles Main and Main 10.

mod bits;
mod cabac;
mod coeffs;
mod container;
mod decide;
mod gop;
mod headers;
mod inter;
mod intra;
mod lookahead;
mod metrics;
mod picture;
mod quantize;
mod rate;
mod reference;
mod row;
mod sao;
mod syntax;
#[cfg(test)]
mod tests;
mod transform;

pub use container::{config_box, length_prefixed};

use crate::nal;
use crate::pps::{Params, Pps};
use crate::slice::{Header, SliceType};
use crate::sps::{ShortTerm, Sps};
use codex_common::{Chroma, Encoder, Error, Frame, Packet, Result};
use decide::Original;
use headers::{Format, LOG2_CB, MAX_MERGE};
use lookahead::{Costs, Small};
use picture::{Order, PictureEncoder};
use rate::RateControl;
use reference::Reference;
use std::collections::VecDeque;
use std::sync::Arc;

/// Areas of this size can have their own QP.
const LOG2_QP_GROUP: usize = 4;

/// How large the encoded video becomes.
#[derive(Clone, Copy, Debug, PartialEq)]
pub enum Rate {
    /// The same quality everywhere. The number is the QP from 0 (best) to 51, useful are about 18 to 35.
    Quality(u8),
    /// Bits per second on average. Difficult parts get more than others.
    Average(u32),
}

/// How much time is spent for making the video smaller.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Speed {
    Best,
    Good,
    Fast,
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Settings {
    pub rate: Rate,
    /// Frames per second, for `Rate::Average` and for the level that is written into the video
    pub frame_rate: f64,
    /// Largest distance between keyframes, there are more of them when the scene changes.
    pub keyframe_interval: u32,
    /// Largest number of pictures (up to 7) that are predicted from earlier and later ones. They make the video smaller, but then the
    /// packets are not in the order in which the pictures are shown. Useful are 0, 1, 3 and 7.
    pub b_frames: u32,
    pub speed: Speed,
    /// 0 for as many as the computer has. The result is always the same.
    pub threads: usize,
}

impl Default for Settings {
    fn default() -> Self {
        Settings { rate: Rate::Quality(28), frame_rate: 30.0, keyframe_interval: 250, b_frames: 3, speed: Speed::Good, threads: 0 }
    }
}

impl Settings {
    fn frame_rate(&self) -> f64 {
        if self.frame_rate > 0.0 { self.frame_rate.min(1000.0) } else { 30.0 }
    }
}

/// TEMPORARY
pub(crate) fn knob(name: &str, default: f64) -> f64 {
    static MAP: std::sync::OnceLock<std::collections::HashMap<String, f64>> = std::sync::OnceLock::new();
    let map = MAP.get_or_init(|| std::env::var("KNOBS").unwrap_or_default().split(',').filter_map(|part| part.split_once('=')).map(|(a, b)| (a.to_string(), b.parse().unwrap())).collect());
    map.get(name).copied().unwrap_or(default)
}

/// How many possibilities are tried
#[derive(Clone, Copy, Debug)]
pub(crate) struct Effort {
    /// Intra modes that are really coded after a rough estimate
    intra_modes: usize,
    /// Intra prediction with blocks of 4x4
    small_intra: bool,
    /// Merge candidates that are really coded
    merges: usize,
    /// Do not search for motion if a merge candidate has no coefficients.
    early_skip: bool,
    /// Try smaller transforms with inter prediction
    split_transform: bool,
    /// Largest distance of the search for motion around the best start, and the number of small steps after it
    range: isize,
    steps: usize,
    references: usize,
    sao: bool,
}

impl Speed {
    fn effort(self) -> Effort {
        let mut effort = self.effort_();
        effort.intra_modes = knob("im", effort.intra_modes as f64) as usize;
        effort.small_intra = knob("si", effort.small_intra as u8 as f64) != 0.0;
        effort.merges = knob("mg", effort.merges as f64) as usize;
        effort.early_skip = knob("es", effort.early_skip as u8 as f64) != 0.0;
        effort.split_transform = knob("st", effort.split_transform as u8 as f64) != 0.0;
        effort.range = knob("range", effort.range as f64) as isize;
        effort.steps = knob("steps", effort.steps as f64) as usize;
        effort.references = knob("refs", effort.references as f64) as usize;
        effort.sao = knob("sao", effort.sao as u8 as f64) != 0.0;
        effort
    }

    fn effort_(self) -> Effort {
        match self {
            Speed::Best => Effort {
                intra_modes: 5,
                small_intra: true,
                merges: 3,
                early_skip: false,
                split_transform: true,
                range: 64,
                steps: 16,
                references: 2,
                sao: true,
            },
            Speed::Good => Effort {
                intra_modes: 3,
                small_intra: true,
                merges: 2,
                early_skip: true,
                split_transform: true,
                range: 32,
                steps: 8,
                references: 2,
                sao: true,
            },
            Speed::Fast => Effort {
                intra_modes: 1,
                small_intra: false,
                merges: 1,
                early_skip: true,
                split_transform: false,
                range: 16,
                steps: 4,
                references: 1,
                sao: true,
            },
        }
    }
}

/// A picture that is not coded yet
struct Input {
    original: Original,
    costs: Costs,
    /// It has nothing to do with the picture before.
    is_new_scene: bool,
    timestamp: i64,
}

struct Stream {
    format: Format,
    /// VPS, SPS and PPS with start codes
    parameter_sets: Vec<u8>,
    encoder: PictureEncoder,
    waiting: VecDeque<Input>,
    /// The last picture that was passed to the encoder
    newest: Option<(Small, Costs)>,
    /// Number of the last coded picture of a group since the keyframe, none before the first one
    last: Option<i32>,
    anchors: Vec<i32>,
    stored: Vec<Arc<Reference>>,
    /// Memory of an old picture
    old: Option<Reference>,
    #[cfg(test)]
    pictures: Vec<(i64, Arc<crate::picture::Picture>)>,
}

/// Encoder for pictures with 4:2:0 and 8 or 10 bits, and with an even width and height.
///
/// Every packet contains one picture with start codes (Annex B), keyframes also with the parameter sets. The packets are in decoding
/// order: with `Settings::b_frames` their timestamps do not always increase.
pub struct HevcEncoder {
    settings: Settings,
    stream: Option<Stream>,
    rate: RateControl,
}

impl HevcEncoder {
    pub fn new(settings: Settings) -> Self {
        HevcEncoder { settings, stream: None, rate: RateControl::new(&settings) }
    }

    fn start(&self, frame: &Frame) -> Result<Stream> {
        let settings = &self.settings;
        let group = settings.b_frames.min(7) as usize + 1;
        let (buffered, reordered) = gop::limits(group, settings.speed.effort().references);
        let format = Format {
            width: frame.width,
            height: frame.height,
            bit_depth: frame.bit_depth,
            color: frame.color,
            buffered,
            reordered,
            has_qp_delta: false,
            bit_rate: if let Rate::Average(bits) = settings.rate { bits as f64 } else { 0.0 },
            frame_rate: settings.frame_rate(),
        };
        let (vps, sps, pps) = (format.vps(), format.sps(), format.pps());
        let mut parameter_sets = Vec::new();
        for (kind, data) in [(nal::VPS, &vps), (nal::SPS, &sps), (nal::PPS, &pps)] {
            bits::start_nal(kind, &mut parameter_sets);
            bits::escape(data, &mut parameter_sets);
        }
        // The same structures as in the decoder, which checks the sizes too
        let params = Arc::new(Params::new(Arc::new(Sps::parse(&sps)?), Arc::new(Pps::parse(&pps)?))?);
        let threads = if settings.threads > 0 { settings.threads } else { std::thread::available_parallelism().map_or(1, |count| count.get()) };
        Ok(Stream {
            format,
            parameter_sets,
            encoder: PictureEncoder::new(params, threads.min(64)),
            waiting: VecDeque::new(),
            newest: None,
            last: None,
            anchors: Vec::new(),
            stored: Vec::new(),
            old: None,
            #[cfg(test)]
            pictures: Vec::new(),
        })
    }

    /// Codes the pictures that are waiting, as far as it is known what they depend on.
    fn code(&mut self, is_end: bool) -> Result<Vec<Packet>> {
        let mut packets = Vec::new();
        let Some(stream) = &mut self.stream else { return Ok(packets) };
        let interval = self.settings.keyframe_interval.clamp(1, 1 << 20) as i32;
        let group = self.settings.b_frames.min(7) as usize + 1;
        loop {
            let last = stream.last;
            let is_key = |(i, input): (usize, &Input)| match last {
                Some(last) => last + 1 + i as i32 >= interval || input.is_new_scene,
                None => true,
            };
            let Some(first) = stream.waiting.front() else { break };
            let pixels = stream.format.width * stream.format.height;
            if is_key((0, first)) {
                let input = stream.waiting.pop_front().ok_or(Error::Invalid("no picture"))?;
                let qp = self.rate.next(input.costs.intra / 4.0, pixels);
                let entry = gop::Entry { poc: 0, layer: 0, is_reference: true, before: vec![], after: vec![], kept: vec![] };
                let packet = stream.picture(&input, &entry, qp - 3.0, &self.settings)?;
                self.rate.add(packet.data.len() as f64 * 8.0, qp);
                packets.push(packet);
                stream.last = Some(0);
                stream.anchors = vec![0];
                continue;
            }
            let found = stream.waiting.iter().enumerate().take(group).position(is_key);
            let count = found.unwrap_or(group.min(stream.waiting.len()));
            if found.is_none() && count < group && !is_end {
                break;
            }
            let inputs: Vec<Input> = stream.waiting.drain(..count).collect();
            let complexity = inputs.iter().map(|input| input.costs.inter).sum::<f64>() / count as f64;
            let qp = self.rate.next(complexity, pixels);
            let start = last.unwrap_or(0);
            for entry in gop::plan(start, count, &stream.anchors, self.settings.speed.effort().references) {
                let input = &inputs[(entry.poc - start - 1) as usize];
                let packet = stream.picture(input, &entry, qp + entry.layer as f64, &self.settings)?;
                self.rate.add(packet.data.len() as f64 * 8.0, qp);
                packets.push(packet);
            }
            let end = start + count as i32;
            stream.last = Some(end);
            stream.anchors.push(end);
            let stored = &stream.stored;
            stream.anchors.retain(|&poc| stored.iter().any(|reference| reference.picture.poc == poc));
        }
        Ok(packets)
    }
}

impl Stream {
    fn picture(&mut self, input: &Input, entry: &gop::Entry, qp: f64, settings: &Settings) -> Result<Packet> {
        let is_key = entry.before.is_empty();
        let min_qp = -6 * (self.format.bit_depth as i32 - 8);
        let qp = (qp.round() as i32).clamp(min_qp.max(0), 51);
        let poc = entry.poc;
        for i in (0..self.stored.len()).rev() {
            if !entry.kept.contains(&self.stored[i].picture.poc) {
                self.old = Arc::into_inner(self.stored.swap_remove(i)).or(self.old.take());
            }
        }
        let set = |is_before: bool| {
            let mut list: Vec<(i32, bool)> = entry.kept.iter().filter(|&&other| (other < poc) == is_before).map(|&other| {
                (other - poc, entry.before.contains(&other) || entry.after.contains(&other))
            }).collect();
            list.sort_by_key(|(distance, _)| distance.abs());
            list
        };
        let short_term = ShortTerm { before: set(true), after: set(false) };
        let used = short_term.before.iter().chain(&short_term.after).filter(|entry| entry.1).map(|entry| entry.0 + poc);
        let references = used.map(|poc| self.stored.iter().find(|reference| reference.picture.poc == poc).cloned()).collect::<Option<Vec<_>>>();
        let kind = if is_key { SliceType::I } else if entry.after.is_empty() { SliceType::P } else { SliceType::B };
        let header = Header {
            address: 0,
            kind,
            is_output: true,
            poc_lsb: poc as u32 & 255,
            ref_count: [entry.before.len(), entry.after.len()],
            short_term,
            long_term: Vec::new(),
            temporal_mvp: !is_key,
            sao: [false; 3],
            modifications: [None, None],
            mvd_l1_zero: false,
            cabac_init: false,
            collocated_list: (kind == SliceType::B) as usize,
            collocated_index: 0,
            weights: None,
            max_merge: MAX_MERGE,
            qp,
            chroma_qp: [0; 2],
            deblocking_off: false,
            beta_offset: 0,
            tc_offset: 0,
            filter_across: false,
        };
        let order = Order {
            original: &input.original,
            poc,
            header,
            references: references.ok_or(Error::Invalid("a reference is missing"))?,
            qps: None,
            price_factor: 0.57,
            effort: settings.speed.effort(),
        };
        let coded = self.encoder.encode(order)?;
        #[cfg(test)]
        self.pictures.push((input.timestamp, coded.picture.clone()));
        let mut data = if is_key { self.parameter_sets.clone() } else { Vec::new() };
        bits::start_nal(if is_key { nal::IDR_W_RADL } else { entry.is_reference as u8 }, &mut data);
        bits::escape(&headers::slice(&coded.header, is_key, &coded.sizes), &mut data);
        data.extend_from_slice(&coded.data);
        if entry.is_reference {
            self.stored.push(Arc::new(Reference::new(coded.picture, self.old.take(), self.encoder.threads())));
        }
        Ok(Packet { data, timestamp: input.timestamp, is_keyframe: is_key })
    }
}

/// Positions in the set of references for both lists
fn reference_lists(header: &Header) -> [Vec<u8>; 2] {
    let count = |list: &[(i32, bool)]| list.iter().filter(|entry| entry.1).count() as u8;
    let before = count(&header.short_term.before);
    let total = before + count(&header.short_term.after);
    let first = (0..total).take(header.ref_count[0]).collect();
    let second = (before..total).chain(0..before).take(header.ref_count[1]).collect();
    [first, second]
}

/// Copies a picture, and repeats the last samples until the size is a multiple of the smallest block.
fn prepare(frame: &Frame) -> Result<Original> {
    if frame.chroma != Chroma::Yuv420 || frame.planes.len() != 3 {
        return Err(Error::Unsupported("only 4:2:0 can be encoded"));
    }
    if !matches!(frame.bit_depth, 8 | 10) {
        return Err(Error::Unsupported("only 8 and 10 bits can be encoded"));
    }
    if frame.width == 0 || frame.height == 0 || (frame.width | frame.height) % 2 != 0 {
        return Err(Error::Unsupported("width and height have to be even"));
    }
    let max = (1 << frame.bit_depth) - 1;
    let (width, height) = (frame.width.next_multiple_of(1 << LOG2_CB), frame.height.next_multiple_of(1 << LOG2_CB));
    let mut planes = [Vec::new(), Vec::new(), Vec::new()];
    for (i, (out, plane)) in planes.iter_mut().zip(&frame.planes).enumerate() {
        let shift = (i > 0) as usize;
        let (w, h) = (width >> shift, height >> shift);
        if (plane.width, plane.height) != (frame.width >> shift, frame.height >> shift) || plane.data.len() != plane.width * plane.height {
            return Err(Error::Invalid("size of a plane"));
        }
        out.reserve_exact(w * h);
        for y in 0..h {
            let line = plane.row(y.min(plane.height - 1));
            // Values that are too large would not fit into the calculations.
            out.extend(line.iter().map(|&value| value.min(max)));
            out.resize((y + 1) * w, line[line.len() - 1].min(max));
        }
    }
    Ok(Original { width, height, planes })
}

impl Encoder for HevcEncoder {
    fn encode(&mut self, frame: &Frame) -> Result<Vec<Packet>> {
        let original = prepare(frame)?;
        let mut packets = Vec::new();
        let is_same = |stream: &Stream| {
            let format = &stream.format;
            (format.width, format.height, format.bit_depth, format.color) == (frame.width, frame.height, frame.bit_depth, frame.color)
        };
        if self.stream.as_ref().is_some_and(|stream| !is_same(stream)) {
            packets = self.code(true)?;
            self.stream = None;
        }
        if self.stream.is_none() {
            self.stream = Some(self.start(frame)?);
        }
        if let Some(stream) = &mut self.stream {
            let small = Small::new(&original);
            let costs = small.compare(stream.newest.as_ref().map(|newest| &newest.0));
            let is_new_scene = stream.newest.as_ref().is_some_and(|newest| costs.is_new_scene(&newest.1));
            stream.newest = Some((small, costs));
            stream.waiting.push_back(Input { original, costs, is_new_scene, timestamp: frame.timestamp });
        }
        packets.extend(self.code(false)?);
        Ok(packets)
    }

    /// The next picture after it is a keyframe.
    fn flush(&mut self) -> Result<Vec<Packet>> {
        let packets = self.code(true);
        self.stream = None;
        packets
    }
}
