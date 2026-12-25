//! Pictures that are kept as reference or because they are shown later.

use crate::picture::{Picture, Pool, Reference};
use crate::slice::{Header, Marking, Structure};
use crate::sps::{PocType, Sps};
use std::collections::VecDeque;
use std::sync::Arc;

#[derive(Clone, Copy, PartialEq, Eq)]
pub enum Use {
    None,
    ShortTerm,
    LongTerm,
}

/// A frame, or one or two fields
pub struct Entry {
    /// Unique number
    pub frame: u32,
    /// Twice the same picture if it was decoded as frame
    pub pictures: [Option<Arc<Picture>>; 2],
    pub is_field_pair: bool,
    frame_num: u32,
    /// The same, but negative if the numbers started again from 0 since then
    pub number: i32,
    pub long_index: u32,
    pub usage: [Use; 2],
    pub poc: [i32; 2],
    /// Left out by the encoder, or from before the start
    pub is_missing: bool,
    is_idr: bool,
    /// Number of the last picture in decoding order
    index: u64,
    is_waiting: bool,
    timestamp: i64,
}

impl Entry {
    fn is_used(&self) -> bool {
        self.usage != [Use::None; 2]
    }

    pub fn is(&self, usage: Use, structure: Structure) -> bool {
        match structure {
            Structure::Frame => self.usage == [usage; 2],
            _ => self.usage[structure.parity()] == usage,
        }
    }

    /// When the frame is shown. Fields that do not exist do not count.
    pub fn poc(&self) -> i32 {
        let poc = |i: usize| if self.pictures[i].is_some() { self.poc[i] } else { i32::MAX };
        poc(0).min(poc(1))
    }

    /// Whether the encoder skipped the number of this picture, then it is not known when it would be shown.
    pub fn is_left_out(&self) -> bool {
        self.is_missing && self.poc == [LONG_AGO; 2]
    }

    fn change(&mut self, structure: Structure, usage: Use) {
        match structure {
            Structure::Frame => self.usage = [usage; 2],
            _ => self.usage[structure.parity()] = usage,
        }
    }
}

/// A frame that is shown next
pub struct Output {
    pub index: u64,
    pub pictures: [Option<Arc<Picture>>; 2],
    pub is_field_pair: bool,
    pub timestamp: i64,
}

/// What is known about a picture before it is decoded
#[derive(Clone, Copy)]
pub struct Position {
    /// Number of the frame in this program
    pub frame: u32,
    pub poc: [i32; 2],
    pub is_second_field: bool,
    /// Pictures before this one were lost.
    pub has_gap: bool,
}

#[derive(Default)]
pub struct Dpb {
    pub entries: Vec<Entry>,
    /// Frames in the order in which they are shown
    pub output: VecDeque<Output>,
    next_frame: u32,
    /// A field was decoded and the other one can follow, it is the last entry
    is_field_open: bool,
    /// `poc_msb` and `poc_lsb` of the last reference picture
    previous_msb: i32,
    previous_lsb: i32,
    /// Of the last reference picture
    previous_reference_num: u32,
    /// Of the last picture
    previous_num: u32,
    num_offset: i32,
}

/// So far in the past that every real picture is later
const LONG_AGO: i32 = i32::MIN / 2;

impl Dpb {
    fn is_second_field(&self, header: &Header) -> bool {
        let Some(entry) = self.entries.last().filter(|_| self.is_field_open && header.structure.is_field()) else {
            return false;
        };
        entry.pictures[header.structure.parity()].is_none() && entry.frame_num == header.frame_num && (entry.is_idr || !header.is_idr)
    }

