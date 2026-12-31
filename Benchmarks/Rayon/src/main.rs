#![forbid(unsafe_code)]

mod batch;
mod kernel;
mod probe;

use rayon::ThreadPoolBuilder;
use std::{env, hint::black_box, process::ExitCode, time::Instant};

const USAGE: &str = "usage: rust-rayon ROUNDS REPS WORKERS [seq|fused|rayon|dispatch|probe|(batch-seq|batch-rayon) PAIRS GRAIN (reuse|fresh)]";
const WARMUP: usize = 3;

struct Config {
    mode: String,
    rounds: u32,
    reps: usize,
    workers: usize,
    pairs: usize,
    grain: usize,
    fresh: bool,
}

fn count(s: &str, max: usize) -> Result<usize, &'static str> {
    s.parse()
        .ok()
        .filter(|n| (1..=max).contains(n))
        .ok_or(USAGE)
}

impl Config {
    fn parse(args: &[String]) -> Result<Self, &'static str> {
        if args.len() < 3 {
            return Err(USAGE);
        }
        let rounds = args[0].parse().map_err(|_| USAGE)?;
        let reps = count(&args[1], 1_000_000)?;
        let workers = count(&args[2], 256)?;
        let mode = args.get(3).map(String::as_str).unwrap_or("rayon");
        let (pairs, grain, fresh) = match mode {
            "seq" | "fused" | "rayon" | "dispatch" | "probe" if args.len() <= 4 => (1, 1, false),
            "batch-seq" | "batch-rayon" if args.len() == 7 => (
                count(&args[4], 16_777_216)?,
                count(&args[5], 16_777_216)?,
                match args[6].as_str() {
                    "reuse" => false,
                    "fresh" => true,
                    _ => return Err(USAGE),
                },
            ),
            _ => return Err(USAGE),
        };
        if matches!(mode, "seq" | "fused" | "batch-seq") && workers != 1 {
            return Err("sequential modes require WORKERS=1");
        }
        Ok(Self {
            mode: mode.to_owned(),
            rounds,
            reps,
            workers,
            pairs,
            grain,
            fresh,
        })
    }
}

struct Measurements {
    checksum: u32,
    samples: Vec<u64>,
}

// Keep the clock around the computation only, including any requested dispatch.
fn measure(c: &Config, mut run: impl FnMut(u32) -> u32) -> Measurements {
    let mut samples = Vec::with_capacity(c.reps);
    let mut checksum = 0_u32;
    for i in 0..WARMUP + c.reps {
        let start = Instant::now();
        let value = black_box(run(black_box(c.rounds)));
        let elapsed = start.elapsed();
        if i == 0 {
            checksum = value;
        }
        assert_eq!(value, checksum, "unstable result at repetition {i}");
        if i >= WARMUP {
            samples.push(elapsed.as_nanos() as u64);
        }
    }
    Measurements { checksum, samples }
}

fn throughput(c: &Config, parallel: bool) -> Measurements {
    let evaluate = |buffer: &mut [u32], rounds| {
        batch::fill(buffer, rounds, c.grain, parallel);
        black_box(buffer).iter().copied().fold(0, u32::wrapping_add)
    };
    if c.fresh {
        measure(c, |r| evaluate(&mut vec![0; c.pairs], r))
    } else {
        let mut buffer = vec![0; c.pairs];
        measure(c, |r| evaluate(&mut buffer, r))
    }
}

fn run(c: Config) -> Result<(), String> {
    let m = match c.mode.as_str() {
        "seq" => measure(&c, kernel::sequential),
        "fused" => measure(&c, kernel::fused),
        "batch-seq" => throughput(&c, false),
        _ => {
            let pool = ThreadPoolBuilder::new()
                .num_threads(c.workers)
                .build()
                .map_err(|e| e.to_string())?;
            // Start every worker before the first warmup and check the actual pool size.
            assert_eq!(pool.broadcast(|_| ()).len(), c.workers);
            match c.mode.as_str() {
                "probe" => return pool.install(|| probe::report(&c)),
                "rayon" => pool.install(|| measure(&c, kernel::joined)),
                "dispatch" => measure(&c, |r| pool.install(|| kernel::joined(r))),
                "batch-rayon" => pool.install(|| throughput(&c, true)),
                _ => unreachable!(),
            }
        }
    };
    let pair = kernel::sequential(c.rounds);
    let expected = pair.wrapping_mul(c.pairs as u32);
    let chains = 2 * c.reps as u64 * c.pairs as u64;
    assert_eq!(m.checksum, expected, "reference mismatch");
    println!(
        concat!(
            r#"{{"track":"A","kernel":"xorshift32-pair","mode":"{}","#,
            r#""rounds":{},"reps":{},"workers":{},"warmup":{},"pairs":{},"grain":{},"#,
            r#""fresh":{},"pair":{},"checksum":{},"samples_ns":{:?},"#,
            r#""metrics":{{"logical_chains":{},"skipped":0,"cancelled":0}}}}"#
        ),
        c.mode,
        c.rounds,
        c.reps,
        c.workers,
        WARMUP,
        c.pairs,
        c.grain,
        c.fresh,
        pair,
        m.checksum,
        m.samples,
        chains
    );
    Ok(())
}

fn main() -> ExitCode {
    let args: Vec<_> = env::args().skip(1).collect();
    match Config::parse(&args).map_err(str::to_owned).and_then(run) {
        Ok(()) => ExitCode::SUCCESS,
        Err(error) => {
            eprintln!("{error}");
            ExitCode::FAILURE
        }
    }
}

#[cfg(test)]
mod tests;
