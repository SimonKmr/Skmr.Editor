use std::sync::Arc;

use codex_common::{Decoder, Error, Frame, Result};

use crate::bits::BoolReader;
use crate::filter::{filter_row, Strength};
use crate::header::{split_partitions, FrameHeader, Persistent, Tag, Update};
use crate::inter::Interpolation;
use crate::modes::ModeReader;
use crate::picture::Picture;
use crate::reconstruct::{inter_macroblock, intra_macroblock, RowAbove};
use crate::tokens::{Coefficients, Context, Factors};

/// Decodes VP8. Every frame returns at most one picture, frames that are only there for the prediction return none.
///
/// An empty frame stands for a dropped one and repeats the picture before it.
#[derive(Default)]
pub struct Vp8Decoder {
    stream: Option<Stream>,
    /// The picture that was returned last
    shown: Option<Arc<Frame>>,
}

/// Everything that belongs to pictures of one size
struct Stream {
    width: usize,
    height: usize,
    columns: usize,
    rows: usize,
    state: Persistent,
    /// Segment of every macroblock
    segments: Vec<u8>,
    references: Option<References>,
    /// For using the memory of pictures again
    spare: Vec<Picture>,
}

#[derive(Clone)]
struct References {
    last: Arc<Picture>,
    golden: Arc<Picture>,
    altref: Arc<Picture>,
}

impl Stream {
    fn new(width: usize, height: usize) -> Self {
        let (columns, rows) = (width.div_ceil(16), height.div_ceil(16));
        Stream {
            width,
            height,
            columns,
            rows,
            state: Persistent::default(),
            segments: vec![0; columns * rows],
            references: None,
            spare: Vec::new(),
        }
    }

    fn decode(&mut self, tag: &Tag, first: &[u8], others: &[u8]) -> Result<Arc<Picture>> {
        if !tag.is_keyframe && self.references.is_none() {
            return Err(Error::Invalid("no keyframe before this frame"));
        }
        // The state is only replaced if the whole header is correct
        let mut state = self.state.clone();
        let mut reader = BoolReader::new(first);
        let mut header = FrameHeader::read(&mut reader, tag.is_keyframe, &mut state);
        let mut partitions = split_partitions(others, header.partitions)?;

        let mut picture = self.spare.pop().unwrap_or_else(|| Picture::new(self.columns, self.rows));
        self.decode_rows(tag, &header, &state, &mut reader, &mut partitions, &mut picture);
        if let Some(probs) = header.saved_probs.take() {
            state.probs = probs;
        }
        self.state = state;
        let picture = Arc::new(picture);
        self.update_references(&header, &picture);
        Ok(picture)
    }

    fn decode_rows(
        &mut self,
        tag: &Tag,
        header: &FrameHeader,
        state: &Persistent,
        reader: &mut BoolReader,
        partitions: &mut [BoolReader],
        picture: &mut Picture,
    ) {
        let interpolation = Interpolation::of_version(tag.version);
        let factors = Factors::for_segments(&header.quantizers, &state.segmentation);
        let mut mode_reader = ModeReader::new(header, state, tag.is_keyframe, self.columns, self.rows);
        let mut coefficients = Coefficients::new();
        let mut contexts = vec![Context::default(); self.columns];
        let mut row_above = RowAbove::new(self.columns);
        let mut strengths = vec![Strength::default(); self.columns];
        for row in 0..self.rows {
            let tokens = &mut partitions[row % header.partitions];
            let mut left_context = Context::default();
            mode_reader.start_row();
            for column in 0..self.columns {
                let segment = &mut self.segments[row * self.columns + column];
                let modes = mode_reader.read(reader, column, row, *segment);
                *segment = modes.segment;

                let context = &mut contexts[column];
                let has_y2 = modes.has_y2();
                coefficients.clear();
                let has_coefficients = if modes.is_skipped {
                    context.clear(has_y2);
                    left_context.clear(has_y2);
                    false
                } else {
                    let factors = &factors[if state.segmentation.is_enabled { modes.segment as usize } else { 0 }];
                    coefficients.read(tokens, &state.probs.coeffs, factors, has_y2, context, &mut left_context)
                };

                strengths[column] =
                    Strength::new(&header.filter, &state.segmentation, &state.filter_deltas, &modes, has_coefficients);
                let reference = self.references.as_ref().and_then(|references| match modes.reference {
                    1 => Some(&references.last),
                    2 => Some(&references.golden),
                    3 => Some(&references.altref),
                    _ => None,
                });
                match reference {
                    Some(reference) => {
                        inter_macroblock(&modes, &mut coefficients, picture, reference, interpolation, column, row)
                    }
                    None => intra_macroblock(&modes, &mut coefficients, picture, &row_above, column, row),
                }
            }
            row_above.save(picture, row);
            if header.filter.level > 0 {
                filter_row(picture, row, &strengths, &header.filter, tag.is_keyframe, true);
            }
        }
    }

