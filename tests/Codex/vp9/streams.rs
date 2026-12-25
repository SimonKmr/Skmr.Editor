//! Decodes small streams, whose expected results were calculated with libvpx.

use codex_common::{Chroma, Decoder, Error, Frame};
use codex_vp9::Vp9Decoder;

/// Name, number of pictures and checksum. The random streams have valid headers in front of random data, so they use
/// combinations of features which an encoder does not: scaled references, segments, intra only frames ...
const STREAMS: &[(&str, usize, u64)] = &[
    ("422", 9, 0xe6e427c493b7b185),
    ("444_12bit", 9, 0x64eb6fb2e995fbcb),
    ("alternate", 45, 0x1f47d439cc4d72ff),
    ("lossless", 6, 0x1969b28c78c9996b),
    ("odd_10bit", 12, 0xa9260ced6557e4c9),
    ("random_0", 8, 0x1fb52e4ad4b87ada),
    ("random_1", 6, 0xd17305389a78332c),
    ("random_2", 7, 0x4834e7d7eebfab95),
    ("scaled", 33, 0x8ebec92d13ceeea5),
    ("tiles", 5, 0x57f29ad6cc807246),
];

fn load(name: &str) -> Vec<Vec<u8>> {
    let path = format!("{}/../../../tests/Codex/vp9/data/{name}.ivf", env!("CARGO_MANIFEST_DIR"));
    let data = std::fs::read(path).unwrap();
    let mut rest = &data[32..];
    let mut packets = Vec::new();
    while !rest.is_empty() {
        let size = u32::from_le_bytes(rest[..4].try_into().unwrap()) as usize;
        packets.push(rest[12..12 + size].to_vec());
        rest = &rest[12 + size..];
    }
    packets
}

/// FNV-1a, but for whole numbers
fn checksum(values: impl Iterator<Item = u64>) -> u64 {
    values.fold(0xcbf29ce484222325, |sum, value| (sum ^ value).wrapping_mul(0x100000001b3))
}

fn frame_checksum(frame: &Frame) -> u64 {
    checksum(frame.planes.iter().flat_map(|plane| &plane.data).map(|&sample| sample as u64))
}

fn decode(decoder: &mut Vp9Decoder, name: &str) -> (usize, u64) {
    let mut checksums = Vec::new();
    for (i, packet) in load(name).iter().enumerate() {
        for frame in decoder.decode(packet, i as i64).unwrap() {
            assert_eq!(frame.timestamp, i as i64);
            checksums.push(frame_checksum(&frame));
        }
    }
    assert!(decoder.flush().unwrap().is_empty());
    (checksums.len(), checksum(checksums.into_iter()))
}

#[test]
fn same_pictures_as_libvpx() {
    // One decoder for all, so that it has to get along with changes of the format.
    for threads in [1, 3] {
        let mut decoder = Vp9Decoder::with_threads(threads);
        for &(name, count, sum) in STREAMS {
            assert_eq!(decode(&mut decoder, name), (count, sum), "{name} with {threads} threads");
        }
    }
}

#[test]
fn properties_of_frames() {
    let first = |name| Vp9Decoder::new().decode(&load(name)[0], 0).unwrap().remove(0);
    let frame = first("odd_10bit");
    assert_eq!((frame.width, frame.height, frame.bit_depth, frame.chroma), (99, 75, 10, Chroma::Yuv420));
    assert_eq!((frame.planes[1].width, frame.planes[1].height), (50, 38));
    let frame = first("444_12bit");
    assert_eq!((frame.bit_depth, frame.chroma, frame.planes[2].width), (12, Chroma::Yuv444, 80));
    let frame = first("422");
    assert_eq!((frame.chroma, frame.planes[1].width, frame.planes[1].height), (Chroma::Yuv422, 41, 66));
}

#[test]
fn needs_a_key_frame() {
    let packets = load("odd_10bit");
    let mut decoder = Vp9Decoder::new();
    assert!(decoder.decode(&packets[1], 0).is_err());
    assert!(decoder.decode(&packets[0], 0).is_ok());
    assert!(decoder.decode(&packets[1], 0).is_ok());
    decoder.reset();
    assert!(decoder.decode(&packets[1], 0).is_err());
    assert!(matches!(decoder.decode(&[], 0), Ok(frames) if frames.is_empty()));
}

#[test]
fn huge_picture_is_refused() {
    // A key frame with 65536 x 65536 samples
    let data = [0x82, 0x49, 0x83, 0x42, 0x0f, 0xff, 0xff, 0xff, 0xf0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0];
    assert!(matches!(Vp9Decoder::new().decode(&data, 0), Err(Error::Invalid(_) | Error::Unsupported(_))));
}

/// A compressed header that needs more bits than it has must not lead to a picture.
#[test]
fn short_compressed_header() {
    let frame = |size: u8| {
        // A lossless key frame with one sample, the first bits say that there are new probabilities.
        let mut data = vec![0x82, 0x49, 0x83, 0x42, 0, 0, 0, 0, 0, 0, 0, 0, 0, size, 0x7f];
        data.resize(14 + size as usize + 20, 0);
        data
    };
    assert_eq!(Vp9Decoder::new().decode(&frame(100), 0).unwrap().len(), 1);
    assert!(matches!(Vp9Decoder::new().decode(&frame(1), 0), Err(Error::Invalid(_))));
}

/// Only checks that nothing panics, the pictures can be anything.
#[test]
fn damaged_data() {
    let mut state = 1u64;
    let mut random = |end: usize| {
        state = state.wrapping_mul(6364136223846793005).wrapping_add(1442695040888963407);
        (state >> 33) as usize % end
    };
    for &(name, ..) in STREAMS {
        let packets = load(name);
        for round in 0..40 {
            let mut decoder = Vp9Decoder::with_threads(1 + round % 2);
            for packet in packets.iter().take(12) {
                let mut packet = packet.clone();
                match random(8) {
                    0 => packet.truncate(random(packet.len())),
                    1 => {
                        let start = random(packet.len().min(20));
                        packet[start] ^= 1 << random(8);
                    }
                    2 => (0..5).for_each(|_| {
                        let i = random(packet.len());
                        packet[i] = random(256) as u8;
                    }),
                    _ => {}
                }
                let _ = decoder.decode(&packet, 0);
            }
        }
    }
}
