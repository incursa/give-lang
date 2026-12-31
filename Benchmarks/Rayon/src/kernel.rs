//! The two independent chains and the final wrapping add are the entire workload.
pub const LEFT: u32 = 123_456_789;
pub const RIGHT: u32 = 987_654_321;

#[inline]
fn step(mut x: u32) -> u32 {
    x ^= x << 13;
    x ^= x >> 17;
    x ^ (x << 5)
}

pub fn chain(mut x: u32, rounds: u32) -> u32 {
    for _ in 0..rounds {
        x = step(x);
    }
    x
}

pub fn sequential(rounds: u32) -> u32 {
    chain(LEFT, rounds).wrapping_add(chain(RIGHT, rounds))
}

// Same arithmetic work, interleaved to expose instruction-level parallelism.
pub fn fused(rounds: u32) -> u32 {
    let (mut a, mut b) = (LEFT, RIGHT);
    for _ in 0..rounds {
        a = step(a);
        b = step(b);
    }
    a.wrapping_add(b)
}

pub fn joined(rounds: u32) -> u32 {
    let (a, b) = rayon::join(|| chain(LEFT, rounds), || chain(RIGHT, rounds));
    a.wrapping_add(b)
}
