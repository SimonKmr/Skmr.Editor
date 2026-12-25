//! Decodes small videos and compares the pictures with checksums.
//!
//! The `syntax_` ones contain random syntax elements that no usual encoder writes, all others were made with x264.
//! The pictures of all of them were compared with another decoder.

use codex_common::{Chroma, Decoder, Error, Frame};
use codex_h264::H264Decoder;
use std::path::Path;
use std::sync::Arc;

/// Name, number of pictures and checksum
const STREAMS: &[(&str, usize, u64)] = &[
    ("baseline", 10, 0xd05cf2a0cea96ef1),
    // Its direct prediction refers to a picture that is not in the list, like x264 does it with direct=none.
    ("direct_none", 4, 0x8b77089986849502),
    ("high", 10, 0xbdde4ae889703cb8),
    ("high10", 6, 0x26cdfd7fcfec81db),
    ("high422", 6, 0xf270ffa23e1691ff),
    ("lossless", 3, 0xb385643b8cdefeb4),
    ("main", 14, 0xb17dceadc11738e3),
    ("mbaff", 8, 0x3376c7b66ebf8fc3),
    ("open_gop", 30, 0xb0a2be18b3428a65),
    ("refresh", 30, 0x06584bbeaa34eed2),
    ("refresh_b", 40, 0xb194fafcdcd05faa),
    ("syntax_cavlc", 5, 0x2529d3f5d025a616),
    ("syntax_field422", 4, 0xe79e96da4a1882cc),
    ("syntax_fields_mmco", 7, 0xa7394fbe492b74da),
    ("syntax_gaps", 8, 0xe828600abd34fa19),
    ("syntax_gray", 4, 0xc4cd809013021df0),
    ("syntax_mbaff", 5, 0xedbbe0f3cce28055),
    ("syntax_paff", 6, 0x6f92bc587ed59173),
    ("syntax_poc1", 6, 0x59a6f1e18552a15f),
    ("syntax_poc2", 6, 0xb949935d8f8eaca7),
];

const SEI: u8 = 6;
const SPS: u8 = 7;
const PPS: u8 = 8;

type Unit<'a> = Vec<&'a [u8]>;

fn read(name: &str) -> Vec<u8> {
    std::fs::read(Path::new(env!("CARGO_MANIFEST_DIR")).join(format!("../../../tests/Codex/h264/data/{name}.h264"))).unwrap()
}

fn kind(nal: &[u8]) -> u8 {
    nal[0] & 31
}

fn is_slice(nal: &[u8]) -> bool {
    matches!(kind(nal), 1 | 5)
}

fn nals(stream: &[u8]) -> Unit<'_> {
    let starts: Vec<usize> = (0..stream.len().saturating_sub(2)).filter(|&i| stream[i..i + 3] == [0, 0, 1]).collect();
    let ends = starts.iter().skip(1).copied().chain([stream.len()]);
    let nals = starts.iter().zip(ends).map(|(&start, end)| &stream[start + 3..end]);
    nals.map(|nal| nal.strip_suffix(&[0]).unwrap_or(nal)).filter(|nal| !nal.is_empty()).collect()
}

/// The NAL units of every picture. A new one begins with the slice for the first macroblock, or with what is in front of it.
fn units(stream: &[u8]) -> Vec<Unit<'_>> {
    let mut units = vec![Vec::new()];
    let mut has_picture = false;
    for nal in nals(stream) {
        if has_picture && (!is_slice(nal) || nal.get(1).is_some_and(|byte| byte & 128 != 0)) {
            units.push(Vec::new());
            has_picture = false;
        }
        has_picture |= is_slice(nal);
        units.last_mut().unwrap().push(nal);
    }
    units
}

fn with_start_codes(nals: &[&[u8]]) -> Vec<u8> {
    nals.iter().flat_map(|nal| [&[0, 0, 1], *nal].concat()).collect()
}

fn with_lengths(nals: &[&[u8]]) -> Vec<u8> {
    nals.iter().flat_map(|nal| [&(nal.len() as u32).to_be_bytes(), *nal].concat()).collect()
}

fn parameter_sets(stream: &[u8]) -> Unit<'_> {
    [SPS, PPS].map(|wanted| nals(stream).into_iter().find(|nal| kind(nal) == wanted).unwrap()).to_vec()
}

/// Content of an avcC box
fn config(sets: &[&[u8]]) -> Vec<u8> {
    let mut out = vec![1, sets[0][1], sets[0][2], sets[0][3], 0xff];
    for (set, count) in sets.iter().zip([0xe1, 1]) {
        out.push(count);
        out.extend((set.len() as u16).to_be_bytes());
        out.extend(*set);
    }
    out
}

