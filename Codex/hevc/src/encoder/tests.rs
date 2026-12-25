//! Decodes what was encoded, and compares it with the pictures that the encoder uses as references.

use super::*;
use crate::HevcDecoder;
use codex_common::{Color, Decoder, Plane};

/// Texture and flat areas that move in different directions, and some noise
fn picture(width: usize, height: usize, bit_depth: u8, time: usize) -> Frame {
    let max = (1 << bit_depth) - 1;
    let plane = |w: usize, h: usize, kind: usize| {
        let mut plane = Plane::new(w, h, 0);
        for (i, value) in plane.data.iter_mut().enumerate() {
            let (x, y) = (i % w, i / w);
            let wave = |value: usize| (value as f64 / (9.0 + kind as f64)).sin();
            let noise = (((i * 7919 + time * 104729) * 2654435761) >> 20) & 7;
            let sample = if y < h / 3 {
                0.5 + 0.3 * wave(x + 3 * time) * wave(y * 2 + time)
            } else if (x + 400 - time) % 40 < 20 {
                0.2 + 0.01 * (y % 16) as f64
            } else {
                0.8 - 0.4 * wave(x * x / 50 + time)
            };
            *value = ((sample * max as f64) as i32 + if x > w / 2 { noise as i32 } else { 0 }).clamp(0, max) as u16;
        }
        plane
    };
    Frame {
        width,
        height,
        bit_depth,
        chroma: Chroma::Yuv420,
        color: Color { primaries: 9, transfer: 16, matrix: 9, is_full_range: false },
        planes: vec![plane(width, height, 0), plane(width / 2, height / 2, 1), plane(width / 2, height / 2, 2)],
        timestamp: time as i64 * 100,
    }
}

/// Encodes and decodes some pictures. Returns the size and the average squared error of luma.
fn check(settings: Settings, width: usize, height: usize, bit_depth: u8, count: usize) -> (usize, f64) {
    let mut encoder = HevcEncoder::new(settings);
    let mut packets = Vec::new();
    let sources: Vec<Frame> = (0..count).map(|time| picture(width, height, bit_depth, time)).collect();
    for source in &sources {
        packets.extend(encoder.encode(source).unwrap());
    }
    packets.extend(encoder.code(true).unwrap());
    let mut pictures = encoder.stream.take().unwrap().pictures;
    pictures.sort_by_key(|entry| entry.0);

    let mut decoder = HevcDecoder::with_threads(2);
    let mut frames = Vec::new();
    for packet in &packets {
        frames.extend(decoder.decode(&packet.data, packet.timestamp).unwrap());
    }
    frames.extend(decoder.flush().unwrap());
    assert_eq!((frames.len(), pictures.len(), packets.len()), (count, count, count));
    let mut error = 0.0;
    for ((frame, source), (timestamp, picture)) in frames.iter().zip(&sources).zip(&pictures) {
        assert_eq!((frame.timestamp, *timestamp, frame.color), (source.timestamp, source.timestamp, source.color));
        assert_eq!((frame.width, frame.height, frame.bit_depth), (width, height, bit_depth));
        for (i, plane) in frame.planes.iter().enumerate() {
            let stride = width.next_multiple_of(8) >> (i > 0) as usize;
            let coded: Vec<u16> = (0..height.div_ceil(64)).flat_map(|y| picture.row(y).planes[i].iter().copied()).collect();
            for y in 0..plane.height {
                let expected = &coded[y * stride..][..plane.width];
                if let Some(x) = (0..plane.width).find(|&x| plane.row(y)[x] != expected[x]) {
                    panic!("picture {timestamp}, component {i}, {x},{y}: {} instead of {}", plane.row(y)[x], expected[x]);
                }
            }
        }
        let samples = frame.planes[0].data.iter().zip(&source.planes[0].data);
        error += samples.map(|(&a, &b)| (a as f64 - b as f64).powi(2)).sum::<f64>() / (width * height * count) as f64;
    }
    (packets.iter().map(|packet| packet.data.len()).sum(), error)
}

fn settings(quality: u8) -> Settings {
    Settings { rate: Rate::Quality(quality), threads: 3, ..Settings::default() }
}

