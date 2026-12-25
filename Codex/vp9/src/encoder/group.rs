//! The order in which the frames are coded, and from which others they are predicted.

use super::frame::{Plan, Stream};
use super::rate::RateControl;
use super::scene::{Difficulty, Thumbnail};
use super::{Effort, Settings};
use crate::frame::Picture;
use codex_common::{Packet, Result};
use std::collections::VecDeque;

struct Waiting {
    picture: Picture,
    timestamp: i64,
    difficulty: Difficulty,
}

/// One of the 8 pictures that the decoder keeps
#[derive(Clone, Copy, Debug)]
struct Slot {
    /// Number of the frame in the video
    time: usize,
    /// How often the group was divided until this frame, 0 is the best quality
    level: usize,
}

pub struct Groups {
    stream: Stream,
    rate: RateControl,
    effort: Effort,
    keyframe_interval: usize,
    size: (usize, usize),
    waiting: VecDeque<Waiting>,
    last_thumbnail: Option<Thumbnail>,
    /// Number of the first waiting frame
    time: usize,
    since_key: usize,
    slots: [Option<Slot>; 8],
    /// Frames that are not shown yet, for the next packet
    hidden: Vec<Vec<u8>>,
    packets: Vec<Packet>,
}

impl Groups {
    pub fn new(first: &Picture, settings: &Settings) -> Self {
        let effort = Effort::new(settings.speed);
        let threads = match settings.threads {
            0 => std::thread::available_parallelism().map_or(1, |count| count.get()),
            count => count,
        };
        let (width, height) = (first.width, first.height);
        Groups {
            stream: Stream::new(first.format, width, height, threads.min(64), effort),
            rate: RateControl::new(settings, width * height, first.format.bit_depth),
            effort,
            keyframe_interval: settings.keyframe_interval.max(1) as usize,
            size: (width, height),
            waiting: VecDeque::new(),
            last_thumbnail: None,
            time: 0,
            since_key: 0,
            slots: [None; 8],
            hidden: Vec::new(),
            packets: Vec::new(),
        }
    }

    pub fn is_same_format(&self, picture: &Picture) -> bool {
        self.stream.format == picture.format && self.size == (picture.width, picture.height)
    }

    pub fn push(&mut self, picture: Picture, timestamp: i64) {
        let thumbnail = Thumbnail::new(&picture);
        let difficulty = thumbnail.compare(self.last_thumbnail.as_ref());
        self.last_thumbnail = Some(thumbnail);
        self.waiting.push_back(Waiting { picture, timestamp, difficulty });
    }

    /// Encodes all complete groups, or everything if it is the end of the video.
    pub fn encode(&mut self, is_end: bool) -> Result<Vec<Packet>> {
        while !self.waiting.is_empty() {
            let is_key = self.waiting[0].difficulty.is_new_scene || self.since_key >= self.keyframe_interval;
            if is_key {
                self.encode_key()?;
                continue;
            }
            let max = self.effort.group.min(self.keyframe_interval - self.since_key);
            let next_scene = self.waiting.iter().take(max).position(|frame| frame.difficulty.is_new_scene);
            let count = next_scene.unwrap_or(max);
            if self.waiting.len() < count && !is_end {
                break;
            }
            self.encode_group(count.min(self.waiting.len()))?;
        }
        Ok(std::mem::take(&mut self.packets))
    }

    fn encode_key(&mut self) -> Result<()> {
        // The next frames show how important the keyframe is for the average.
        let end = self.waiting.iter().skip(1).position(|frame| frame.difficulty.is_new_scene);
        let count = (1 + end.unwrap_or(self.waiting.len() - 1)).min(self.effort.group);
        let frames: Vec<_> = self.waiting.iter().take(count).map(|frame| frame.difficulty).collect();
        self.rate.start_group(&frames, true);
        let plan =
            Plan { is_key: true, is_shown: true, quantizer: self.rate.quantizer(None, false), ..Default::default() };
        let data = self.stream.encode(&self.waiting[0].picture, &plan)?;
        self.rate.end_group(&frames[..1], true, data.len());
        self.slots = [Some(Slot { time: self.time, level: 0 }); 8];
        self.show(0, data);
        self.waiting.pop_front();
        self.time += 1;
        self.since_key = 1;
        Ok(())
    }

    fn encode_group(&mut self, count: usize) -> Result<()> {
        let frames: Vec<_> = self.waiting.iter().take(count).map(|frame| frame.difficulty).collect();
        self.rate.start_group(&frames, false);
        let before = self.packets.iter().map(|packet| packet.data.len()).sum::<usize>();
        self.encode_last(0, count - 1, 0)?;
        let after = self.packets.iter().map(|packet| packet.data.len()).sum::<usize>();
        self.rate.end_group(&frames, false, after - before);
        self.waiting.drain(..count);
        self.time += count;
        self.since_key += count;
        Ok(())
    }

