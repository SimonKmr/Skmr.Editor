//! Whole videos, compared with the decoder

use super::group::Groups;
use super::*;
use crate::Vp9Decoder;
use codex_common::{Color, Decoder, Plane};

const QUALITY: Settings =
    Settings { rate: Rate::Quality(120), frame_rate: 30.0, keyframe_interval: 250, speed: Speed::Good, threads: 1 };

/// A background that moves slowly by fractions of a sample, a fast square, and noise in one part
fn frame(width: usize, height: usize, bit_depth: u8, scene: usize, time: usize) -> Frame {
    let max = (1 << bit_depth) - 1;
    let plane = |plane: usize| {
        let shift = (plane > 0) as usize;
        let (columns, rows) = (width.div_ceil(1 + shift), height.div_ceil(1 + shift));
        let sample = |x: usize, y: usize| {
            let (x, y) = ((x << shift) as f32, (y << shift) as f32);
            let (time, scene) = (time as f32, scene as f32);
            let (corner_x, corner_y) = (5.0 * time, 2.0 * time);
            if x >= corner_x && x < corner_x + 24.0 && y >= corner_y && y < corner_y + 20.0 {
                return if (x - corner_x) as usize / 4 % 2 == plane % 2 { 0.9 } else { 0.2 };
            }
            let wave = ((x + 0.4 * time) * (0.11 + 0.07 * scene)).sin() * ((y - 0.3 * time) * 0.09 + scene).cos();
            let noise = if x > 40.0 { ((x * 12.9 + y * 78.2 + time * 3.7).sin() * 43758.5).fract() } else { 0.0 };
            0.5 + 0.3 * wave + 0.05 * noise + 0.02 * plane as f32
        };
        let samples = (0..rows).flat_map(|y| (0..columns).map(move |x| (x, y)));
        let data = samples.map(|(x, y)| (sample(x, y) * max as f32) as u16).collect();
        Plane { width: columns, height: rows, data }
    };
    let planes = vec![plane(0), plane(1), plane(2)];
    let color = Color::default();
    Frame { width, height, bit_depth, chroma: Chroma::Yuv420, color, planes, timestamp: time as i64 }
}

fn video(width: usize, height: usize, bit_depth: u8, count: usize) -> Vec<Frame> {
    (0..count).map(|time| frame(width, height, bit_depth, 0, time)).collect()
}

fn encode(settings: Settings, frames: &[Frame]) -> Vec<Packet> {
    let mut encoder = Vp9Encoder::new(settings);
    let mut packets: Vec<_> = frames.iter().flat_map(|frame| encoder.encode(frame).unwrap()).collect();
    packets.extend(encoder.flush().unwrap());
    packets
}

fn decode(packets: &[Packet]) -> Vec<Frame> {
    let mut decoder = Vp9Decoder::with_threads(1);
    packets
        .iter()
        .map(|packet| {
            let mut frames = decoder.decode(&packet.data, packet.timestamp).unwrap();
            assert_eq!(frames.len(), 1);
            Frame::clone(&frames.remove(0))
        })
        .collect()
}

/// Ratio of signal and noise of the brightness in dB
fn quality(a: &[Frame], b: &[Frame]) -> f64 {
    assert_eq!(a.len(), b.len());
    let (mut sum, mut count) = (0.0, 0);
    for (a, b) in a.iter().zip(b) {
        assert_eq!((a.width, a.height, a.bit_depth, a.timestamp), (b.width, b.height, b.bit_depth, b.timestamp));
        sum +=
            a.planes[0].data.iter().zip(&b.planes[0].data).map(|(&a, &b)| (a as f64 - b as f64).powi(2)).sum::<f64>();
        count += a.planes[0].data.len();
    }
    let max = (1 << a[0].bit_depth) as f64 - 1.0;
    10.0 * (max * max * count as f64 / sum.max(0.01)).log10()
}

/// The pictures of the encoder have to be the ones of the decoder.
fn check(settings: Settings, frames: &[Frame]) -> f64 {
    let format = Format { bit_depth: frames[0].bit_depth, shift_x: 1, shift_y: 1, color: frames[0].color };
    let picture = |frame| Picture::from_frame(frame, format).unwrap();
    let mut groups = Groups::new(&picture(&frames[0]), &settings);
    let mut packets = Vec::new();
    for frame in frames {
        groups.push(picture(frame), frame.timestamp);
        packets.extend(groups.encode(false).unwrap());
    }
    packets.extend(groups.encode(true).unwrap());
    let decoded = decode(&packets);
    let mut coded = groups.coded_frames();
    coded.sort_by_key(|frame| frame.timestamp);
    assert_eq!(coded.len(), frames.len());
    for (coded, decoded) in coded.iter().zip(&decoded) {
        assert!(coded == decoded, "frame {} {settings:?}", decoded.timestamp);
    }
    quality(frames, &decoded)
}