/// The time of a picture is its position in `units`.
fn decode(decoder: &mut H264Decoder, units: impl IntoIterator<Item = (usize, Vec<u8>)>) -> Vec<Arc<Frame>> {
    let mut frames = Vec::new();
    for (time, unit) in units {
        frames.extend(decoder.decode(&unit, time as i64).unwrap());
    }
    frames.extend(decoder.flush().unwrap());
    frames
}

fn decode_stream(stream: &[u8], threads: usize) -> Vec<Arc<Frame>> {
    let units = units(stream);
    decode(&mut H264Decoder::with_threads(threads), units.iter().map(|unit| with_start_codes(unit)).enumerate())
}

/// FNV-1a of all samples
fn checksum(frames: &[Arc<Frame>]) -> u64 {
    let samples = frames.iter().flat_map(|frame| &frame.planes).flat_map(|plane| &plane.data);
    samples.fold(0xcbf29ce484222325, |hash, &sample| (hash ^ sample as u64).wrapping_mul(0x100000001b3))
}

#[test]
fn pictures_are_exact() {
    let mut wrong = Vec::new();
    for &(name, count, expected) in STREAMS {
        let stream = read(name);
        for threads in [1, 4] {
            let frames = decode_stream(&stream, threads);
            let result = (frames.len(), checksum(&frames));
            if result != (count, expected) {
                wrong.push(format!("{name:?}, {}, {:#018x} with {threads} threads", result.0, result.1));
            }
        }
    }
    assert!(wrong.is_empty(), "{wrong:#?}");
}

#[test]
fn describes_pictures() {
    let frames = decode_stream(&read("high10"), 1);
    let (frame, color) = (&frames[0], frames[0].color);
    assert_eq!((frame.width, frame.height, frame.bit_depth, frame.chroma), (80, 64, 10, Chroma::Yuv420));
    assert_eq!((color.primaries, color.transfer, color.matrix, color.is_full_range), (9, 18, 9, false));

    // Not a multiple of the size of a macroblock
    let frames = decode_stream(&read("main"), 1);
    let frame = &frames[0];
    assert_eq!((frame.width, frame.height, frame.bit_depth), (150, 82, 8));
    assert_eq!((frame.planes[1].width, frame.planes[1].height, frame.planes[1].data.len()), (75, 41, 75 * 41));

    let chroma = |name| decode_stream(&read(name), 1)[0].chroma;
    assert_eq!([chroma("syntax_gray"), chroma("high422"), chroma("lossless")], [Chroma::Monochrome, Chroma::Yuv422, Chroma::Yuv444]);
}

/// The timestamps belong to the pictures, not to the order in which they are returned.
#[test]
fn keeps_timestamps() {
    let frames = decode_stream(&read("main"), 3);
    let mut times: Vec<i64> = frames.iter().map(|frame| frame.timestamp).collect();
    assert!(!times.is_sorted());
    times.sort();
    assert_eq!(times, (0..14).collect::<Vec<i64>>());
}

#[test]
fn reads_samples_of_mp4() {
    for name in ["main", "mbaff"] {
        let stream = read(name);
        let units = units(&stream);
        let expected = decode_stream(&stream, 1);
        let sets = parameter_sets(&stream);
        // The parameter sets are only in the box, or only in the samples
        let without_sets = units.iter().map(|unit| unit.iter().copied().filter(|nal| ![SPS, PPS].contains(&kind(nal))).collect::<Unit>());
        let mut decoder = H264Decoder::with_threads(2);
        decoder.set_config(&config(&sets)).unwrap();
        assert!(decode(&mut decoder, without_sets.map(|unit| with_lengths(&unit)).enumerate()) == expected);

        let mut decoder = H264Decoder::with_threads(2);
        decoder.set_config(&[1, sets[0][1], sets[0][2], sets[0][3], 0xff, 0xe0, 0]).unwrap();
        assert!(decode(&mut decoder, units.iter().map(|unit| with_lengths(unit)).enumerate()) == expected);
    }
}