    fn update_references(&mut self, header: &FrameHeader, picture: &Arc<Picture>) {
        let Some(old) = self.references.take() else {
            self.references = Some(References { last: picture.clone(), golden: picture.clone(), altref: picture.clone() });
            return;
        };
        let choose = |update, same: &Arc<Picture>, other: &Arc<Picture>| match update {
            Update::Keep => same.clone(),
            Update::Current => picture.clone(),
            Update::Last => old.last.clone(),
            Update::Other => other.clone(),
        };
        let altref = choose(header.altref, &old.altref, &old.golden);
        // If altref is replaced by a copy at the same time, golden gets that copy and not the old altref, as in libvpx
        let is_altref_copied = matches!(header.altref, Update::Last | Update::Other);
        let golden = choose(header.golden, &old.golden, if is_altref_copied { &altref } else { &old.altref });
        self.references = Some(References {
            golden,
            altref,
            last: if header.updates_last { picture.clone() } else { old.last.clone() },
        });
        for unused in [old.last, old.golden, old.altref] {
            self.spare.extend(Arc::into_inner(unused));
        }
    }
}

impl Vp8Decoder {
    pub fn new() -> Self {
        Self::default()
    }
}

impl Decoder for Vp8Decoder {
    fn decode(&mut self, data: &[u8], timestamp: i64) -> Result<Vec<Arc<Frame>>> {
        if data.is_empty() {
            let shown = self.shown.as_ref().ok_or(Error::Invalid("empty frame without a picture before it"))?;
            let frame = Arc::new(Frame { timestamp, ..Frame::clone(shown) });
            return Ok(vec![frame]);
        }

        let (tag, first, others) = Tag::read(data)?;
        if let Some((width, height)) = tag.size {
            // The modes of a macroblock need more than 3 bits in keyframes, whatever they are.
            // Without this check a few damaged bytes could allocate hundreds of megabytes.
            if first.len() * 4 < width.div_ceil(16) * height.div_ceil(16) {
                return Err(Error::Invalid("keyframe is too short for its size"));
            }
            if !self.stream.as_ref().is_some_and(|stream| (stream.width, stream.height) == (width, height)) {
                self.stream = Some(Stream::new(width, height));
            }
        }
        let stream = self.stream.as_mut().ok_or(Error::Invalid("no keyframe before this frame"))?;
        let picture = stream.decode(&tag, first, others)?;
        if !tag.is_shown {
            return Ok(Vec::new());
        }
        let frame = Arc::new(picture.to_frame(stream.width, stream.height, timestamp));
        self.shown = Some(frame.clone());
        Ok(vec![frame])
    }

    fn flush(&mut self) -> Result<Vec<Arc<Frame>>> {
        Ok(Vec::new())
    }

    fn reset(&mut self) {
        *self = Self::default();
    }
}