#[test]
fn same_pictures_as_the_decoder() {
    for speed in [Speed::Best, Speed::Good, Speed::Fast] {
        for (index, least) in [(1, 49.0), (60, 38.0), (150, 28.0), (255, 18.0)] {
            let quality = check(Settings { rate: Rate::Quality(index), speed, ..QUALITY }, &video(136, 88, 8, 11));
            assert!(quality > least, "{quality} dB with {index} and {speed:?}");
        }
    }
}

#[test]
fn all_sizes() {
    let sizes = [(1, 1), (2, 9), (8, 8), (17, 5), (33, 64), (65, 63), (72, 130), (99, 75)];
    for (i, (width, height)) in sizes.into_iter().enumerate() {
        let speed = [Speed::Good, Speed::Fast, Speed::Best][i % 3];
        for bit_depth in [8, 10] {
            check(Settings { speed, ..QUALITY }, &video(width, height, bit_depth, 6));
        }
    }
}

#[test]
fn quality_with_10_bits() {
    for (index, least) in [(1, 55.0), (60, 38.0), (150, 28.0)] {
        let quality = check(Settings { rate: Rate::Quality(index), ..QUALITY }, &video(128, 96, 10, 9));
        assert!(quality > least, "{quality} dB with {index}");
    }
}

#[test]
fn random_samples() {
    let mut state = 1u32;
    let mut frames = video(80, 72, 8, 5);
    for sample in frames.iter_mut().flat_map(|frame| &mut frame.planes).flat_map(|plane| &mut plane.data) {
        state = state.wrapping_mul(1664525).wrapping_add(1013904223);
        *sample = if state >> 31 == 0 { 0 } else { 255 };
    }
    for index in [1, 30, 200] {
        check(Settings { rate: Rate::Quality(index), ..QUALITY }, &frames);
    }
}

#[test]
fn threads_change_nothing() {
    let frames = video(1000, 80, 8, 4);
    let settings = |threads| Settings { speed: Speed::Fast, threads, ..QUALITY };
    let expected = encode(settings(1), &frames);
    for threads in [2, 5] {
        assert_eq!(encode(settings(threads), &frames), expected);
    }
}

#[test]
fn keyframes() {
    let mut frames = video(64, 64, 8, 40);
    // Another scene
    for time in 25..40 {
        frames[time] = frame(64, 64, 8, 3, time);
        frames[time].planes[0].data.iter_mut().for_each(|sample| *sample = 255 - *sample);
    }
    let packets = encode(Settings { keyframe_interval: 10, ..QUALITY }, &frames);
    let times: Vec<_> = packets.iter().filter(|packet| packet.is_keyframe).map(|packet| packet.timestamp).collect();
    assert_eq!(times, [0, 10, 20, 25, 35]);
    assert!(packets.iter().map(|packet| packet.timestamp).eq(0..40));
    // Every keyframe can be the start.
    for &time in &times {
        assert_eq!(decode(&packets[time as usize..]), decode(&packets)[time as usize..]);
    }
}

#[test]
fn average_bitrate() {
    let frames = video(160, 96, 8, 120);
    for bits in [60_000, 250_000] {
        let packets = encode(Settings { rate: Rate::Average(bits), speed: Speed::Fast, ..QUALITY }, &frames);
        let size: usize = packets.iter().map(|packet| packet.data.len()).sum();
        let rate = size as f64 * 8.0 * 30.0 / 120.0;
        assert!((rate / bits as f64 - 1.0).abs() < 0.25, "{rate} instead of {bits}");
    }
}

#[test]
fn another_format() {
    let mut frames = video(64, 48, 8, 5);
    frames.extend(video(50, 70, 10, 5));
    let mut gray = frame(50, 70, 10, 0, 0);
    gray.chroma = Chroma::Monochrome;
    gray.planes.truncate(1);
    frames.push(gray);
    let decoded = decode(&encode(QUALITY, &frames));
    assert_eq!(decoded.len(), 11);
    assert!(quality(&frames[..5], &decoded[..5]) > 30.0 && quality(&frames[5..10], &decoded[5..10]) > 30.0);
    assert!(decoded[10].planes[1].data.iter().all(|&sample| sample.abs_diff(512) < 40));
}

#[test]
fn refuses_wrong_frames() {
    let mut encoder = Vp9Encoder::new(QUALITY);
    let good = frame(16, 16, 8, 0, 0);
    let is_refused = |encoder: &mut Vp9Encoder, change: fn(&mut Frame)| {
        let mut frame = good.clone();
        change(&mut frame);
        encoder.encode(&frame).is_err()
    };
    assert!(is_refused(&mut encoder, |frame| frame.bit_depth = 12));
    assert!(is_refused(&mut encoder, |frame| frame.chroma = Chroma::Yuv444));
    assert!(is_refused(&mut encoder, |frame| frame.width = 0));
    assert!(is_refused(&mut encoder, |frame| frame.planes[0].data[7] = 256));
    assert!(is_refused(&mut encoder, |frame| frame.planes[1].data.truncate(3)));
    assert!(is_refused(&mut encoder, |frame| frame.planes.clear()));
    assert!(encoder.encode(&good).unwrap().len() + encoder.flush().unwrap().len() == 1);
    assert!(encoder.flush().unwrap().is_empty());
}
