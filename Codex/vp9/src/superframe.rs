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

#[cfg(test)]
mod tests {
    use super::split;

    #[test]
    fn frames_with_index() {
        let data = [1, 2, 3, 4, 0b1100_1001, 1, 0, 3, 0, 0b1100_1001];
        assert_eq!(split(&data), [&[1][..], &[2, 3, 4]]);
    }

    #[test]
    fn invalid_index_is_ignored() {
        let data = [1, 2, 0b1100_0001, 1, 3, 0b1100_0001];
        assert_eq!(split(&data), [&data[..]]);
        assert_eq!(split(&[0b110_11_111]), [&[0b110_11_111][..]]);
        assert_eq!(split(&[]), [&[][..]]);
    }
}