    /// Encodes the waiting frames from `start` to `last`: first the last one, then the others between.
    fn encode_last(&mut self, start: usize, last: usize, level: usize) -> Result<()> {
        if start == last {
            return self.encode_frame(last, level, true).map(|_| ());
        }
        let slot = self.encode_frame(last, level, false)?;
        self.encode_between(start, last, level + 1)?;
        self.show(last, self.stream.show_existing(slot));
        Ok(())
    }

    /// Encodes the frames from `start` until before `end`, which is already coded.
    fn encode_between(&mut self, start: usize, end: usize, level: usize) -> Result<()> {
        if start < end {
            let middle = (start + end - 1) / 2;
            self.encode_last(start, middle, level)?;
            self.encode_between(middle + 1, end, level + 1)?;
        }
        Ok(())
    }

    /// Returns where the decoder keeps the frame.
    fn encode_frame(&mut self, index: usize, level: usize, is_shown: bool) -> Result<usize> {
        let time = self.time + index;
        let slot = self.replaceable_slot(time);
        let (references, has_future) = self.choose_references(time);
        // Frames that are shown immediately in the middle of a group are not needed again.
        let is_reference = !is_shown || level == 0;
        let plan = Plan {
            is_key: false,
            is_shown,
            references,
            has_future,
            refresh: if is_reference { 1 << slot } else { 0 },
            quantizer: self.rate.quantizer(Some(level), !is_reference),
            context: if !is_reference { 0 } else { 1 + level.min(1) },
        };
        let data = self.stream.encode(&self.waiting[index].picture, &plan)?;
        if is_reference {
            self.slots[slot] = Some(Slot { time, level });
        }
        if is_shown {
            self.show(index, data);
        } else {
            self.hidden.push(data);
        }
        Ok(slot)
    }

    /// The oldest one, but not those that are still needed: future ones, and the last ones with the best quality
    fn replaceable_slot(&self, time: usize) -> usize {
        let is_double = |i: usize| self.slots[..i].iter().flatten().any(|slot| Some(slot.time) == self.time_of(i));
        let mut best_times: Vec<_> =
            self.slots.iter().flatten().filter(|slot| slot.level == 0 && slot.time < time).map(|slot| slot.time).collect();
        best_times.sort_unstable();
        best_times.dedup();
        let kept = &best_times[best_times.len().saturating_sub(2)..];
        let priority = |&i: &usize| match self.slots[i] {
            None => (0, 0),
            Some(_) if is_double(i) => (0, 1),
            Some(slot) if slot.time > time => (3, slot.time),
            Some(slot) if kept.contains(&slot.time) => (2, slot.time),
            Some(slot) => (1, slot.time),
        };
        (0..8).min_by_key(priority).unwrap_or(0)
    }

    fn time_of(&self, slot: usize) -> Option<usize> {
        self.slots[slot].map(|slot| slot.time)
    }

    /// Selects the nearest frame before, another one before, and the nearest one after.
    fn choose_references(&self, time: usize) -> ([usize; 3], bool) {
        let mut past: Vec<(usize, Slot)> = Vec::new();
        let mut future: Option<(usize, Slot)> = None;
        for (i, slot) in self.slots.iter().enumerate() {
            let Some(slot) = *slot else { continue };
            if slot.time > time {
                if future.is_none_or(|other| slot.time < other.1.time) {
                    future = Some((i, slot));
                }
            } else if past.iter().all(|other| other.1.time != slot.time) {
                past.push((i, slot));
            }
        }
        past.sort_by_key(|&(_, slot)| usize::MAX - slot.time);
        let last = past.first().map_or(0, |past| past.0);
        // The best quality first, then the nearest one
        let mut others: Vec<_> = past.iter().skip(1).collect();
        others.sort_by_key(|(_, slot)| (slot.level, usize::MAX - slot.time));
        let golden = others.first().map_or(last, |other| other.0);
        match future {
            Some((alternative, _)) => ([last, golden, alternative], true),
            None => ([last, golden, others.get(1).map_or(last, |other| other.0)], false),
        }
    }

    /// Creates the packet of a waiting frame, together with all hidden frames before it.
    fn show(&mut self, index: usize, data: Vec<u8>) {
        let is_keyframe = self.waiting[index].difficulty.is_new_scene || self.since_key >= self.keyframe_interval;
        let mut frames = std::mem::take(&mut self.hidden);
        frames.push(data);
        self.packets.push(Packet {
            data: crate::superframe::join(frames),
            timestamp: self.waiting[index].timestamp,
            is_keyframe: is_keyframe && index == 0,
        });
    }
}