    /// Prepares everything for the next picture. With `is_start` nothing is known about the pictures before it.
    pub fn begin(&mut self, header: &Header, sps: &Arc<Sps>, is_start: bool, pool: &Arc<Pool>) -> Position {
        let is_second_field = !is_start && self.is_second_field(header);
        if !is_second_field {
            self.close_field(sps);
        }
        if is_start || header.is_idr && !is_second_field {
            self.show_all();
            self.entries.clear();
            (self.previous_msb, self.previous_lsb, self.num_offset) = (0, 0, 0);
            self.previous_reference_num = header.frame_num;
            self.previous_num = header.frame_num;
        }
        let max_num = 1u32 << sps.log2_max_frame_num;
        let mut has_gap = false;
        let next = (self.previous_reference_num + 1) % max_num;
        if !is_start && !header.is_idr && header.frame_num != self.previous_reference_num && header.frame_num != next {
            has_gap = !sps.are_gaps_allowed;
            self.fill_gap(next, header.frame_num, sps, pool);
        }
        let poc = self.count(header, sps, header.frame_num);
        if is_start && !header.is_idr {
            // Pictures from before the start can be in the lists, and have to be recognized there.
            for i in (1..sps.max_references as u32).rev() {
                let num = header.frame_num.wrapping_sub(i) % max_num;
                self.insert_missing(num, [LONG_AGO - i as i32; 2], sps, pool);
            }
        }
        for entry in &mut self.entries {
            entry.number = entry.frame_num as i32 - if entry.frame_num > header.frame_num { max_num as i32 } else { 0 };
        }
        if !is_second_field {
            self.next_frame = self.next_frame.wrapping_add(1);
        }
        Position { frame: self.next_frame, poc, is_second_field, has_gap }
    }

    /// Numbers of pictures were left out. That is possible if a part of the video was removed, or if data was lost.
    fn fill_gap(&mut self, first: u32, end: u32, sps: &Arc<Sps>, pool: &Arc<Pool>) {
        let max_num = 1u32 << sps.log2_max_frame_num;
        let count = end.wrapping_sub(first) % max_num;
        for i in (1..=count.min(sps.max_references.max(1) as u32)).rev() {
            let num = end.wrapping_sub(i) % max_num;
            for entry in &mut self.entries {
                entry.number = entry.frame_num as i32 - if entry.frame_num > num { max_num as i32 } else { 0 };
            }
            self.make_space(sps);
            self.insert_missing(num, [LONG_AGO; 2], sps, pool);
        }
        let last = end.wrapping_sub(1) % max_num;
        if self.previous_num > last {
            self.num_offset = self.num_offset.wrapping_add(max_num as i32);
        }
        self.previous_num = last;
        self.previous_reference_num = self.previous_num;
    }

    fn insert_missing(&mut self, frame_num: u32, poc: [i32; 2], sps: &Arc<Sps>, pool: &Arc<Pool>) {
        self.next_frame = self.next_frame.wrapping_add(1);
        let picture = match self.entries.iter().find(|entry| entry.is_missing) {
            Some(entry) => entry.pictures[0].clone(),
            None => Some(Picture::missing(sps.clone(), pool)),
        };
        self.entries.push(Entry {
            frame: self.next_frame,
            pictures: [picture.clone(), picture],
            is_field_pair: false,
            frame_num,
            number: frame_num as i32,
            long_index: 0,
            usage: [Use::ShortTerm; 2],
            poc,
            is_missing: true,
            is_idr: false,
            index: 0,
            is_waiting: false,
            timestamp: 0,
        });
    }

