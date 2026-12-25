//! Division of a coding block into transform blocks.

use crate::contexts as ctx;
use crate::ctu::{Block, Part, SliceDecoder};
use crate::work::*;

/// Position in the tree, with the coded flags of Cb and Cr. The second bit of a flag is for the lower half with 4:2:2.
#[derive(Clone, Copy)]
struct Node {
    x: usize,
    y: usize,
    log2: u32,
    depth: u32,
    index: usize,
    coded: [u8; 2],
}

impl SliceDecoder<'_> {
    pub fn transform_tree(&mut self, block: &Block) {
        self.transform_node(block, Node { x: block.x, y: block.y, log2: block.log2, depth: 0, index: 0, coded: [1; 2] });
    }

    fn transform_node(&mut self, block: &Block, mut node: Node) {
        let sps = self.sps;
        let is_intra_split = block.is_intra && block.part == Part::Quarters;
        let max_depth = if block.is_intra { sps.max_depth_intra + is_intra_split as u32 } else { sps.max_depth_inter };
        let is_split = if node.log2 <= sps.log2_max_tb && node.log2 > sps.log2_min_tb && node.depth < max_depth && !(is_intra_split && node.depth == 0) {
            self.cabac.bin(ctx::SPLIT_TU + 5 - node.log2 as usize)
        } else {
            let is_inter_split = sps.max_depth_inter == 0 && !block.is_intra && block.part != Part::Whole && node.depth == 0;
            node.log2 > sps.log2_max_tb || (is_intra_split && node.depth == 0) || (is_inter_split && node.log2 > sps.log2_min_tb)
        };
        let is_444 = sps.shift[1] == (0, 0);
        if sps.components() == 1 {
            node.coded = [0; 2];
        } else if node.log2 > 2 || is_444 {
            let is_halved = sps.shift[1] == (1, 0) && (!is_split || node.log2 == 3);
            for coded in &mut node.coded {
                if *coded != 0 {
                    *coded = self.cabac.bin(ctx::CBF_CHROMA + node.depth as usize) as u8;
                    if is_halved {
                        *coded |= (self.cabac.bin(ctx::CBF_CHROMA + node.depth as usize) as u8) << 1;
                    }
                }
            }
        }
        if is_split {
            let half = 1 << (node.log2 - 1);
            for index in 0..4 {
                if self.is_damaged {
                    return;
                }
                let (x, y) = (node.x + (index & 1) * half, node.y + (index >> 1) * half);
                self.transform_node(block, Node { x, y, log2: node.log2 - 1, depth: node.depth + 1, index, coded: node.coded });
            }
            return;
        }
        let has_luma = if block.is_intra || node.depth != 0 || node.coded != [0; 2] {
            self.cabac.bin(ctx::CBF_LUMA + (node.depth == 0) as usize)
        } else {
            true
        };
        self.transform_unit(block, &node, has_luma);
    }

    fn transform_unit(&mut self, block: &Block, node: &Node, has_luma: bool) {
        let units = 1 << (node.log2 - 2);
        if node.depth > 0 {
            self.mark_edges(node.x, node.y, units, units, LEFT_TU, TOP_TU);
        }
        if has_luma || node.coded != [0; 2] {
            self.qp_delta();
        }
        let quarter = block.quarter(node.x, node.y);
        let mode = block.luma_modes[quarter];
        if block.is_intra {
            self.intra(0, node.x, node.y, node.log2, mode);
        }
        if has_luma {
            let index = (node.y >> 2) * self.work.units + (node.x >> 2);
            for line in 0..units {
                for info in &mut self.work.info[index + line * self.work.units..][..units] {
                    *info |= CODED;
                }
            }
            self.residual(block, 0, node.x, node.y, node.log2, mode);
        }
        if self.sps.components() == 1 {
            return;
        }

        let (sx, sy) = self.sps.shift[1];
        let (mut x, mut y, mut log2) = (node.x, node.y, node.log2 - sx);
        if log2 < 2 {
            // Four blocks of 4x4 have one common block of chroma
            if node.index != 3 {
                return;
            }
            (x, y, log2) = (x - 4, y - 4, 2);
        }
        let mode = block.chroma_modes[if sx == 0 { quarter } else { 0 }];
        for component in 1..3 {
            for half in 0..if sx > sy { 2 } else { 1 } {
                let (x, y) = (x >> sx, (y >> sy) + (half << log2));
                if block.is_intra {
                    self.intra(component, x, y, log2, mode);
                }
                if node.coded[component - 1] >> half & 1 != 0 {
                    self.residual(block, component, x, y, log2, mode);
                }
            }
        }
    }
}
