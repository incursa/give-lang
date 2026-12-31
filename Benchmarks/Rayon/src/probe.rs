//! Intrusive diagnostic, separate from latency measurements.
use crate::{kernel, Config};
use std::{hint::black_box, time::Instant};

pub fn report(c: &Config) -> Result<(), String> {
    let pair = kernel::sequential(c.rounds);
    let mut migrated = 0;
    let mut overlap = 0;
    let mut different = 0;
    for _ in 0..c.reps {
        let observe = |seed| {
            let worker = rayon::current_thread_index().expect("inside pool");
            let start = Instant::now();
            let result = black_box(kernel::chain(seed, black_box(c.rounds)));
            (worker, start, Instant::now(), result)
        };
        let (left, (right, stolen)) = rayon::join_context(
            |_| observe(kernel::LEFT),
            |context| (observe(kernel::RIGHT), context.migrated()),
        );
        if left.3.wrapping_add(right.3) != pair {
            return Err("probe checksum mismatch".into());
        }
        migrated += usize::from(stolen);
        different += usize::from(left.0 != right.0);
        overlap += usize::from(left.1.max(right.1) < left.2.min(right.2));
    }
    println!(
        concat!(
            r#"{{"mode":"probe","rounds":{},"reps":{},"workers":{},"pair":{},"#,
            r#""migrated_right":{},"different_workers":{},"overlapping_intervals":{}}}"#
        ),
        c.rounds, c.reps, c.workers, pair, migrated, different, overlap
    );
    Ok(())
}