#[test]
fn starts_at_every_keyframe() {
    for (name, expected_count) in [("open_gop", 2), ("baseline", 1), ("refresh", 3), ("refresh_b", 4)] {
        let stream = read(name);
        let units = units(&stream);
        let sets = parameter_sets(&stream);
        let all = decode_stream(&stream, 1);
        let mut decoder = H264Decoder::with_threads(3);
        let mut count = 0;
        for start in 1..units.len() {
            // IDR pictures and the ones with a recovery point, which is in front of every other I picture of x264
            if !units[start].iter().any(|nal| kind(nal) == 5 || (kind(nal) == SEI && nal[1] == 6)) {
                continue;
            }
            count += 1;
            // Something else before, which is forgotten
            decoder.decode(&with_start_codes(&units[0]), 0).unwrap();
            decoder.reset();
            decoder.decode(&with_start_codes(&sets), 0).unwrap();
            let frames = decode(&mut decoder, units.iter().map(|unit| with_start_codes(unit)).enumerate().skip(start));
            if name.starts_with("refresh") {
                // Only the pictures after the whole area was renewed. With B-frames the next renewal begins before that.
                assert!(frames.len() + start + 20 >= units.len() && all.ends_with(&frames), "from {start}");
            } else {
                // Pictures that are shown before the keyframe need the ones before it, all others are the same.
                let first = all.iter().position(|frame| frame.timestamp == start as i64).unwrap();
                assert!(frames == all[first..], "from {start}");
            }
        }
        assert_eq!(count, expected_count, "{name}");
    }
}

#[test]
fn needs_a_keyframe_first() {
    let stream = read("main");
    let units = units(&stream);
    let mut decoder = H264Decoder::with_threads(1);
    decoder.decode(&with_start_codes(&parameter_sets(&stream)), 0).unwrap();
    assert!(matches!(decoder.decode(&with_start_codes(&units[1]), 0), Err(Error::Invalid(_))));
    assert!(decoder.flush().unwrap().is_empty());
}

/// Videos with other sizes and formats can follow each other without a reset.
#[test]
fn changes_the_format() {
    let streams = ["high", "main", "high422", "syntax_gray", "baseline"].map(read);
    let expected: Vec<_> = streams.iter().flat_map(|stream| decode_stream(stream, 1)).collect();
    let all = streams.iter().flat_map(|stream| units(stream).into_iter().enumerate());
    let frames = decode(&mut H264Decoder::with_threads(3), all.map(|(time, unit)| (time, with_start_codes(&unit))));
    assert!(frames == expected);
}

/// The baseline profile allows the slices of a picture in any order.
#[test]
fn accepts_slices_in_any_order() {
    let stream = read("baseline");
    let units = units(&stream).into_iter().map(|mut unit| {
        let first = unit.iter().position(|nal| is_slice(nal)).unwrap();
        assert_eq!(unit.len() - first, 3);
        unit[first..].reverse();
        with_start_codes(&unit)
    });
    assert!(decode(&mut H264Decoder::with_threads(2), units.enumerate()) == decode_stream(&stream, 1));
}

/// `units` separates the fields, but usually both come together.
#[test]
fn accepts_several_pictures_at_once() {
    let stream = read("syntax_paff");
    let frames = decode(&mut H264Decoder::with_threads(2), [(0, stream.clone())]);
    let expected = decode_stream(&stream, 1);
    assert!(frames.len() == 6 && frames.iter().zip(&expected).all(|(a, b)| a.planes == b.planes));
}

/// Nothing may panic or take forever, and good data works again afterwards.
#[test]
fn survives_damaged_data() {
    let mut random = 1u32;
    let mut next = |end: usize| {
        random ^= random << 13;
        random ^= random >> 17;
        random ^= random << 5;
        random as usize % end
    };
    for &(name, count, expected) in STREAMS {
        let stream = read(name);
        let mut decoder = H264Decoder::with_threads(2);
        for _ in 0..6 {
            let mut damaged = stream.clone();
            for _ in 0..1 + next(20) {
                damaged[next(stream.len())] ^= 1 << next(8);
            }
            damaged.truncate(stream.len() - next(stream.len() / 4));
            for unit in units(&damaged) {
                let _ = decoder.decode(&with_start_codes(&unit), 0);
            }
            let _ = decoder.flush();
        }
        decoder.reset();
        let frames = decode(&mut decoder, units(&stream).iter().map(|unit| with_start_codes(unit)).enumerate());
        assert_eq!((frames.len(), checksum(&frames)), (count, expected), "{name}");
    }

    let stream = read("main");
    let sets = parameter_sets(&stream);
    let config = config(&sets);
    for size in 0..config.len() {
        assert!(H264Decoder::with_threads(1).set_config(&config[..size]).is_err(), "{size} bytes");
    }
    let sample = with_lengths(&units(&stream)[0]);
    for size in (1..sample.len()).step_by(7) {
        let mut decoder = H264Decoder::with_threads(1);
        decoder.set_config(&config).unwrap();
        let _ = decoder.decode(&sample[..size], 0);
        let _ = decoder.flush();
    }
}
