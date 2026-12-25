//! Several numbers that are calculated in the same way, which the compiler turns into vector instructions.

/// Overflows wrap around, they are only possible with damaged data.
pub trait Lanes: Copy {
    const ZERO: Self;
    fn add(self, other: Self) -> Self;
    fn sub(self, other: Self) -> Self;
    fn times(self, factor: i32) -> Self;
    /// Divides by 1 << 14 after a multiplication with a cosine.
    fn round14(self) -> Self;
    fn load(from: &[i32]) -> Self;
    fn store(self, to: &mut [i32]);

    #[inline(always)]
    fn negated(self) -> Self {
        Self::ZERO.sub(self)
    }
}

macro_rules! lanes {
    ($name:ident, $number:ty) => {
        #[derive(Clone, Copy)]
        pub struct $name<const L: usize>([$number; L]);

        impl<const L: usize> $name<L> {
            #[inline(always)]
            fn zip(mut self, other: Self, operation: impl Fn($number, $number) -> $number) -> Self {
                for i in 0..L {
                    self.0[i] = operation(self.0[i], other.0[i]);
                }
                self
            }
        }

        impl<const L: usize> Lanes for $name<L> {
            const ZERO: Self = $name([0; L]);

            #[inline(always)]
            fn add(self, other: Self) -> Self {
                self.zip(other, <$number>::wrapping_add)
            }

            #[inline(always)]
            fn sub(self, other: Self) -> Self {
                self.zip(other, <$number>::wrapping_sub)
            }

            #[inline(always)]
            fn times(self, factor: i32) -> Self {
                self.zip(self, |value, _| value.wrapping_mul(factor as $number))
            }

            #[inline(always)]
            fn round14(self) -> Self {
                self.zip(self, |value, _| value.wrapping_add(1 << 13) >> 14)
            }

            #[inline(always)]
            fn load(from: &[i32]) -> Self {
                let from: &[i32; L] = from[..L].try_into().unwrap();
                $name(from.map(|value| value as $number))
            }

            #[inline(always)]
            fn store(self, to: &mut [i32]) {
                for (to, value) in to[..L].iter_mut().zip(self.0) {
                    *to = value as i32;
                }
            }
        }
    };
}

lanes!(Narrow, i32);
lanes!(Wide, i64);