    /// Calculates the numbers that give the order in which the pictures are shown, chapter 8.2.1.
    fn count(&mut self, header: &Header, sps: &Sps, frame_num: u32) -> [i32; 2] {
        let max_num = 1i32 << sps.log2_max_frame_num;
        if !matches!(sps.poc, PocType::Lsb { .. }) && self.previous_num > frame_num {
            self.num_offset = self.num_offset.wrapping_add(max_num);
        }
        self.previous_num = frame_num;
        let number = self.num_offset.wrapping_add(frame_num as i32);
        let delta = header.poc_delta;
        match &sps.poc {
            PocType::Lsb { log2_max } => {
                let size = 1i32 << log2_max;
                let lsb = header.poc_lsb as i32;
                let mut msb = self.previous_msb;
                if lsb < self.previous_lsb && self.previous_lsb - lsb >= size / 2 {
                    msb = msb.wrapping_add(size);
                } else if lsb > self.previous_lsb && lsb - self.previous_lsb > size / 2 {
                    msb = msb.wrapping_sub(size);
                }
                if header.is_reference {
                    (self.previous_msb, self.previous_lsb) = (msb, lsb);
                }
                let poc = msb.wrapping_add(lsb);
                [poc, poc.wrapping_add(delta[1])]
            }
            PocType::Cycle { non_reference, bottom, offsets, .. } => {
                let mut number = if offsets.is_empty() { 0 } else { number };
                if !header.is_reference && number > 0 {
                    number -= 1;
                }
                let mut poc = 0i32;
                if number > 0 {
                    let sum = |offsets: &[i32]| offsets.iter().fold(0i32, |sum, &offset| sum.wrapping_add(offset));
                    let cycles = (number - 1) / offsets.len() as i32;
                    let rest = (number - 1) as usize % offsets.len();
                    poc = cycles.wrapping_mul(sum(offsets)).wrapping_add(sum(&offsets[..=rest]));
                }
                if !header.is_reference {
                    poc = poc.wrapping_add(*non_reference);
                }
                let top = poc.wrapping_add(delta[0]);
                if header.structure == Structure::Bottom {
                    [top.wrapping_add(*bottom); 2]
                } else {
                    [top, top.wrapping_add(*bottom).wrapping_add(delta[1])]
                }
            }
            PocType::Order => [number.wrapping_mul(2).wrapping_sub(!header.is_reference as i32); 2],
        }
    }

    /// The pictures to which the next one can refer. The last one stands for all that are missing.
    pub fn references(&self, sps: &Arc<Sps>, pool: &Arc<Pool>) -> Vec<Reference> {
        let mut out = Vec::new();
        for entry in &self.entries {
            // Every entry has the same position here, also if it is not used
            let first = entry.pictures[0].as_ref().or(entry.pictures[1].as_ref()).unwrap();
            let second = entry.pictures[1].as_ref().unwrap_or(first);
            out.push(Reference {
                pictures: [first.clone(), second.clone()],
                is_field_pair: entry.is_field_pair,
                frame: entry.frame,
                poc: entry.poc,
                is_long_term: entry.usage.contains(&Use::LongTerm),
            });
        }
        let picture = Picture::missing(sps.clone(), pool);
        out.push(Reference { pictures: [picture.clone(), picture], is_field_pair: false, frame: u32::MAX >> 3, poc: [0; 2], is_long_term: false });
        out
    }

