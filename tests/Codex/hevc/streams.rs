//! Decodes small videos and compares the pictures with checksums.
//!
//! `bits12`, `main`, `main10_hdr`, `open_gop` and `tools` were made with x265. The `syntax_` ones contain random syntax elements
//! that no usual encoder writes. The pictures of all of them were compared with another decoder.

use codex_common::{Chroma, Decoder, Error, Frame};
use codex_hevc::HevcDecoder;
use std::path::Path;
use std::sync::Arc;

/// Name, number of pictures and checksum
const STREAMS: &[(&str, usize, u64)] = &[
    ("bits12", 3, 0xc214abb4d0f84613),
    ("main", 12, 0x2260095290c8a8f4),
    ("main10_hdr", 8, 0x95f2b706f41c92de),
    ("open_gop", 24, 0x15e9a1e26715e0dc),
    ("syntax_long_term", 6, 0x37ebfa28f0971a6e),
    ("syntax_lossless", 6, 0xe1690b52409f604d),
    ("syntax_pcm", 6, 0xda5add7a90abd9cb),
    ("syntax_pcm10", 5, 0xbc96b9060eb3b0eb),
    ("syntax_tiles", 6, 0xeeebb317ba524b7b),
    ("syntax_tiles2", 7, 0x6b4c5dd14173e69a),
    ("syntax_wavefront", 5, 0xa93c12ff9a38aedd),
    ("tools", 5, 0xcdd79e2a57b2bd26),
];

fn read(name: &str) -> Vec<u8> {
    std::fs::read(Path::new(env!("CARGO_MANIFEST_DIR")).join(format!("../../../tests/Codex/hevc/data/{name}.h265"))).unwrap()
}

fn starts(stream: &[u8]) -> Vec<usize> {
    (0..stream.len().saturating_sub(2)).filter(|&i| stream[i..i + 3] == [0, 0, 1]).collect()
}

fn nals(stream: &[u8]) -> Vec<&[u8]> {
    let starts = starts(stream);
    let ends = starts.iter().skip(1).copied().chain([stream.len()]);
    let nals = starts.iter().zip(ends).map(|(&start, end)| &stream[start + 3..end]);
    nals.map(|nal| nal.strip_suffix(&[0]).unwrap_or(nal)).collect()
}

fn kind(nal: &[u8]) -> u8 {
    nal[0] >> 1 & 63
}

fn is_parameter_set(nal: &&[u8]) -> bool {
    (32..=34).contains(&kind(nal))
}

