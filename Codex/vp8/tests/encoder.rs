//! Encodes generated pictures and looks at the packets and the decoded result.

use codex_common::{Chroma, Color, Decoder, Encoder, Error, Frame, Packet, Plane};
use codex_vp8::{Rate, Settings, Speed, Vp8Decoder, Vp8Encoder};

const WIDTH: usize = 160;
const HEIGHT: usize = 90;

/// A pattern that moves slowly, `scene` changes it completely.
fn frame(time: usize, scene: usize) -> Frame {
    let plane = |width: usize, height: usize| {
        let value = |x: usize, y: usize| {
            let (x, y) = if scene % 2 == 0 { (x, y) } else { (y * 3, x * 2) };
            let (x, y, t) = (x as f64, y as f64, time as f64);
            let wave = ((x + t * 0.75) / (5 + scene * 3) as f64).sin() * ((y - t * 0.25) / (9 - scene * 2) as f64).cos();
            let detail = ((x + t * 0.75) * 0.9 + (y - t * 0.25) * 1.3).sin();
            (110.0 + scene as f64 * 20.0 + 70.0 * wave + 12.0 * detail) as u16
        };
        Plane { width, height, data: (0..width * height).map(|i| value(i % width, i / width)).collect() }
    };
    let planes = vec![plane(WIDTH, HEIGHT), plane(WIDTH / 2, HEIGHT / 2), plane(WIDTH / 2, HEIGHT / 2)];
    let color = Color::default();
    Frame { width: WIDTH, height: HEIGHT, bit_depth: 8, chroma: Chroma::Yuv420, color, planes, timestamp: time as i64 * 100 }
}

fn encode(settings: Settings, frames: &[Frame]) -> Vec<Packet> {
    let mut encoder = Vp8Encoder::new(settings);
    let mut packets: Vec<Packet> = frames.iter().flat_map(|frame| encoder.encode(frame).unwrap()).collect();
    packets.extend(encoder.flush().unwrap());
    packets
}

/// Peak signal to noise ratio of Y over all frames
fn psnr(frames: &[Frame], packets: &[Packet]) -> f64 {
    let mut decoder = Vp8Decoder::new();
    let mut sum = 0.0;
    for (frame, packet) in frames.iter().zip(packets) {
        let decoded = decoder.decode(&packet.data, packet.timestamp).unwrap();
        assert_eq!((decoded[0].width, decoded[0].height, decoded[0].timestamp), (WIDTH, HEIGHT, frame.timestamp));
        let pairs = frame.planes[0].data.iter().zip(&decoded[0].planes[0].data);
        sum += pairs.map(|(&a, &b)| (a as f64 - b as f64).powi(2)).sum::<f64>();
    }
    10.0 * (255.0 * 255.0 * (frames.len() * WIDTH * HEIGHT) as f64 / sum).log10()
}

fn size(packets: &[Packet]) -> usize {
    packets.iter().map(|packet| packet.data.len()).sum()
}

#[test]
fn quality_decides_between_size_and_errors() {
    let frames: Vec<Frame> = (0..20).map(|time| frame(time, 0)).collect();
    let results = [5, 40, 100].map(|quality| {
        let packets = encode(Settings { rate: Rate::Quality(quality), ..Settings::default() }, &frames);
        assert_eq!(packets.len(), frames.len());
        (size(&packets), psnr(&frames, &packets))
    });
    assert!(results.windows(2).all(|pair| pair[0].0 > pair[1].0 && pair[0].1 > pair[1].1), "{results:?}");
    assert!(results[0].1 > 45.0 && results[1].1 > 35.0 && results[2].1 > 28.0, "{results:?}");
    // Motion compensation has to work, otherwise every frame would be as large as the first one
    let packets = encode(Settings::default(), &frames);
    assert!(size(&packets[1..]) < packets[0].data.len() * 2, "{}, {}", packets[0].data.len(), size(&packets));
}

#[test]
fn average_bitrate_is_kept() {
    let frames: Vec<Frame> = (0..150).map(|time| frame(time, time / 60)).collect();
    for (bits, speed) in [60_000, 300_000].into_iter().flat_map(|bits| [(bits, Speed::Fast), (bits, Speed::Realtime)]) {
        let settings = Settings { rate: Rate::Average(bits), speed, ..Settings::default() };
        let result = size(&encode(settings, &frames)) as f64 * 8.0 / 5.0 / bits as f64;
        assert!((0.8..1.25).contains(&result), "{result} times {bits} with {speed:?}");
    }
}

#[test]
fn recording_has_no_large_frames() {
    // Something moves, then nothing, and then there is another scene
    let frames: Vec<Frame> = (0..60).map(|time| frame(time.min(30), time / 45)).collect();
    let settings = Settings { rate: Rate::Average(400_000), speed: Speed::Realtime, ..Settings::default() };
    let packets = encode(settings, &frames);
    let keyframes: Vec<usize> = (0..60).filter(|&i| packets[i].is_keyframe).collect();
    assert_eq!(keyframes, [0, 45]);
    let largest = packets.iter().filter(|packet| !packet.is_keyframe).map(|packet| packet.data.len()).max().unwrap();
    assert!(largest < 3 * 400_000 / 30 / 8, "{largest} bytes");
    assert!(size(&packets[40..45]) < 200, "{} bytes", size(&packets[40..45]));
    assert!(psnr(&frames[..45], &packets[..45]) > 38.0, "{} dB", psnr(&frames[..45], &packets[..45]));
}

#[test]
fn keyframes_come_regularly_and_at_new_scenes() {
    let frames: Vec<Frame> = (0..25).map(|time| frame(time, time / 14)).collect();
    let packets = encode(Settings { keyframe_interval: 10, ..Settings::default() }, &frames);
    let keyframes: Vec<i64> = packets.iter().filter(|packet| packet.is_keyframe).map(|packet| packet.timestamp / 100).collect();
    assert_eq!(keyframes, [0, 10, 14, 24]);
    // Decoding can start at each of them
    assert!(psnr(&frames[14..], &packets[14..]) > 30.0);
}

#[test]
fn size_can_change() {
    let mut encoder = Vp8Encoder::new(Settings::default());
    let mut decoder = Vp8Decoder::new();
    let large = frame(0, 0);
    let plane = Plane::new(7, 5, 80);
    let small = Frame { width: 13, height: 9, planes: vec![Plane::new(13, 9, 200), plane.clone(), plane], ..large.clone() };
    for frame in [&large, &small, &small, &large] {
        let packet = &encoder.encode(frame).unwrap()[0];
        let decoded = decoder.decode(&packet.data, 0).unwrap();
        assert_eq!((decoded[0].width, decoded[0].height), (frame.width, frame.height));
    }
}

#[test]
fn impossible_pictures_are_errors() {
    let mut encoder = Vp8Encoder::new(Settings::default());
    let good = frame(0, 0);
    let high = Frame { bit_depth: 10, ..good.clone() };
    assert!(matches!(encoder.encode(&high), Err(Error::Unsupported(_))));
    let mut short = good.clone();
    short.planes[1].data.pop();
    assert!(matches!(encoder.encode(&short), Err(Error::Invalid(_))));
    assert!(encoder.encode(&good).unwrap()[0].is_keyframe);
}

#[test]
fn threads_do_not_change_the_result() {
    let frames: Vec<Frame> = (0..5).map(|time| frame(time, 0)).collect();
    for speed in [Speed::Good, Speed::Realtime] {
        let [one, three] = [1, 3].map(|threads| encode(Settings { threads, speed, ..Settings::default() }, &frames));
        assert_eq!(one, three);
    }
}
