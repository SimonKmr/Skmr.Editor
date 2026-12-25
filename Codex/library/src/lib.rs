//! Functions with the C calling convention, so that programs in other languages can use the decoders.
//!
//! `codex_create`, then `codex_decode` for every frame and `codex_flush` at the end. After both, `codex_next` is called
//! until there is no picture left. A decoder must only be used by one thread at a time.

use codex_common::{Chroma, Decoder, Error, Frame, Result};
use std::collections::VecDeque;
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::slice;
use std::sync::Arc;

const HEVC: u32 = 1;
const VP8: u32 = 2;
const VP9: u32 = 3;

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

fn finish(handle: &mut Handle, decode: impl FnOnce(&mut dyn Decoder) -> Result<Vec<Arc<Frame>>>) -> i32 {
    // A panic must not leave the library
    match catch_unwind(AssertUnwindSafe(|| decode(handle.decoder.as_mut()))) {
        Ok(Ok(frames)) => {
            handle.waiting.extend(frames);
            OK
        }
        Ok(Err(Error::Unsupported(_))) => UNSUPPORTED,
        Ok(Err(Error::Invalid(_))) | Err(_) => INVALID,
    }
}

/// `codec` is 1 for H.265, 2 for VP8 and 3 for VP9. `config` is the content of hvcC for H.265 in MP4 or Matroska,
/// and empty for the others. Returns null if the configuration is invalid or not supported.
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
    finish(&mut *handle, |decoder| decoder.decode(data, timestamp))
}

/// Makes the remaining pictures available, at the end of the video. Returns the same as [`codex_decode`].
///
/// # Safety
/// `handle` has to come from [`codex_create`].
#[no_mangle]
pub unsafe extern "C" fn codex_flush(handle: *mut Handle) -> i32 {
    finish(&mut *handle, |decoder| decoder.flush())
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