    /// Updates which pictures are used as reference after a picture, and adds it.
    pub fn end(&mut self, header: &Header, position: Position, picture: &Arc<Picture>, index: u64, timestamp: i64, sps: &Sps) {
        let structure = header.structure;
        let mut poc = position.poc;
        let mut usage = Use::None;
        let mut long_index = 0;
        if header.is_reference {
            usage = Use::ShortTerm;
            self.previous_reference_num = header.frame_num;
            if header.is_idr {
                if header.is_long_term_idr {
                    usage = Use::LongTerm;
                }
            } else if let Some(commands) = &header.marking {
                for &command in commands {
                    match command {
                        Marking::CurrentToLong(index) => {
                            self.free_long(index, position.is_second_field);
                            (usage, long_index) = (Use::LongTerm, index);
                        }
                        Marking::ForgetAll => {
                            let first = if position.is_second_field { self.entries.pop() } else { None };
                            self.show_all();
                            self.entries.clear();
                            let base = if structure.is_field() { poc[structure.parity()] } else { poc[0].min(poc[1]) };
                            poc = poc.map(|poc| poc.wrapping_sub(base));
                            self.entries.extend(first.map(|mut first| {
                                first.poc = first.poc.map(|poc| poc.wrapping_sub(base));
                                first.usage = [Use::None; 2];
                                first
                            }));
                            (self.previous_reference_num, self.previous_num, self.num_offset) = (0, 0, 0);
                            (self.previous_msb, self.previous_lsb) = (0, if structure == Structure::Bottom { 0 } else { poc[0] });
                        }
                        // A picture that does not exist does not have to be forgotten either.
                        _ => drop(self.mark(command, header, position.is_second_field)),
                    }
                }
            } else if !(position.is_second_field && self.entries.last().is_some_and(|entry| entry.is_used())) {
                self.make_space(sps);
            }
        }
        let has_reset = header.marking.as_ref().is_some_and(|commands| commands.contains(&Marking::ForgetAll));
        let frame_num = if has_reset { 0 } else { header.frame_num };
        if position.is_second_field {
            if let Some(entry) = self.entries.last_mut() {
                let parity = structure.parity();
                entry.pictures[parity] = Some(picture.clone());
                entry.poc[parity] = poc[parity];
                entry.usage[parity] = usage;
                entry.long_index = if usage == Use::LongTerm { long_index } else { entry.long_index };
                entry.index = index;
                entry.frame_num = frame_num;
            }
            self.close_field(sps);
            return;
        }
        let mut entry = Entry {
            frame: position.frame,
            pictures: [Some(picture.clone()), Some(picture.clone())],
            is_field_pair: structure.is_field(),
            frame_num,
            number: frame_num as i32,
            long_index,
            usage: [Use::None; 2],
            poc,
            is_missing: false,
            is_idr: header.is_idr,
            index,
            is_waiting: true,
            timestamp,
        };
        entry.change(structure, usage);
        if structure.is_field() {
            entry.pictures[1 - structure.parity()] = None;
        }
        self.limit_references(sps, usage != Use::None);
        self.entries.push(entry);
        if structure.is_field() {
            self.is_field_open = true;
        } else {
            self.show(sps);
        }
    }

    fn mark(&mut self, command: Marking, header: &Header, is_second_field: bool) -> Option<()> {
        let structure = header.structure;
        let current = if structure.is_field() { 2 * header.frame_num as i64 + 1 } else { header.frame_num as i64 };
        match command {
            Marking::ForgetShort(difference) => {
                let (i, structure) = self.find_short(current - difference, structure)?;
                self.entries[i].change(structure, Use::None);
            }
            Marking::ForgetLong(number) => {
                let (i, structure) = self.find_long(number, structure)?;
                self.entries[i].change(structure, Use::None);
            }
            Marking::ShortToLong(difference, index) => {
                let (i, structure) = self.find_short(current - difference, structure)?;
                let frame = self.entries[i].frame;
                for entry in &mut self.entries {
                    if entry.usage.contains(&Use::LongTerm) && entry.long_index == index && entry.frame != frame {
                        entry.usage = entry.usage.map(|usage| if usage == Use::LongTerm { Use::None } else { usage });
                    }
                }
                self.entries[i].change(structure, Use::LongTerm);
                self.entries[i].long_index = index;
            }
            Marking::LimitLong(count) => {
                for entry in self.entries.iter_mut().filter(|entry| entry.long_index >= count) {
                    entry.usage = entry.usage.map(|usage| if usage == Use::LongTerm { Use::None } else { usage });
                }
            }
            Marking::ForgetAll | Marking::CurrentToLong(_) => {}
        }
        // The first field stays, even if it is not used anymore
        let last = self.entries.last().map(|entry| entry.frame).filter(|_| is_second_field);
        self.entries.retain(|entry| entry.is_waiting || entry.is_used() || Some(entry.frame) == last);
        Some(())
    }

