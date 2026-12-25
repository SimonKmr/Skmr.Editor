//! Vectors for the loop filter, which handles several lines in parallel.

/// Transposed blocks of 8x8 samples: 8 samples of 8 lines
pub type Block = [[u16; 8]; 8];

/// One sample of several lines, as numbers with a sign and 16 bits
pub trait Samples: Copy {
    const LINES: usize;
    fn all(value: i32) -> Self;
    fn load(from: &[u16]) -> Self;
    fn store(self, to: &mut [u16]);
    /// Gets sample number `i` from one block for every 8 lines.
    fn gather(blocks: &[Block; 2], i: usize) -> Self;
    fn scatter(self, blocks: &mut [Block; 2], i: usize);
    fn add(self, other: Self) -> Self;
    fn sub(self, other: Self) -> Self;
    fn min(self, other: Self) -> Self;
    fn max(self, other: Self) -> Self;
    fn and(self, other: Self) -> Self;
    fn shifted<const BITS: i32>(self) -> Self;
    /// The sum of 16 samples needs all bits, without a sign.
    fn shifted_unsigned<const BITS: i32>(self) -> Self;
    /// Sets all bits of the lines where a value is larger. All conditions are such masks.
    fn is_above(self, other: Self) -> Self;
    /// Takes the values of `self` where the mask is set, else those of `other`.
    fn or(self, other: Self, mask: Self) -> Self;
    fn has_any(mask: Self) -> bool;
    fn has_all(mask: Self) -> bool;

    #[inline(always)]
    fn distance(self, other: Self) -> Self {
        self.max(other).sub(self.min(other))
    }
}

/// For all processors
#[derive(Clone, Copy)]
pub struct Portable<const L: usize>([i16; L]);

impl<const L: usize> Portable<L> {
    // The compiler needs much more time for iterators.
    #[allow(clippy::needless_range_loop)]
    #[inline(always)]
    fn zip(self, other: Self, operation: impl Fn(i16, i16) -> i16) -> Self {
        let mut result = [0; L];
        for i in 0..L {
            result[i] = operation(self.0[i], other.0[i]);
        }
        Portable(result)
    }
}

impl<const L: usize> Samples for Portable<L> {
    const LINES: usize = L;

    #[inline(always)]
    fn all(value: i32) -> Self {
        Portable([value as i16; L])
    }

    #[inline(always)]
    fn load(from: &[u16]) -> Self {
        let from: &[u16; L] = from[..L].try_into().unwrap();
        Portable(from.map(|sample| sample as i16))
    }

    #[inline(always)]
    fn store(self, to: &mut [u16]) {
        to[..L].copy_from_slice(&self.0.map(|sample| sample as u16));
    }

    #[inline(always)]
    fn gather(blocks: &[Block; 2], i: usize) -> Self {
        Portable(std::array::from_fn(|line| blocks[line / 8][i][line % 8] as i16))
    }

    #[inline(always)]
    fn scatter(self, blocks: &mut [Block; 2], i: usize) {
        for (line, sample) in self.0.into_iter().enumerate() {
            blocks[line / 8][i][line % 8] = sample as u16;
        }
    }

    #[inline(always)]
    fn add(self, other: Self) -> Self {
        self.zip(other, i16::wrapping_add)
    }

    #[inline(always)]
    fn sub(self, other: Self) -> Self {
        self.zip(other, i16::wrapping_sub)
    }

    #[inline(always)]
    fn min(self, other: Self) -> Self {
        self.zip(other, i16::min)
    }

    #[inline(always)]
    fn max(self, other: Self) -> Self {
        self.zip(other, i16::max)
    }

    #[inline(always)]
    fn and(self, other: Self) -> Self {
        self.zip(other, |a, b| a & b)
    }

    #[inline(always)]
    fn shifted<const BITS: i32>(self) -> Self {
        self.zip(self, |value, _| value >> BITS)
    }

    #[inline(always)]
    fn shifted_unsigned<const BITS: i32>(self) -> Self {
        self.zip(self, |value, _| (value as u16 >> BITS) as i16)
    }

    #[inline(always)]
    fn is_above(self, other: Self) -> Self {
        self.zip(other, |a, b| -((a > b) as i16))
    }

    #[inline(always)]
    fn or(self, other: Self, mask: Self) -> Self {
        let rest = mask.zip(other, |mask, value| !mask & value);
        self.and(mask).zip(rest, |a, b| a | b)
    }

    #[inline(always)]
    fn has_any(mask: Self) -> bool {
        mask.0 != [0; L]
    }

    #[inline(always)]
    fn has_all(mask: Self) -> bool {
        mask.0 == [-1; L]
    }
}