#[test]
fn keyframes_only() {
    for quality in [0, 12, 30, 51] {
        check(Settings { keyframe_interval: 1, ..settings(quality) }, 192, 136, 8, 2);
    }
    let (_, error) = check(Settings { keyframe_interval: 1, ..settings(4) }, 192, 136, 8, 1);
    assert!(error < 0.5, "{error}");
}

#[test]
fn earlier_pictures() {
    for quality in [0, 20, 34, 51] {
        check(Settings { b_frames: 0, ..settings(quality) }, 192, 136, 8, 6);
    }
}

#[test]
fn earlier_and_later_pictures() {
    for (b_frames, count) in [(1, 6), (3, 10), (7, 20)] {
        check(Settings { b_frames, ..settings(27) }, 192, 136, 8, count);
    }
}

#[test]
fn sizes_and_speeds() {
    for (width, height) in [(16, 16), (64, 64), (66, 70), (130, 34), (258, 130), (18, 200)] {
        for speed in [Speed::Best, Speed::Good, Speed::Fast] {
            check(Settings { speed, b_frames: 2, ..settings(25) }, width, height, 8, 5);
        }
    }
}

#[test]
fn ten_bits() {
    for quality in [0, 25, 45] {
        check(settings(quality), 200, 120, 10, 6);
    }
}

#[test]
fn different_qps_in_a_picture() {
    for (quality, bit_depth) in [(3, 8), (26, 10), (49, 8)] {
        check(Settings { adaptive_qp: true, ..settings(quality) }, 210, 130, bit_depth, 6);
    }
}

#[test]
fn average_rate() {
    let mut encoder = HevcEncoder::new(Settings { rate: Rate::Average(300_000), b_frames: 3, keyframe_interval: 40, ..settings(0) });
    let mut packets: Vec<Packet> = (0..120).flat_map(|time| encoder.encode(&picture(128, 96, 8, time)).unwrap()).collect();
    packets.extend(encoder.flush().unwrap());
    let bits = packets.iter().map(|packet| packet.data.len() * 8).sum::<usize>() / 4;
    assert!((255_000..345_000).contains(&bits), "{bits}");
}

#[test]
fn threads_do_not_change_the_result() {
    let encode = |threads: usize| {
        let mut encoder = HevcEncoder::new(Settings { threads, ..settings(26) });
        let mut packets: Vec<Packet> = (0..6).flat_map(|time| encoder.encode(&picture(320, 200, 8, time)).unwrap()).collect();
        packets.extend(encoder.flush().unwrap());
        packets
    };
    let first = encode(1);
    assert!(first == encode(2) && first == encode(4));
    assert!(first[0].is_keyframe && first.iter().skip(1).all(|packet| !packet.is_keyframe));
}

#[test]
fn containers() {
    let mut encoder = HevcEncoder::new(settings(30));
    let mut packets: Vec<Packet> = (0..5).flat_map(|time| encoder.encode(&picture(128, 96, 10, time)).unwrap()).collect();
    packets.extend(encoder.flush().unwrap());
    let config = config_box(&packets[0].data).unwrap();
    assert_eq!((config[0], config[1] & 31, config[17] & 7, config[21] & 3, config[22]), (1, 2, 2, 3, 3));
    let mut decoder = HevcDecoder::with_threads(1);
    decoder.set_config(&config).unwrap();
    let mut frames = Vec::new();
    for packet in &packets {
        frames.extend(decoder.decode(&length_prefixed(&packet.data).unwrap(), packet.timestamp).unwrap());
    }
    frames.extend(decoder.flush().unwrap());
    assert_eq!(frames.len(), 5);
    assert!(config_box(&packets[1].data).is_err());
}

#[test]
fn wrong_input() {
    let mut encoder = HevcEncoder::new(settings(30));
    let good = picture(32, 32, 8, 0);
    for bad in [
        Frame { bit_depth: 12, ..good.clone() },
        Frame { chroma: Chroma::Yuv444, ..good.clone() },
        Frame { width: 31, ..good.clone() },
        Frame { width: 64, ..good.clone() },
        Frame { planes: vec![], ..good.clone() },
    ] {
        assert!(encoder.encode(&bad).is_err());
    }
    let mut wild = good;
    wild.planes[0].data.fill(65535);
    assert!(encoder.encode(&wild).is_ok());
}
