//! Decodes small streams and compares checksums of all pictures.
//!
//! The expected pictures are the ones of libvpx. `random*` have random headers and data, `syntax*` were made by choosing
//! a random branch wherever the decoder reads a bit, so that they reach what an encoder rarely uses.

use codex_common::{Chroma, Decoder, Frame};
use codex_vp8::Vp8Decoder;

/// The frames of an IVF file
fn frames(mut file: &[u8]) -> Vec<&[u8]> {
    file = &file[32..];
    let mut frames = Vec::new();
    while let Some((size, rest)) = file.split_first_chunk::<4>() {
        let (frame, after) = rest[8..].split_at(u32::from_le_bytes(*size) as usize);
        frames.push(frame);
        file = after;
    }
    frames
}

/// FNV-1a over all values
fn add_to_checksum(checksum: u64, frame: &Frame) -> u64 {
    let values = frame.planes.iter().flat_map(|plane| &plane.data);
    values.fold(checksum, |sum, &value| (sum ^ value as u64).wrapping_mul(0x100_0000_01b3))
}

fn check(file: &[u8], pictures: usize, checksum: u64) {
    let mut decoder = Vp8Decoder::new();
    let mut count = 0;
    let mut sum = 0xcbf2_9ce4_8422_2325;
    for (i, data) in frames(file).into_iter().enumerate() {
        for frame in decoder.decode(data, i as i64).expect("correct stream") {
            assert_eq!((frame.timestamp, frame.bit_depth, frame.chroma), (i as i64, 8, Chroma::Yuv420));
            assert_eq!((frame.planes[0].width, frame.planes[0].height), (frame.width, frame.height));
            assert_eq!(frame.planes[2].width, frame.width.div_ceil(2));
            sum = add_to_checksum(sum, &frame);
            count += 1;
        }
    }
    assert_eq!((count, sum), (pictures, checksum), "got {count}, {sum:#x}");
}

macro_rules! streams {
    ($($name:ident: $pictures:literal, $checksum:literal;)*) => {
        $(#[test]
        fn $name() {
            check(include_bytes!(concat!("data/", stringify!($name), ".ivf")), $pictures, $checksum);
        })*
    };
}

streams! {
    altref: 32, 0x8c53_9269_7aa5_c689;
    partitions: 15, 0xc8dd_9c0e_538d_4eca;
    profile1: 15, 0xe1fd_2d02_bf7b_8cfc;
    profile2: 15, 0x112e_6357_4f72_1443;
    profile3: 15, 0x25c2_3129_1e10_9c38;
    random1: 11, 0xc22f_6c05_3045_7cf4;
    random2: 10, 0xa9de_9926_2be0_ec17;
    syntax1: 16, 0x8edd_0e90_3a1a_b7e1;
    syntax2: 16, 0xcf6a_c1f5_d276_64fc;
    syntax3: 16, 0x2874_5a42_d13e_b265;
}

const STREAM: &[u8] = include_bytes!("data/altref.ivf");

#[test]
fn empty_frame_repeats_the_picture() {
    let mut decoder = Vp8Decoder::new();
    assert!(decoder.decode(&[], 0).is_err());
    let first = decoder.decode(frames(STREAM)[0], 1).unwrap();
    let second = decoder.decode(&[], 2).unwrap();
    assert_eq!(second[0].timestamp, 2);
    assert_eq!(first[0].planes, second[0].planes);
}

#[test]
fn needs_a_keyframe() {
    let frames = frames(STREAM);
    let mut decoder = Vp8Decoder::new();
    assert!(decoder.decode(frames[1], 0).is_err());
    assert_eq!(decoder.decode(frames[0], 0).unwrap().len(), 1);
    decoder.reset();
    assert!(decoder.decode(frames[1], 0).is_err());
}

/// Also at the ones in the middle, with and without a reset before the jump.
#[test]
fn decoding_can_start_at_every_keyframe() {
    let frames = frames(include_bytes!("data/syntax1.ivf"));
    let mut decoder = Vp8Decoder::new();
    let expected: Vec<_> = frames.iter().map(|data| decoder.decode(data, 0).unwrap()).collect();
    let keyframes: Vec<usize> = (0..frames.len()).filter(|&i| frames[i][0] & 1 == 0).collect();
    assert!(keyframes.len() > 2);
    for start in keyframes {
        for with_reset in [true, false] {
            if with_reset {
                decoder.reset();
            }
            for i in start..frames.len() {
                assert!(decoder.decode(frames[i], 0).unwrap() == expected[i], "frame {i} after a start at {start}");
            }
        }
    }
}

#[test]
fn huge_size_without_data_is_an_error() {
    let mut data = frames(STREAM)[0].to_vec();
    data[6..10].fill(0xff);
    assert!(Vp8Decoder::new().decode(&data, 0).is_err());
}

/// Only the absence of panics matters, damaged frames can also be decoded to something.
#[test]
fn damaged_data_does_not_panic() {
    let mut random = 1u64;
    let mut next = |limit: usize| {
        random = random.wrapping_mul(6364136223846793005).wrapping_add(1442695040888963407);
        (random >> 33) as usize % limit
    };
    for file in [STREAM, include_bytes!("data/random1.ivf"), include_bytes!("data/syntax1.ivf")] {
        for _ in 0..40 {
            let mut decoder = Vp8Decoder::new();
            for data in frames(file) {
                let mut data = data.to_vec();
                for _ in 0..next(4) {
                    // The header is more interesting than the rest
                    let area = if next(2) == 0 { data.len() } else { data.len().min(40) };
                    data[next(area)] = next(256) as u8;
                }
                if next(6) == 0 {
                    data.truncate(next(data.len()));
                }
                let _ = decoder.decode(&data, 0);
            }
        }
    }
}
