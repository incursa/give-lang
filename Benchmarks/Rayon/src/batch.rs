//! Optional throughput control. Reuse the output slice or allocate once per batch.
use crate::kernel;
use rayon::prelude::*;
use std::hint::black_box;

pub fn fill(out: &mut [u32], rounds: u32, grain: usize, parallel: bool) {
    let chunk = |slice: &mut [u32]| {
        for result in slice {
            // Keep the identical pairs independent even in the same scalar chunk.
            *result = kernel::fused(black_box(rounds));
        }
    };
    if parallel {
        out.par_chunks_mut(grain).for_each(chunk);
    } else {
        out.chunks_mut(grain).for_each(chunk);
    }
}
