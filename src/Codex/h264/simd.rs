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

