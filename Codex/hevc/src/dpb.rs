//! Pictures that are kept as reference or because they are shown later.

use crate::nal::Kind;
use crate::picture::{Picture, Pool};
use crate::slice::Header;
use crate::sps::Sps;
use crate::work::Reference;
use std::collections::VecDeque;
use std::sync::Arc;

#[derive(Clone, Copy, PartialEq, Eq)]
enum Use {
    None,
    ShortTerm,
    LongTerm,
}

struct Entry {
    picture: Arc<Picture>,
    /// Number in decoding order
    index: u64,
    usage: Use,
    is_waiting: bool,
    /// Pictures that were decoded since then
    latency: usize,
}

#[derive(Default)]
pub struct Dpb {
    entries: Vec<Entry>,
    /// Pictures in the order in which they are shown, with their number
    pub output: VecDeque<(u64, Arc<Picture>)>,
    /// Number of the last picture that other ones are counted from
    anchor: i32,
}

impl Dpb {
    /// The complete number of a picture from its lower bits
    pub fn poc(&mut self, header: &Header, sps: &Sps, kind: Kind, temporal_id: u8, is_start: bool) -> i32 {
        let size = 1i32 << sps.log2_max_poc;
        let lsb = header.poc_lsb as i32;
        let mut poc = lsb;
        if !is_start {
            let before = self.anchor & (size - 1);
            let mut msb = self.anchor.wrapping_sub(before);
            if lsb < before && before - lsb >= size / 2 {
                msb = msb.wrapping_add(size);
            } else if lsb > before && lsb - before > size / 2 {
                msb = msb.wrapping_sub(size);
            }
            poc = msb.wrapping_add(lsb);
        }
        if temporal_id == 0 && kind.is_anchor() {
            self.anchor = poc;
        }
        poc
    }

    /// Finds the reference pictures of a new picture, and forgets the ones that are not needed anymore.
    /// Also returns whether some of them are missing.
    pub fn references(&mut self, header: &Header, poc: i32, sps: &Arc<Sps>, pool: &Arc<Pool>) -> (Vec<Reference>, bool) {
        let mut kept = vec![Use::None; self.entries.len()];
        let mut long_term = Vec::new();
        for wanted in &header.long_term {
            let mask = if wanted.is_full { -1 } else { (1 << sps.log2_max_poc) - 1 };
            let number = if wanted.is_full { poc.wrapping_add(wanted.poc as i32) } else { wanted.poc as i32 };
            let found = self.entries.iter().position(|entry| entry.usage != Use::None && entry.picture.poc & mask == number);
            if let Some(i) = found {
                kept[i] = Use::LongTerm;
            }
            if wanted.is_used {
                long_term.push((found, number, true));
            }
        }
        let mut all = Vec::new();
        for &(delta, is_used) in header.short_term.before.iter().chain(&header.short_term.after) {
            let number = poc.wrapping_add(delta);
            let found = (0..self.entries.len())
                .find(|&i| self.entries[i].usage == Use::ShortTerm && kept[i] != Use::LongTerm && self.entries[i].picture.poc == number);
            if let Some(i) = found {
                kept[i] = Use::ShortTerm;
            }
            if is_used {
                all.push((found, number, false));
            }
        }
        all.append(&mut long_term);
        for (entry, usage) in self.entries.iter_mut().zip(kept) {
            entry.usage = usage;
        }

        let mut is_missing = false;
        let references = all.into_iter().map(|(found, number, is_long_term)| {
            let picture = found.map(|i| self.entries[i].picture.clone()).filter(|picture| picture.sps.is_same_format(sps));
            let picture = picture.unwrap_or_else(|| {
                is_missing = true;
                Arc::new(Picture::gray(number, sps.clone(), pool))
            });
            Reference { picture, is_long_term }
        });
        (references.collect(), is_missing)
    }

    /// Makes space for the next picture.
    pub fn make_space(&mut self, sps: &Sps) {
        self.remove_unused();
        while self.is_output_needed(sps) || self.entries.len() >= sps.max_buffering {
            if !self.show_next() {
                break;
            }
            self.remove_unused();
        }
    }

    pub fn insert(&mut self, picture: Arc<Picture>, index: u64, sps: &Sps) {
        for entry in &mut self.entries {
            entry.latency += 1;
        }
        let is_waiting = picture.is_shown;
        self.entries.push(Entry { picture, index, usage: Use::ShortTerm, is_waiting, latency: 0 });
        while self.is_output_needed(sps) && self.show_next() {}
    }

    /// Forgets all references, before a picture with which the decoding could also begin.
    pub fn restart(&mut self, is_output_dropped: bool) {
        while !is_output_dropped && self.show_next() {}
        self.entries.clear();
    }

    pub fn clear(&mut self) {
        *self = Dpb::default();
    }

    fn is_output_needed(&self, sps: &Sps) -> bool {
        let waiting = || self.entries.iter().filter(|entry| entry.is_waiting);
        waiting().count() > sps.max_reorder || (sps.max_latency > 0 && waiting().any(|entry| entry.latency >= sps.max_latency))
    }

    fn show_next(&mut self) -> bool {
        match self.entries.iter_mut().filter(|entry| entry.is_waiting).min_by_key(|entry| entry.picture.poc) {
            Some(entry) => {
                entry.is_waiting = false;
                self.output.push_back((entry.index, entry.picture.clone()));
                true
            }
            None => false,
        }
    }

    fn remove_unused(&mut self) {
        self.entries.retain(|entry| entry.is_waiting || entry.usage != Use::None);
    }
}
