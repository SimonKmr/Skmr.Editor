//! Lets the compiler use AVX2 where the processor has it.

/// Defines a function twice, with and without AVX2, and calls the right one. The code itself is the same normal Rust,
/// only the compiler can work with 16 samples at once instead of 8, which makes these loops up to twice as fast.
/// Everything the function calls has to be inlined.
macro_rules! wide {
    ($(#[$note:meta])* pub fn $name:ident $(<const $size:ident: usize>)? ($($arg:ident: $type:ty),* $(,)?) $body:block) => {
        $(#[$note])*
        #[allow(clippy::too_many_arguments)]
        pub fn $name $(<const $size: usize>)? ($($arg: $type),*) {
            #[allow(clippy::too_many_arguments)]
            #[inline(always)]
            fn normal $(<const $size: usize>)? ($($arg: $type),*) $body

            #[cfg(target_arch = "x86_64")]
            {
                #[allow(clippy::too_many_arguments)]
                #[target_feature(enable = "avx2")]
                fn fast $(<const $size: usize>)? ($($arg: $type),*) {
                    normal $(::<$size>)? ($($arg),*)
                }
                if std::arch::is_x86_feature_detected!("avx2") {
                    // SAFETY: the function only needs AVX2, and it was just checked that the processor has it.
                    return unsafe { fast $(::<$size>)? ($($arg),*) };
                }
            }
            normal $(::<$size>)? ($($arg),*)
        }
    };
}
pub(crate) use wide;

/// Numbers with 16 bits, only these two types
pub trait Short: Copy {}
impl Short for i16 {}
impl Short for u16 {}

/// Access to memory for functions that use AVX2 directly
#[cfg(target_arch = "x86_64")]
pub mod avx2 {
    use super::Short;
    use std::arch::x86_64::*;

    #[target_feature(enable = "avx2")]
    #[inline]
    pub fn load<T: Short>(from: &[T]) -> __m256i {
        let from: &[T; 16] = from[..16].try_into().unwrap();
        // SAFETY: this is an array of 16 numbers with 2 bytes, which is what is read. It does not have to be aligned.
        unsafe { _mm256_loadu_si256(from.as_ptr().cast()) }
    }

    #[target_feature(enable = "avx2")]
    #[inline]
    pub fn store<T: Short>(to: &mut [T], value: __m256i) {
        let to: &mut [T; 16] = (&mut to[..16]).try_into().unwrap();
        // SAFETY: the same as above
        unsafe { _mm256_storeu_si256(to.as_mut_ptr().cast(), value) };
    }
}
