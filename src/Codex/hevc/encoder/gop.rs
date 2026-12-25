//! The order in which pictures are coded, and which other pictures they refer to.

/// A picture of a group. The last one of the group is shown last, but it is coded first.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Entry {
    /// Number since the last keyframe
    pub poc: i32,
    /// 0 for the last picture of the group, higher numbers for those between two others
    pub layer: usize,
    pub is_reference: bool,
    /// Pictures that are used for the prediction, the nearest ones first
    pub before: Vec<i32>,
    pub after: Vec<i32>,
    /// All pictures that are still needed, by this picture or by later ones
    pub kept: Vec<i32>,
}

/// Plans a group of pictures that begins after `last`. `anchors` are the last pictures of the groups before.
pub fn plan(last: i32, count: usize, anchors: &[i32], references: usize) -> Vec<Entry> {
    let end = last + count as i32;
    let mut entries = vec![Entry { poc: end, layer: 0, is_reference: true, before: anchors.iter().rev().take(references).copied().collect(), after: vec![], kept: vec![] }];
    between(last, end, 1, &mut entries);
    for i in 1..entries.len() {
        let poc = entries[i].poc;
        let coded = entries[..i].iter().filter(|entry| entry.is_reference).map(|entry| entry.poc);
        let mut known: Vec<i32> = anchors.iter().copied().chain(coded).collect();
        known.sort_by_key(|other| (other - poc).abs());
        let before = known.iter().copied().filter(|&other| other < poc).take(references).collect();
        let after = known.iter().copied().filter(|&other| other > poc).take(1).collect();
        (entries[i].before, entries[i].after) = (before, after);
    }
    for i in 0..entries.len() {
        let mut kept: Vec<i32> = entries[i..].iter().flat_map(|entry| entry.before.iter().chain(&entry.after)).copied().collect();
        // For the next group
        kept.extend(anchors.iter().rev().take(references - 1));
        kept.push(end);
        kept.retain(|poc| anchors.contains(poc) || entries[..i].iter().any(|entry| entry.poc == *poc));
        kept.sort();
        kept.dedup();
        entries[i].kept = kept;
    }
    entries
}

fn between(first: i32, last: i32, layer: usize, out: &mut Vec<Entry>) {
    if last - first < 2 {
        return;
    }
    let middle = (first + last) / 2;
    out.push(Entry { poc: middle, layer, is_reference: last - first > 2, before: vec![], after: vec![], kept: vec![] });
    between(first, middle, layer + 1, out);
    between(middle, last, layer + 1, out);
}

/// How many pictures a decoder has to store, and by how many the order can change.
pub fn limits(count: usize, references: usize) -> (usize, usize) {
    let mut anchors = vec![0];
    let mut buffered = 1;
    let mut reordered = 0;
    for _ in 0..references + 1 {
        for count in 1..=count {
            let entries = plan(*anchors.last().unwrap_or(&0), count, &anchors, references);
            buffered = entries.iter().map(|entry| entry.kept.len() + 1).chain([buffered]).max().unwrap_or(1);
            for (i, entry) in entries.iter().enumerate() {
                reordered = reordered.max(entries[..i].iter().filter(|other| other.poc > entry.poc).count());
            }
        }
        anchors.push(anchors.last().unwrap_or(&0) + count as i32);
    }
    (buffered, reordered)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn references_are_known() {
        for count in 1..=8 {
            for references in 1..=3 {
                let mut stored = vec![0];
                let mut anchors = vec![0];
                let mut last = 0;
                let (buffered, _) = limits(count, references);
                for _ in 0..5 {
                    let entries = plan(last, count, &anchors, references);
                    assert_eq!(entries.len(), count);
                    for entry in &entries {
                        assert!(entry.kept.iter().all(|poc| stored.contains(poc)), "{entry:?} {stored:?}");
                        assert!(entry.before.iter().chain(&entry.after).all(|poc| entry.kept.contains(poc)));
                        assert!(!entry.before.is_empty() && (entry.layer == 0 || !entry.after.is_empty()));
                        assert!(entry.kept.len() < buffered);
                        stored.retain(|poc| entry.kept.contains(poc));
                        stored.push(entry.poc);
                    }
                    last += count as i32;
                    anchors.push(last);
                    anchors.retain(|poc| stored.contains(poc));
                }
            }
        }
        assert_eq!(limits(1, 1), (2, 0));
        assert_eq!(limits(8, 2).1, 3);
        assert_eq!(limits(4, 2).1, 2);
    }
}
