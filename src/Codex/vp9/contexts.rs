//! Selection of probabilities for the choice of references, based on the blocks above and on the left (section 9.3.2).

use crate::block::ModeInfo;
use crate::probs::CompoundReferences;

const LAST: i8 = 1;
const GOLDEN: i8 = 2;
const ALTERNATIVE: i8 = 3;

type Neighbor<'a> = Option<&'a ModeInfo>;

pub fn is_inter(above: Neighbor, left: Neighbor) -> usize {
    match (above, left) {
        (Some(a), Some(l)) if !a.is_inter() && !l.is_inter() => 3,
        (Some(a), Some(l)) => (!a.is_inter() || !l.is_inter()) as usize,
        (Some(one), None) | (None, Some(one)) => 2 * !one.is_inter() as usize,
        (None, None) => 0,
    }
}

pub fn is_compound(above: Neighbor, left: Neighbor, fixed: i8) -> usize {
    let has_fixed = |block: &ModeInfo| block.references[0] == fixed;
    match (above, left) {
        (Some(a), Some(l)) => match (a.is_compound(), l.is_compound()) {
            (false, false) => (has_fixed(a) ^ has_fixed(l)) as usize,
            (false, true) => 2 + (has_fixed(a) || !a.is_inter()) as usize,
            (true, false) => 2 + (has_fixed(l) || !l.is_inter()) as usize,
            (true, true) => 4,
        },
        (Some(one), None) | (None, Some(one)) if one.is_compound() => 3,
        (Some(one), None) | (None, Some(one)) => has_fixed(one) as usize,
        (None, None) => 1,
    }
}

/// `variable_index` is the position of the variable reference in blocks with two references.
pub fn compound_reference(
    above: Neighbor,
    left: Neighbor,
    references: &CompoundReferences,
    variable_index: usize,
) -> usize {
    let CompoundReferences { fixed, variable } = *references;
    let variable_of = |block: &ModeInfo| block.references[if block.is_compound() { variable_index } else { 0 }];
    match (above, left) {
        (Some(a), Some(l)) => match (a.is_inter(), l.is_inter()) {
            (false, false) => 2,
            (true, false) => 1 + 2 * (variable_of(a) != variable[1]) as usize,
            (false, true) => 1 + 2 * (variable_of(l) != variable[1]) as usize,
            (true, true) => {
                let (va, vl) = (variable_of(a), variable_of(l));
                if va == vl && va == variable[1] {
                    return 0;
                }
                match (a.is_compound(), l.is_compound()) {
                    (false, false) => {
                        if (va == fixed && vl == variable[0]) || (vl == fixed && va == variable[0]) {
                            4
                        } else if va == vl {
                            3
                        } else {
                            1
                        }
                    }
                    (true, true) => 2 + 2 * (va == vl) as usize,
                    (is_compound, _) => {
                        let (compound, single) = if is_compound { (va, vl) } else { (vl, va) };
                        if compound == variable[1] && single != variable[1] {
                            1
                        } else if single == variable[1] && compound != variable[1] {
                            2
                        } else {
                            4
                        }
                    }
                }
            }
        },
        (Some(one), None) | (None, Some(one)) => {
            if !one.is_inter() {
                2
            } else {
                (if one.is_compound() { 4 } else { 3 }) * (variable_of(one) != variable[1]) as usize
            }
        }
        (None, None) => 2,
    }
}

/// If a single reference is the last frame or another one
pub fn is_last(above: Neighbor, left: Neighbor) -> usize {
    let beside_intra = |block: &ModeInfo| {
        if block.is_compound() {
            1 + block.uses(LAST) as usize
        } else {
            4 * block.uses(LAST) as usize
        }
    };
    match (above, left) {
        (Some(a), Some(l)) => match (a.is_inter(), l.is_inter()) {
            (false, false) => 2,
            (true, false) => beside_intra(a),
            (false, true) => beside_intra(l),
            (true, true) => match (a.is_compound(), l.is_compound()) {
                (false, false) => 2 * a.uses(LAST) as usize + 2 * l.uses(LAST) as usize,
                (true, true) => 1 + (a.uses(LAST) || l.uses(LAST)) as usize,
                (is_compound, _) => {
                    let (compound, single) = if is_compound { (a, l) } else { (l, a) };
                    3 * single.uses(LAST) as usize + compound.uses(LAST) as usize
                }
            },
        },
        (Some(one), None) | (None, Some(one)) if one.is_inter() => beside_intra(one),
        _ => 2,
    }
}

/// If a single reference is the golden or the alternative frame
pub fn is_golden(above: Neighbor, left: Neighbor) -> usize {
    let beside_intra = |block: &ModeInfo| {
        if block.is_compound() {
            1 + 2 * block.uses(GOLDEN) as usize
        } else if block.uses(LAST) {
            3
        } else {
            4 * block.uses(GOLDEN) as usize
        }
    };
    match (above, left) {
        (Some(a), Some(l)) => match (a.is_inter(), l.is_inter()) {
            (false, false) => 2,
            (true, false) => beside_intra(a),
            (false, true) => beside_intra(l),
            (true, true) => match (a.is_compound(), l.is_compound()) {
                (false, false) => match (a.uses(LAST), l.uses(LAST)) {
                    (true, true) => 3,
                    (true, false) => 4 * l.uses(GOLDEN) as usize,
                    (false, true) => 4 * a.uses(GOLDEN) as usize,
                    (false, false) => 2 * a.uses(GOLDEN) as usize + 2 * l.uses(GOLDEN) as usize,
                },
                (true, true) if a.references == l.references => 3 * a.uses(GOLDEN) as usize,
                (true, true) => 2,
                (is_compound, _) => {
                    let (compound, single) = if is_compound { (a, l) } else { (l, a) };
                    let is_golden = compound.uses(GOLDEN) as usize;
                    match single.references[0] {
                        GOLDEN => 3 + is_golden,
                        ALTERNATIVE => is_golden,
                        _ => 1 + 2 * is_golden,
                    }
                }
            },
        },
        (Some(one), None) | (None, Some(one)) => {
            if !one.is_inter() || (!one.is_compound() && one.uses(LAST)) {
                2
            } else if one.is_compound() {
                3 * one.uses(GOLDEN) as usize
            } else {
                4 * one.uses(GOLDEN) as usize
            }
        }
        (None, None) => 2,
    }
}

/// Both neighbors have the same influence, but only if they use inter prediction.
pub fn filter(above: Neighbor, left: Neighbor) -> usize {
    let filter = |block: Neighbor| block.filter(|block| block.is_inter()).map(|block| block.filter as usize);
    match (filter(above), filter(left)) {
        (Some(a), Some(l)) if a == l => a,
        (Some(one), None) | (None, Some(one)) => one,
        _ => 3,
    }
}

pub fn tx(above: Neighbor, left: Neighbor, max: u8) -> usize {
    let size = |block: &ModeInfo| if block.is_skipped { max } else { block.tx };
    let (above, left) = match (above.map(size), left.map(size)) {
        (Some(a), Some(l)) => (a, l),
        (Some(one), None) | (None, Some(one)) => (one, one),
        (None, None) => (max, max),
    };
    (above + left > max) as usize
}
