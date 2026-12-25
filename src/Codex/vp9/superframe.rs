//! Several frames in one packet, annex B of the specification.

/// Splits a packet into frames. Without a valid index the whole packet is one frame. An encoder can leave out a
/// frame with an empty packet.
pub fn split(data: &[u8]) -> Vec<&[u8]> {
    if data.is_empty() {
        return Vec::new();
    }
    split_by_index(data).unwrap_or_else(|| vec![data])
}

fn split_by_index(data: &[u8]) -> Option<Vec<&[u8]>> {
    let &marker = data.last()?;
    if marker >> 5 != 0b110 {
        return None;
    }
    let count = (marker & 7) as usize + 1;
    let size_bytes = (marker >> 3 & 3) as usize + 1;
    let index_start = data.len().checked_sub(2 + count * size_bytes)?;
    let index = &data[index_start..];
    if index[0] != marker {
        return None;
    }
    let mut rest = &data[..index_start];
    let mut frames = Vec::new();
    for bytes in index[1..index.len() - 1].chunks_exact(size_bytes) {
        let size = bytes.iter().rev().fold(0, |size, &byte| size << 8 | byte as usize);
        let (frame, after) = rest.split_at_checked(size)?;
        if size > 0 {
            frames.push(frame);
        }
        rest = after;
    }
    Some(frames)
}

/// Combines up to 8 frames to one packet. Only the last one can be shown.
pub fn join(mut frames: Vec<Vec<u8>>) -> Vec<u8> {
    if frames.len() == 1 {
        return frames.remove(0);
    }
    let marker = 0b1101_1000 | (frames.len() as u8 - 1);
    let mut data = frames.concat();
    data.push(marker);
    for frame in &frames {
        data.extend((frame.len() as u32).to_le_bytes());
    }
    data.push(marker);
    data
}

#[cfg(test)]
mod tests {
    use super::{join, split};

    #[test]
    fn joined_frames_are_split_again() {
        let frames = vec![vec![1; 300], vec![2], vec![3; 70000]];
        assert_eq!(split(&join(frames.clone())), frames);
        assert_eq!(join(vec![vec![5, 6]]), [5, 6]);
    }

    #[test]
    fn frames_with_index() {
        let data = [1, 2, 3, 4, 0b1100_1001, 1, 0, 3, 0, 0b1100_1001];
        assert_eq!(split(&data), [&[1][..], &[2, 3, 4]]);
    }

    #[test]
    fn invalid_index_is_ignored() {
        let data = [1, 2, 0b1100_0001, 1, 3, 0b1100_0001];
        assert_eq!(split(&data), [&data[..]]);
        assert_eq!(split(&[0b1101_1111]), [&[0b1101_1111][..]]);
        assert!(split(&[]).is_empty());
    }
}
