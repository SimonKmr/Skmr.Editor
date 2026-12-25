//! Lists of reference pictures of a slice, chapter 8.2.4.

use crate::dpb::{Dpb, Entry, Use};
use crate::slice::{Header, Modification, SliceType, Structure};
use crate::sps::{PocType, Sps};

/// One picture of a list: position in `Job::references`, and whether it is the frame or one of its fields
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct RefId(pub u8);

impl RefId {
    /// Not used for the prediction
    pub const NONE: RefId = RefId(255);

    pub fn new(index: usize, structure: Structure) -> Self {
        RefId((index as u8) << 2 | structure as u8)
    }

    #[inline]
    pub fn index(self) -> usize {
        self.0 as usize >> 2
    }

    #[inline]
    pub fn structure(self) -> Structure {
        [Structure::Frame, Structure::Top, Structure::Bottom, Structure::Bottom][self.0 as usize & 3]
    }

    /// The field of a frame
    #[inline]
    pub fn field(self, parity: usize) -> Self {
        RefId(self.0 & !3 | (1 + parity as u8))
    }
}

/// Both lists of a slice, `poc` is the one of the current picture.
pub fn build(dpb: &Dpb, header: &Header, sps: &Sps, poc: i32) -> [Vec<RefId>; 2] {
    let missing = RefId::new(dpb.entries.len(), header.structure);
    let mut lists = [Vec::new(), Vec::new()];
    if header.kind == SliceType::I {
        return lists;
    }
    for list in 0..if header.kind == SliceType::B { 2 } else { 1 } {
        lists[list] = initial(dpb, header, sps, poc, list);
    }
    if lists[1].len() > 1 && lists[0] == lists[1] {
        lists[1].swap(0, 1);
    }
    for (list, out) in lists.iter_mut().enumerate() {
        out.resize(header.ref_count[list], missing);
        modify(dpb, header, sps, &header.modifications[list], out, missing);
    }
    lists
}

fn initial(dpb: &Dpb, header: &Header, sps: &Sps, poc: i32, list: usize) -> Vec<RefId> {
    let is_field = header.structure.is_field();
    let is = |entry: &Entry, usage: Use| if is_field { entry.usage.contains(&usage) } else { entry.is(usage, Structure::Frame) };
    let find = |usage: Use| -> Vec<usize> { (0..dpb.entries.len()).filter(|&i| is(&dpb.entries[i], usage)).collect() };
    let mut short = find(Use::ShortTerm);
    let mut long = find(Use::LongTerm);
    long.sort_by_key(|&i| dpb.entries[i].long_index);
    if header.kind == SliceType::P {
        short.sort_by_key(|&i| std::cmp::Reverse(dpb.entries[i].number));
    } else {
        if matches!(sps.poc, PocType::Lsb { .. }) {
            // Pictures that were left out by the encoder have no order
            short.retain(|&i| !dpb.entries[i].is_left_out());
        }
        // The first field of the same frame can be shown at the same time
        let is_before = |&i: &usize| if is_field { dpb.entries[i].poc() <= poc } else { dpb.entries[i].poc() < poc };
        let (mut before, mut after): (Vec<usize>, Vec<usize>) = short.into_iter().partition(is_before);
        before.sort_by_key(|&i| std::cmp::Reverse(dpb.entries[i].poc()));
        after.sort_by_key(|&i| dpb.entries[i].poc());
        short = if list == 0 { [before, after].concat() } else { [after, before].concat() };
    }
    if !is_field {
        return short.into_iter().chain(long).map(|i| RefId::new(i, Structure::Frame)).collect();
    }
    let mut out = alternate(dpb, &short, Use::ShortTerm, header.structure);
    out.extend(alternate(dpb, &long, Use::LongTerm, header.structure));
    out
}

/// Takes fields with the same and the other parity in turns, as long as there are both.
fn alternate(dpb: &Dpb, frames: &[usize], usage: Use, structure: Structure) -> Vec<RefId> {
    let fields = |parity: usize| {
        let structure = Structure::field(parity);
        frames.iter().filter(move |&&i| dpb.entries[i].is(usage, structure)).map(move |&i| RefId::new(i, structure))
    };
    let parity = structure.parity();
    let mut sources = [fields(parity).collect::<Vec<_>>().into_iter(), fields(1 - parity).collect::<Vec<_>>().into_iter()];
    let mut out = Vec::new();
    let mut turn = 0;
    // Not a `for` loop, because the source changes every time
    #[allow(clippy::while_let_on_iterator)]
    while let Some(field) = sources[turn].next() {
        out.push(field);
        turn = 1 - turn;
    }
    out.extend(sources[1 - turn].by_ref());
    out
}

fn modify(dpb: &Dpb, header: &Header, sps: &Sps, modifications: &[Modification], list: &mut Vec<RefId>, missing: RefId) {
    let is_field = header.structure.is_field();
    let max_number = 1i64 << (sps.log2_max_frame_num + is_field as u32);
    let current = if is_field { 2 * header.frame_num as i64 + 1 } else { header.frame_num as i64 };
    let mut number = current;
    for (place, modification) in modifications.iter().enumerate().take(list.len()) {
        let found = match *modification {
            Modification::ShortTerm(difference) => {
                number = (number + difference).rem_euclid(max_number);
                dpb.find_short(if number > current { number - max_number } else { number }, header.structure)
            }
            Modification::LongTerm(number) => dpb.find_long(number, header.structure),
        };
        let id = found.map_or(missing, |(i, structure)| RefId::new(i, structure));
        list.insert(place, id);
        // The picture moves to this place, therefore the other entry is removed.
        let old = (place + 1..list.len() - 1).find(|&i| list[i] == id && id != missing).unwrap_or(list.len() - 1);
        list.remove(old);
    }
}
