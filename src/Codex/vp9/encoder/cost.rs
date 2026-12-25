//! How many bits something needs, in units of 1/512 bit.

/// One bit
pub const BIT: u32 = 512;

/// Cost of a bit whose probability is n / 256
static COSTS: [u16; 257] = {
    let mut all = [0; 257];
    let mut prob = 1;
    while prob < 257 {
        // The fraction of the logarithm, one binary digit after the other
        let whole = (prob as u64).ilog2();
        let mut x = (prob as u64) << (31 - whole);
        let mut log = whole;
        let mut i = 0;
        while i < 11 {
            x = (x * x) >> 31;
            log <<= 1;
            if x >> 32 > 0 {
                x >>= 1;
                log |= 1;
            }
            i += 1;
        }
        all[prob] = ((8 * 2048 - log + 2) / 4) as u16;
        prob += 1;
    }
    all[0] = all[1];
    all
};

/// `prob` is the probability that the value is false.
#[inline(always)]
pub const fn bit_cost(value: bool, prob: u8) -> u32 {
    COSTS[if value { 256 - prob as usize } else { prob as usize }] as u32
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn costs_are_logarithms() {
        for prob in 1..=255 {
            let expected = -(prob as f64 / 256.0).log2() * BIT as f64;
            assert!((bit_cost(false, prob) as f64 - expected).abs() < 1.0);
            assert_eq!(bit_cost(false, prob), bit_cost(true, (256 - prob as u32) as u8));
        }
    }
}