    /// Makes an index available for the current picture.
    fn free_long(&mut self, index: u32, is_second_field: bool) {
        let last = self.entries.len().wrapping_sub(is_second_field as usize);
        for (i, entry) in self.entries.iter_mut().enumerate() {
            if entry.long_index == index && i != last {
                entry.usage = entry.usage.map(|usage| if usage == Use::LongTerm { Use::None } else { usage });
            }
        }
    }

    /// Finds a picture by the number that is used in slice headers, chapter 8.2.4.1. In a field it is a field.
    pub fn find_short(&self, number: i64, structure: Structure) -> Option<(usize, Structure)> {
        let (number, wanted) = split_number(number, structure);
        let i = self.entries.iter().position(|entry| entry.is(Use::ShortTerm, wanted) && entry.number as i64 == number)?;
        Some((i, wanted))
    }

    pub fn find_long(&self, number: u32, structure: Structure) -> Option<(usize, Structure)> {
        let (number, wanted) = split_number(number as i64, structure);
        let i = self.entries.iter().position(|entry| entry.is(Use::LongTerm, wanted) && entry.long_index as i64 == number)?;
        Some((i, wanted))
    }

    /// Forgets the oldest references if there are too many of them for another one.
    fn make_space(&mut self, sps: &Sps) {
        while self.entries.iter().filter(|entry| entry.is_used()).count() >= sps.max_references.max(1) {
            let short = self.entries.iter().enumerate().filter(|(_, entry)| entry.usage.contains(&Use::ShortTerm));
            let Some((i, _)) = short.min_by_key(|(_, entry)| entry.number) else {
                break;
            };
            self.entries[i].usage = [Use::None; 2];
        }
        self.remove_unused();
    }

    /// Damaged data must not lead to more references than possible.
    fn limit_references(&mut self, sps: &Sps, is_reference: bool) {
        let limit = sps.max_references.max(1) - is_reference as usize;
        while self.entries.iter().filter(|entry| entry.is_used()).count() > limit {
            let used = self.entries.iter().enumerate().filter(|(_, entry)| entry.is_used());
            let Some((i, _)) = used.min_by_key(|(_, entry)| (entry.usage.contains(&Use::LongTerm), entry.number)) else {
                break;
            };
            self.entries[i].usage = [Use::None; 2];
        }
        self.remove_unused();
    }

    /// The other field does not follow anymore.
    fn close_field(&mut self, sps: &Sps) {
        if std::mem::take(&mut self.is_field_open) {
            self.show(sps);
        }
    }

    /// Shows the next frames if enough of them are waiting, so that none can come before them.
    fn show(&mut self, sps: &Sps) {
        while self.entries.iter().filter(|entry| entry.is_waiting).count() > sps.max_reorder {
            self.show_next();
        }
        self.remove_unused();
    }

    /// Shows everything and forgets the pictures.
    pub fn finish(&mut self) {
        self.is_field_open = false;
        self.show_all();
        self.entries.clear();
    }

    /// Before a picture with which the order starts again.
    fn show_all(&mut self) {
        while self.show_next() {}
    }

    fn show_next(&mut self) -> bool {
        match self.entries.iter_mut().filter(|entry| entry.is_waiting).min_by_key(|entry| entry.poc()) {
            Some(entry) => {
                entry.is_waiting = false;
                let Entry { index, is_field_pair, timestamp, .. } = *entry;
                self.output.push_back(Output { index, pictures: entry.pictures.clone(), is_field_pair, timestamp });
                true
            }
            None => false,
        }
    }

    fn remove_unused(&mut self) {
        self.entries.retain(|entry| entry.is_waiting || entry.is_used());
    }
}

/// Splits a number of a slice header into the one of the frame and its field.
fn split_number(number: i64, structure: Structure) -> (i64, Structure) {
    if !structure.is_field() {
        return (number, Structure::Frame);
    }
    // Odd numbers are fields with the same parity
    let parity = if number & 1 != 0 { structure.parity() } else { 1 - structure.parity() };
    (number >> 1, Structure::field(parity))
}
