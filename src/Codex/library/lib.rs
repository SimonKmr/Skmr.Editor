//! Functions with the C calling convention, so that programs in other languages can use the codecs.
//!
//! `codex_create`, then `codex_decode` for every frame and `codex_flush` at the end. After both, `codex_next` is called
//! until there is no picture left. Encoders have the same functions, with `codex_encoder_` at the beginning.
//! A decoder or encoder must only be used by one thread at a time.

use codex_common::{Chroma, Color, Decoder, Encoder, Error, Frame, Packet, Plane, Result};
use std::collections::VecDeque;
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::slice;
use std::sync::Arc;

const HEVC: u32 = 1;
const VP8: u32 = 2;
const VP9: u32 = 3;
const H264: u32 = 4;

const OK: i32 = 0;
const INVALID: i32 = 1;
const UNSUPPORTED: i32 = 2;

pub struct Handle {
    decoder: Box<dyn Decoder>,
    waiting: VecDeque<Arc<Frame>>,
    /// The picture that was returned last, the caller uses its memory
    current: Option<Arc<Frame>>,
    /// Color of pictures which have none
    neutral: Vec<u16>,
}

/// The samples have 16 bits, also if the video has only 8. Strides count samples, not bytes.
#[repr(C)]
pub struct Picture {
    planes: [*const u16; 3],
    strides: [i32; 3],
    width: i32,
    height: i32,
    bit_depth: i32,
    /// By how many bits width and height of the color planes are shifted
    chroma_shift_x: i32,
    chroma_shift_y: i32,
    /// Numbers of ITU-T H.273, 2 is unknown
    primaries: i32,
    transfer: i32,
    matrix: i32,
    is_full_range: i32,
    timestamp: i64,
}

fn create(codec: u32, config: &[u8], threads: usize) -> Result<Box<dyn Decoder>> {
    Ok(match codec {
        HEVC => {
            let mut decoder = codex_hevc::HevcDecoder::with_threads(threads);
            if !config.is_empty() {
                decoder.set_config(config)?;
            }
            Box::new(decoder)
        }
        H264 => {
            let mut decoder = codex_h264::H264Decoder::with_threads(threads);
            if !config.is_empty() {
                decoder.set_config(config)?;
            }
            Box::new(decoder)
        }
        VP8 => Box::new(codex_vp8::Vp8Decoder::new()),
        VP9 => Box::new(codex_vp9::Vp9Decoder::with_threads(threads)),
        _ => return Err(Error::Unsupported("unknown codec")),
    })
}

/// # Safety
/// `data` has to point to `length` bytes, or `length` is 0.
unsafe fn bytes<'a>(data: *const u8, length: usize) -> &'a [u8] {
    if data.is_null() || length == 0 { &[] } else { slice::from_raw_parts(data, length) }
}

fn finish<T>(waiting: &mut VecDeque<T>, action: impl FnOnce() -> Result<Vec<T>>) -> i32 {
    // A panic must not leave the library
    match catch_unwind(AssertUnwindSafe(action)) {
        Ok(Ok(results)) => {
            waiting.extend(results);
            OK
        }
        Ok(Err(Error::Unsupported(_))) => UNSUPPORTED,
        Ok(Err(Error::Invalid(_))) | Err(_) => INVALID,
    }
}

/// `codec` is 1 for H.265, 2 for VP8, 3 for VP9 and 4 for H.264. `config` is the content of hvcC or avcC for H.265 and H.264
/// in MP4 or Matroska, and empty for the others. Returns null if the configuration is invalid or not supported.
///
/// # Safety
/// `config` has to point to `length` bytes.
#[no_mangle]
pub unsafe extern "C" fn codex_create(codec: u32, config: *const u8, length: usize, threads: u32) -> *mut Handle {
    let config = bytes(config, length);
    match catch_unwind(|| create(codec, config, threads.max(1) as usize)) {
        Ok(Ok(decoder)) => Box::into_raw(Box::new(Handle { decoder, waiting: VecDeque::new(), current: None, neutral: Vec::new() })),
        _ => std::ptr::null_mut(),
    }
}

/// Decodes one frame of the container. Returns 0, 1 if the data is damaged or 2 if it is not supported.
/// It is possible to go on after an error.
///
/// # Safety
/// `handle` has to come from [`codex_create`], and `data` has to point to `length` bytes.
#[no_mangle]
pub unsafe extern "C" fn codex_decode(handle: *mut Handle, data: *const u8, length: usize, timestamp: i64) -> i32 {
    let data = bytes(data, length);
    let handle = &mut *handle;
    finish(&mut handle.waiting, || handle.decoder.decode(data, timestamp))
}

/// Makes the remaining pictures available, at the end of the video. Returns the same as [`codex_decode`].
///
/// # Safety
/// `handle` has to come from [`codex_create`].
#[no_mangle]
pub unsafe extern "C" fn codex_flush(handle: *mut Handle) -> i32 {
    let handle = &mut *handle;
    finish(&mut handle.waiting, || handle.decoder.flush())
}

