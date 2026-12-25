//! The transforms written exactly as in section 8.7.1 of the specification, to compare them with the fast ones.

use crate::lanes::{Lanes, Narrow, Wide};
use crate::transform1d::{adst, dct};

struct Reference {
    t: Vec<i64>,
    s: Vec<i64>,
}

fn cos64(angle: i32) -> i64 {
    let table = |i: i32| (16384.0 * (i as f64 * std::f64::consts::PI / 64.0).cos()).round() as i64;
    match angle & 127 {
        a @ 0..=32 => table(a),
        a @ 33..=64 => -table(64 - a),
        a @ 65..=96 => -table(a - 64),
        a => table(128 - a),
    }
}

fn sin64(angle: i32) -> i64 {
    cos64(angle - 32)
}

fn round14(value: i64) -> i64 {
    (value + (1 << 13)) >> 14
}

fn reversed_bits(count: usize, value: usize) -> usize {
    (0..count).map(|i| (value >> i & 1) << (count - 1 - i)).sum()
}

impl Reference {
    fn b(&mut self, a: usize, b: usize, angle: i32, is_flipped: bool) {
        self.sb(a, b, angle, is_flipped);
        self.t[a] = round14(self.s[a]);
        self.t[b] = round14(self.s[b]);
    }

    fn h(&mut self, a: usize, b: usize, is_flipped: bool) {
        let (a, b) = if is_flipped { (b, a) } else { (a, b) };
        (self.t[a], self.t[b]) = (self.t[a] + self.t[b], self.t[a] - self.t[b]);
    }

    fn sb(&mut self, a: usize, b: usize, angle: i32, is_flipped: bool) {
        self.s[a] = self.t[a] * cos64(angle) - self.t[b] * sin64(angle);
        self.s[b] = self.t[a] * sin64(angle) + self.t[b] * cos64(angle);
        if is_flipped {
            self.s.swap(a, b);
        }
    }

    fn sh(&mut self, a: usize, b: usize) {
        (self.t[a], self.t[b]) = (round14(self.s[a] + self.s[b]), round14(self.s[a] - self.s[b]));
    }

    fn dct(&mut self, n: usize) {
        let (n0, n1, n2, n3) = (1 << n, 1 << (n - 1), 1 << (n - 2), (1 << n) >> 3);
        if n == 2 {
            self.b(0, 1, 16, true);
        } else {
            self.dct(n - 1);
        }
        for i in 0..n2 {
            self.b(n1 + i, n0 - 1 - i, 32 - reversed_bits(5, n1 + i) as i32, false);
        }
        if n >= 3 {
            for i in 0..n3 {
                for j in 0..2 {
                    self.h(n1 + 4 * i + 2 * j, n1 + 1 + 4 * i + 2 * j, j == 1);
                }
            }
        }
        if n == 5 {
            for i in 0..2 {
                for j in 0..2 {
                    let angle = 28 - 16 * i as i32 + 56 * j as i32;
                    self.b(n0 - n + 3 - n2 * j - 4 * i, n1 + n - 4 + n2 * j + 4 * i, angle, true);
                }
            }
            for i in 0..2 {
                for j in 0..4 {
                    self.h(n1 + n3 * j + i, n1 + n2 - 5 + n3 * j - i, j & 1 == 1);
                }
            }
        }
        if n >= 4 {
            for i in 0..=(n == 5) as usize {
                for j in 0..2 {
                    self.b(n0 - n + 2 - i - n2 * j, n1 + n - 3 + i + n2 * j, 24 + 48 * j as i32, true);
                }
            }
            for i in 0..2 * n - 6 {
                for j in 0..2 {
                    self.h(n1 + n2 * j + i, n1 + n2 - 1 + n2 * j - i, j & 1 == 1);
                }
            }
        }
        if n >= 3 {
            for i in 0..n3 {
                self.b(n0 - n3 - 1 - i, n1 + n3 + i, 16, true);
            }
        }
        for i in 0..n1 {
            self.h(i, n0 - 1 - i, false);
        }
    }

    fn adst_input(&mut self) {
        let copy = self.t.clone();
        for i in 0..copy.len() / 2 {
            self.t[2 * i] = copy[copy.len() - 1 - 2 * i];
            self.t[2 * i + 1] = copy[2 * i];
        }
    }