/// The same with the instructions of the processor. The filter needs a third less of them than with
/// the loops above.
#[cfg(target_arch = "x86_64")]
pub mod avx2 {
    use super::{Block, Samples};
    use std::arch::x86_64::*;

    /// 8 lines, must only be used if the processor has AVX2.
    #[derive(Clone, Copy)]
    pub struct Half(__m128i);

    /// 16 lines, must only be used if the processor has AVX2.
    #[derive(Clone, Copy)]
    pub struct Whole(__m256i);

    macro_rules! samples {
        ($name:ident, $lines:expr, $all_bits:expr, $gather:item $scatter:item $set:ident $loadu:ident $storeu:ident
         $add:ident $sub:ident $min:ident $max:ident $and:ident $sra:ident $srl:ident $gt:ident $blend:ident
         $bits:ident) => {
            // SAFETY: the type is only used after a check for AVX2, and the lengths of the slices are checked.
            impl Samples for $name {
                const LINES: usize = $lines;

                #[inline(always)]
                fn all(value: i32) -> Self {
                    unsafe { $name($set(value as i16)) }
                }

                #[inline(always)]
                fn load(from: &[u16]) -> Self {
                    unsafe { $name($loadu(from[..$lines].as_ptr().cast())) }
                }

                #[inline(always)]
                fn store(self, to: &mut [u16]) {
                    unsafe { $storeu(to[..$lines].as_mut_ptr().cast(), self.0) }
                }

                #[inline(always)]
                $gather

                #[inline(always)]
                $scatter

                #[inline(always)]
                fn add(self, other: Self) -> Self {
                    unsafe { $name($add(self.0, other.0)) }
                }

                #[inline(always)]
                fn sub(self, other: Self) -> Self {
                    unsafe { $name($sub(self.0, other.0)) }
                }

                #[inline(always)]
                fn min(self, other: Self) -> Self {
                    unsafe { $name($min(self.0, other.0)) }
                }

                #[inline(always)]
                fn max(self, other: Self) -> Self {
                    unsafe { $name($max(self.0, other.0)) }
                }

                #[inline(always)]
                fn and(self, other: Self) -> Self {
                    unsafe { $name($and(self.0, other.0)) }
                }

                #[inline(always)]
                fn shifted<const BITS: i32>(self) -> Self {
                    unsafe { $name($sra::<BITS>(self.0)) }
                }

                #[inline(always)]
                fn shifted_unsigned<const BITS: i32>(self) -> Self {
                    unsafe { $name($srl::<BITS>(self.0)) }
                }

                #[inline(always)]
                fn is_above(self, other: Self) -> Self {
                    unsafe { $name($gt(self.0, other.0)) }
                }

                #[inline(always)]
                fn or(self, other: Self, mask: Self) -> Self {
                    unsafe { $name($blend(other.0, self.0, mask.0)) }
                }

                #[inline(always)]
                fn has_any(mask: Self) -> bool {
                    unsafe { $bits(mask.0) != 0 }
                }

                #[inline(always)]
                fn has_all(mask: Self) -> bool {
                    unsafe { $bits(mask.0) == $all_bits }
                }
            }
        };
    }

    samples!(
        Half, 8, 0xffff,
        fn gather(blocks: &[Block; 2], i: usize) -> Self {
            Half::load(&blocks[0][i])
        }
        fn scatter(self, blocks: &mut [Block; 2], i: usize) {
            self.store(&mut blocks[0][i]);
        }
        _mm_set1_epi16 _mm_loadu_si128 _mm_storeu_si128 _mm_add_epi16 _mm_sub_epi16 _mm_min_epi16 _mm_max_epi16
        _mm_and_si128 _mm_srai_epi16 _mm_srli_epi16 _mm_cmpgt_epi16 _mm_blendv_epi8 _mm_movemask_epi8
    );
    samples!(
        Whole, 16, -1,
        fn gather(blocks: &[Block; 2], i: usize) -> Self {
            unsafe { Whole(_mm256_set_m128i(Half::load(&blocks[1][i]).0, Half::load(&blocks[0][i]).0)) }
        }
        fn scatter(self, blocks: &mut [Block; 2], i: usize) {
            unsafe {
                Half(_mm256_castsi256_si128(self.0)).store(&mut blocks[0][i]);
                Half(_mm256_extracti128_si256::<1>(self.0)).store(&mut blocks[1][i]);
            }
        }
        _mm256_set1_epi16 _mm256_loadu_si256 _mm256_storeu_si256 _mm256_add_epi16 _mm256_sub_epi16 _mm256_min_epi16
        _mm256_max_epi16 _mm256_and_si256 _mm256_srai_epi16 _mm256_srli_epi16 _mm256_cmpgt_epi16 _mm256_blendv_epi8
        _mm256_movemask_epi8
    );
}