/// Returns 1 and the next picture in the order in which they are displayed, or 0 if there is none.
/// The picture is valid until this function returns another one.
///
/// # Safety
/// `handle` has to come from [`codex_create`], and `picture` has to point to a [`Picture`].
#[no_mangle]
pub unsafe extern "C" fn codex_next(handle: *mut Handle, picture: *mut Picture) -> i32 {
    let handle = &mut *handle;
    let Some(frame) = handle.waiting.pop_front() else { return 0 };
    let frame = &*handle.current.insert(frame);

    let (shift_x, shift_y) = frame.chroma.shift();
    let luma = &frame.planes[0];
    let (planes, stride) = if frame.chroma == Chroma::Monochrome {
        let stride = (frame.width + 1) >> 1;
        handle.neutral.clear();
        handle.neutral.resize(stride * ((frame.height + 1) >> 1), 1 << (frame.bit_depth - 1));
        ([luma.data.as_ptr(), handle.neutral.as_ptr(), handle.neutral.as_ptr()], stride)
    } else {
        (std::array::from_fn(|i| frame.planes[i].data.as_ptr()), frame.planes[1].width)
    };
    picture.write(Picture {
        planes,
        strides: [luma.width as i32, stride as i32, stride as i32],
        width: frame.width as i32,
        height: frame.height as i32,
        bit_depth: frame.bit_depth as i32,
        chroma_shift_x: shift_x as i32,
        chroma_shift_y: shift_y as i32,
        primaries: frame.color.primaries as i32,
        transfer: frame.color.transfer as i32,
        matrix: frame.color.matrix as i32,
        is_full_range: frame.color.is_full_range as i32,
        timestamp: frame.timestamp,
    });
    1
}

/// # Safety
/// `handle` has to come from [`codex_create`] and must not be used afterwards.
#[no_mangle]
pub unsafe extern "C" fn codex_destroy(handle: *mut Handle) {
    if !handle.is_null() {
        let _ = catch_unwind(AssertUnwindSafe(|| drop(Box::from_raw(handle))));
    }
}

pub struct EncoderHandle {
    encoder: Box<dyn Encoder>,
    width: usize,
    height: usize,
    waiting: VecDeque<Packet>,
    /// The one that was returned last, the caller uses its memory
    current: Option<Packet>,
}

#[repr(C)]
pub struct EncodedPacket {
    data: *const u8,
    length: usize,
    timestamp: i64,
    is_keyframe: i32,
}

/// For recording: every picture is encoded faster than it is shown. `codec` has to be 2 for VP8, the others have no encoder for that.
/// `bitrate` is the average in bits per second. Returns null if something is not supported.
#[no_mangle]
pub extern "C" fn codex_encoder_create(
    codec: u32,
    width: u32,
    height: u32,
    frame_rate: f64,
    bitrate: u32,
    keyframe_interval: u32,
    threads: u32,
) -> *mut EncoderHandle {
    if codec != VP8 || width == 0 || height == 0 {
        return std::ptr::null_mut();
    }
    let settings = codex_vp8::Settings {
        rate: codex_vp8::Rate::Average(bitrate),
        frame_rate,
        keyframe_interval,
        speed: codex_vp8::Speed::Realtime,
        threads: threads as usize,
    };
    match catch_unwind(|| codex_vp8::Vp8Encoder::new(settings)) {
        Ok(encoder) => Box::into_raw(Box::new(EncoderHandle {
            encoder: Box::new(encoder),
            width: width as usize,
            height: height as usize,
            waiting: VecDeque::new(),
            current: None,
        })),
        Err(_) => std::ptr::null_mut(),
    }
}

/// `data` contains the planes Y, U and V one after the other, with 8 bits and 4:2:0. Sizes of the color planes are rounded up.
/// Returns the same as [`codex_decode`].
///
/// # Safety
/// `handle` has to come from [`codex_encoder_create`], and `data` has to point to all three planes.
#[no_mangle]
pub unsafe extern "C" fn codex_encoder_encode(handle: *mut EncoderHandle, data: *const u8, timestamp: i64) -> i32 {
    let handle = &mut *handle;
    let (width, height) = (handle.width, handle.height);
    let sizes = [(width, height), (width.div_ceil(2), height.div_ceil(2)), (width.div_ceil(2), height.div_ceil(2))];
    let mut data = bytes(data, sizes.iter().map(|size| size.0 * size.1).sum());
    let planes = sizes.map(|(width, height)| {
        let (plane, rest) = data.split_at(width * height);
        data = rest;
        Plane { width, height, data: plane.iter().map(|&x| x as u16).collect() }
    });
    let frame = Frame { width, height, bit_depth: 8, chroma: Chroma::Yuv420, color: Color::default(), planes: planes.into(), timestamp };
    finish(&mut handle.waiting, || handle.encoder.encode(&frame))
}

/// # Safety
/// `handle` has to come from [`codex_encoder_create`].
#[no_mangle]
pub unsafe extern "C" fn codex_encoder_flush(handle: *mut EncoderHandle) -> i32 {
    let handle = &mut *handle;
    finish(&mut handle.waiting, || handle.encoder.flush())
}

/// Returns 1 and the next packet, or 0 if there is none. The packet is valid until this function returns another one.
///
/// # Safety
/// `handle` has to come from [`codex_encoder_create`], and `result` has to point to an [`EncodedPacket`].
#[no_mangle]
pub unsafe extern "C" fn codex_encoder_next(handle: *mut EncoderHandle, result: *mut EncodedPacket) -> i32 {
    let handle = &mut *handle;
    let Some(packet) = handle.waiting.pop_front() else { return 0 };
    let packet = &*handle.current.insert(packet);
    result.write(EncodedPacket {
        data: packet.data.as_ptr(),
        length: packet.data.len(),
        timestamp: packet.timestamp,
        is_keyframe: packet.is_keyframe as i32,
    });
    1
}

/// # Safety
/// `handle` has to come from [`codex_encoder_create`] and can not be used afterwards.
#[no_mangle]
pub unsafe extern "C" fn codex_encoder_destroy(handle: *mut EncoderHandle) {
    let _ = catch_unwind(AssertUnwindSafe(|| drop(Box::from_raw(handle))));
}