    fn adst_output(&mut self, n: usize) {
        let copy = self.t.clone();
        for (i, value) in self.t.iter_mut().enumerate() {
            // The highest bit is a.
            let bit = |k: usize| i >> (n - 1 - k) & 1;
            *value = copy[(1..n).map(|k| (bit(k) ^ bit(k - 1)) << k).sum::<usize>() + bit(0)];
        }
    }

    fn adst8(&mut self) {
        self.adst_input();
        (0..4).for_each(|i| self.sb(2 * i, 1 + 2 * i, 30 - 8 * i as i32, true));
        (0..4).for_each(|i| self.sh(i, 4 + i));
        (0..2).for_each(|i| self.sb(4 + 3 * i, 5 + i, 24 - 16 * i as i32, true));
        (0..2).for_each(|i| self.sh(4 + i, 6 + i));
        (0..2).for_each(|i| self.h(i, 2 + i, false));
        (0..2).for_each(|i| self.b(2 + 4 * i, 3 + 4 * i, 16, true));
        self.adst_output(3);
        (0..4).for_each(|i| self.t[1 + 2 * i] *= -1);
    }

    fn adst16(&mut self) {
        let pairs = [(0, 0), (0, 1), (1, 0), (1, 1)];
        self.adst_input();
        (0..8).for_each(|i| self.sb(2 * i, 1 + 2 * i, 31 - 4 * i as i32, true));
        (0..8).for_each(|i| self.sh(i, 8 + i));
        for i in 0..4 {
            self.sb(8 + 2 * i, 9 + 2 * i, [28, 12, -4, -20][i], true);
        }
        (0..4).for_each(|i| self.sh(8 + i, 12 + i));
        (0..4).for_each(|i| self.h(i, 4 + i, false));
        let _ = pairs.map(|(i, j)| self.sb(4 + 8 * i + 3 * j, 5 + 8 * i + j, 24 - 16 * j as i32, true));
        let _ = pairs.map(|(i, j)| self.sh(4 + 8 * j + i, 6 + 8 * j + i));
        let _ = pairs.map(|(i, j)| self.h(8 * j + i, 2 + 8 * j + i, false));
        let _ = pairs.map(|(i, j)| self.b(2 + 4 * j + 8 * i, 3 + 4 * j + 8 * i, 48 + 64 * (i ^ j) as i32, false));
        self.adst_output(4);
        let _ = pairs.map(|(i, j)| self.t[1 + 12 * j + 2 * i] *= -1);
    }
}

fn reference(input: &[i32], is_adst: bool) -> Vec<i64> {
    let n = input.len().ilog2() as usize;
    let mut r = Reference { t: input.iter().map(|&x| x as i64).collect(), s: vec![0; input.len()] };
    match (is_adst, n) {
        (true, 3) => r.adst8(),
        (true, _) => r.adst16(),
        _ => {
            let copy = r.t.clone();
            (0..copy.len()).for_each(|i| r.t[i] = copy[reversed_bits(n, i)]);
            r.dct(n);
        }
    }
    r.t
}

fn fast<V: Lanes>(input: &[i32], is_adst: bool) -> Vec<i64> {
    let mut lanes: Vec<_> = input.iter().map(|&x| V::load(&[x; 4])).collect();
    if is_adst {
        adst(&mut lanes)
    } else {
        dct(&mut lanes)
    }
    let first = |lane: V| {
        let mut all = [0; 4];
        lane.store(&mut all);
        all[0] as i64
    };
    lanes.into_iter().map(first).collect()
}

#[test]
fn same_results_as_specification() {
    let mut random = 1u32;
    for round in 0..500 {
        for (size, is_adst) in [(4, false), (8, false), (16, false), (32, false), (8, true), (16, true)] {
            let mut next = || {
                random = random.wrapping_mul(1664525).wrapping_add(1013904223);
                (random >> 16) as i32
            };
            let range = 1 << (3 + round % 8);
            let input: Vec<_> = (0..size).map(|_| next() % range - range / 2).collect();
            let expected = reference(&input, is_adst);
            assert_eq!(fast::<Narrow<4>>(&input, is_adst), expected, "size {size}, adst {is_adst}");
            assert_eq!(fast::<Wide<4>>(&input, is_adst), expected, "size {size}, adst {is_adst}");
        }
    }
}