/// The NAL units of every picture. A new one begins with the first slice, or with what is in front of it.
fn units(stream: &[u8]) -> Vec<Vec<&[u8]>> {
    let mut units = vec![Vec::new()];
    let mut has_picture = false;
    for nal in nals(stream) {
        let is_slice = kind(nal) < 32;
        let is_new = if is_slice { nal[2] & 128 != 0 } else { !matches!(kind(nal), 36..=38 | 40) };
        if has_picture && is_new {
            units.push(Vec::new());
            has_picture = false;
        }
        has_picture |= is_slice;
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

/// The time of a picture is its position in `units`.
fn decode(decoder: &mut HevcDecoder, units: impl IntoIterator<Item = (usize, Vec<u8>)>) -> Vec<Arc<Frame>> {
    let mut frames = Vec::new();
    for (time, unit) in units {
        frames.extend(decoder.decode(&unit, time as i64).unwrap());
    }
    frames.extend(decoder.flush().unwrap());
    frames
}

fn decode_stream(stream: &[u8], threads: usize) -> Vec<Arc<Frame>> {
    let units = units(stream);
    decode(&mut HevcDecoder::with_threads(threads), units.iter().map(|unit| with_start_codes(unit)).enumerate())
}

/// FNV-1a of all samples
fn checksum(frames: &[Arc<Frame>]) -> u64 {
    let samples = frames.iter().flat_map(|frame| &frame.planes).flat_map(|plane| &plane.data);
    samples.fold(0xcbf29ce484222325, |hash, &sample| (hash ^ sample as u64).wrapping_mul(0x100000001b3))
}

#[test]
fn pictures_are_exact() {
    for &(name, count, expected) in STREAMS {
        let stream = read(name);
        for threads in [1, 4] {
            let frames = decode_stream(&stream, threads);
            assert_eq!((frames.len(), checksum(&frames)), (count, expected), "{name} with {threads} threads");
        }
    }
}

#[test]
fn describes_pictures() {
    let frames = decode_stream(&read("main10_hdr"), 1);
    let frame = &frames[0];
    assert_eq!((frame.width, frame.height, frame.bit_depth, frame.chroma), (150, 82, 10, Chroma::Yuv420));
    assert_eq!((frame.planes[1].width, frame.planes[1].height), (75, 41));
    let color = frame.color;
    assert_eq!((color.primaries, color.transfer, color.matrix, color.is_full_range), (9, 16, 9, false));
}

/// The timestamps belong to the pictures, not to the order in which they are returned.
#[test]
fn keeps_timestamps() {
    let frames = decode_stream(&read("open_gop"), 3);
    let mut times: Vec<i64> = frames.iter().map(|frame| frame.timestamp).collect();
    assert!(!times.is_sorted());
    times.sort();
    assert_eq!(times, (0..24).collect::<Vec<i64>>());
}

#[test]
fn starts_at_every_keyframe() {
    let stream = read("open_gop");
    let units = units(&stream);
    let sets: Vec<&[u8]> = nals(&stream).into_iter().filter(is_parameter_set).take(3).collect();
    let all = decode_stream(&stream, 1);
    let mut decoder = HevcDecoder::with_threads(3);
    let mut count = 0;
    for start in 1..units.len() {
        if !units[start].iter().any(|nal| (16..=21).contains(&kind(nal))) {
            continue;
        }
        count += 1;
        // Something else before, which is forgotten
        decoder.decode(&with_start_codes(&units[0]), 0).unwrap();
        decoder.reset();
        decoder.decode(&with_start_codes(&sets), 0).unwrap();
        let frames = decode(&mut decoder, units.iter().map(|unit| with_start_codes(unit)).enumerate().skip(start));
        // Pictures that are shown before the keyframe need the ones before it, all others are the same.
        let first = all.iter().position(|frame| frame.timestamp == start as i64).unwrap();
        assert!(frames == all[first..], "from {start}");
    }
    assert_eq!(count, 2);
}

/// Files can be cut and joined without decoding them, then the format changes and the next part does not have to begin with an IDR picture.
#[test]
fn decodes_joined_videos() {
    let units_of = |name: &str| units(&read(name)).iter().map(|unit| with_start_codes(unit)).collect::<Vec<_>>();
    let open = read("open_gop");
    let open_units = units(&open);
    let sets: Vec<&[u8]> = nals(&open).into_iter().filter(is_parameter_set).take(3).collect();
    let is_cra = |unit: &Vec<&[u8]>| unit.iter().any(|nal| kind(nal) == 21);
    let start = open_units.iter().position(is_cra).unwrap();
    let mut tail = vec![with_start_codes(&[&sets[..], &open_units[start]].concat())];
    tail.extend(open_units[start + 1..].iter().map(|unit| with_start_codes(unit)));

    for (first, second) in [("tools", units_of("main10_hdr")), ("main10_hdr", tail), ("syntax_tiles", units_of("bits12"))] {
        for threads in [1, 3] {
            let decode = |units: &[Vec<u8>]| decode(&mut HevcDecoder::with_threads(threads), units.iter().cloned().map(|unit| (0, unit)));
            let first = units_of(first);
            let expected = [decode(&first), decode(&second)].concat();
            assert!(decode(&[&first[..], &second].concat()) == expected);
        }
    }
}

/// When a new parameter set can not be used, the pictures after it are not decoded with an old one.
#[test]
fn does_not_use_old_parameter_sets() {
    let stream = read("main");
    let mut decoder = HevcDecoder::with_threads(1);
    let frames = decode(&mut decoder, units(&stream).iter().map(|unit| with_start_codes(unit)).enumerate());
    assert_eq!(frames.len(), 12);
    let nals = nals(&stream);
    let sps = nals.iter().position(|nal| kind(nal) == 33).unwrap();
    let mut data = nals[sps].to_vec();
    // Chroma format 4:4:4 with separate planes, after the profile: 1 00100 1
    data[18] = 0b1001_0010;
    let changed = [&nals[..sps], &[&data], &nals[sps + 1..]].concat();
    assert!(matches!(decoder.decode(&with_start_codes(&changed), 0), Err(Error::Unsupported(_))));
    assert!(decoder.flush().map_or(true, |frames| frames.is_empty()));
}

#[test]
fn reads_samples_of_mp4() {
    for name in ["main", "main10_hdr"] {
        let stream = read(name);
        let units = units(&stream);
        let sets: Vec<&[u8]> = nals(&stream).into_iter().filter(is_parameter_set).take(3).collect();
        let mut config = vec![0; 23];
        (config[0], config[21], config[22]) = (1, 3, sets.len() as u8);
        for set in sets {
            config.extend([kind(set), 0, 1, 0, set.len() as u8]);
            config.extend(set);
        }
        // hvc1 has the parameter sets only in the header, hev1 can repeat them.
        for is_repeated in [false, true] {
            let mut decoder = HevcDecoder::with_threads(2);
            decoder.set_config(&config).unwrap();
            let samples = units.iter().map(|unit| {
                with_lengths(&unit.iter().copied().filter(|nal| is_repeated || !is_parameter_set(nal)).collect::<Vec<_>>())
            });
            assert!(decode(&mut decoder, samples.enumerate()) == decode_stream(&stream, 1), "{name}");
        }
        for length in 0..config.len() {
            let _ = HevcDecoder::with_threads(1).set_config(&config[..length]);
        }
    }
}

/// Layers above the first one and the additional data of Dolby Vision are ignored.
#[test]
fn ignores_other_layers() {
    let stream = read("main10_hdr");
    let units = units(&stream);
    let changed = units.iter().map(|unit| {
        let mut data = with_start_codes(unit);
        let slice = unit.iter().find(|nal| kind(nal) < 32).unwrap();
        data.extend([&[0, 0, 1, slice[0], slice[1] | 8], &slice[2..]].concat());
        data.extend([0, 0, 1, 62 << 1, 1, 25, 8, 9, 0, 0, 1, 63 << 1, 1, 200, 7]);
        data
    });
    assert!(decode(&mut HevcDecoder::with_threads(1), changed.enumerate()) == decode_stream(&stream, 1));
}

#[test]
fn reports_missing_pictures() {
    let stream = read("main");
    let units = units(&stream);
    let mut decoder = HevcDecoder::with_threads(1);
    assert!(decoder.decode(&with_start_codes(&units[1]), 0).is_err());
    let rest = units.iter().take(1).chain(units.iter().skip(2));
    let results: Vec<bool> = rest.map(|unit| decoder.decode(&with_start_codes(unit), 0).is_ok()).collect();
    assert!(results[0] && results.contains(&false));
}

#[test]
fn survives_damage() {
    let mut random = 12345u64;
    let mut next = |end: usize| {
        random ^= random << 13;
        random ^= random >> 7;
        random ^= random << 17;
        (random >> 16) as usize % end
    };
    for &(name, ..) in STREAMS {
        let stream = read(name);
        for round in 0..15 {
            let mut data = stream.clone();
            match round % 3 {
                0 => data.truncate(next(stream.len())),
                1 => (0..=next(10)).for_each(|_| data[next(stream.len())] ^= 1 << next(8)),
                // Mostly the headers
                _ => (0..=next(10)).for_each(|_| data[next(200)] = next(256) as u8),
            }
            let mut decoder = HevcDecoder::with_threads(1 + round % 2);
            let mut cuts = starts(&data);
            cuts.push(data.len());
            for (i, cut) in cuts.windows(2).enumerate() {
                let _ = decoder.decode(&data[cut[0]..cut[1]], i as i64);
            }
            let _ = decoder.flush();
        }
    }
}
