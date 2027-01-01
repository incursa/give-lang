use super::*;

#[test]
fn exact_unsigned_vectors() {
    // Computed independently using multiplication, division and modulus (sweep.py).
    for (rounds, left, right, sum) in [
        (0, 123456789, 987654321, 1111111110),
        (1, 2714967881, 248404469, 2963372350),
        (2, 2238813396, 2078538413, 22384513), // addition wraps
        (32, 2670381028, 4133457530, 2508871262),
        (8000000, 2190678960, 728102442, 2918781402),
    ] {
        assert_eq!(kernel::chain(kernel::LEFT, rounds), left);
        assert_eq!(kernel::chain(kernel::RIGHT, rounds), right);
        assert_eq!(kernel::sequential(rounds), sum);
        assert_eq!(kernel::fused(rounds), sum);
    }
}

#[test]
fn joined_and_partitioned_outputs() {
    for workers in [1, 2] {
        let pool = ThreadPoolBuilder::new()
            .num_threads(workers)
            .build()
            .unwrap();
        pool.install(|| {
            assert_eq!(rayon::current_num_threads(), workers);
            for rounds in [0, 1, 2, 31, 257, 4096] {
                let expected = kernel::sequential(rounds);
                assert_eq!(kernel::joined(rounds), expected);
                for parallel in [false, true] {
                    for grain in [1, 2, 8, 31, 99] {
                        let mut storage = [!expected; 33];
                        batch::fill(&mut storage[1..32], rounds, grain, parallel);
                        assert_eq!(storage[0], !expected);
                        assert_eq!(storage[32], !expected);
                        assert_eq!(storage[1..32], [expected; 31]);
                    }
                }
            }
        });
    }
}

#[test]
fn bounded_arguments() {
    let parse =
        |s: &str| Config::parse(&s.split_whitespace().map(str::to_owned).collect::<Vec<_>>());
    assert_eq!(parse("0 1 1").unwrap().mode, "rayon");
    assert_eq!(parse("4294967295 1 256 dispatch").unwrap().rounds, u32::MAX);
    for invalid in [
        "",
        "1 1",
        "0 0 1",
        "1 1000001 1",
        "-1 1 1",
        "4294967296 1 2",
        "1 1 0",
        "1 1 257",
        "1 1 2 seq",
        "1 1 1 unknown",
        "1 1 2 rayon extra",
        "1 1 1 batch-seq",
        "1 1 1 batch-seq 1 0 reuse",
        "1 1 2 batch-rayon 0 1 fresh",
        "1 1 2 batch-rayon 16777217 8 reuse",
        "1 1 2 batch-rayon 2 1 bogus",
    ] {
        assert!(parse(invalid).is_err(), "accepted {invalid}");
    }
}

#[test]
fn warmup_and_reps_execute_separately() {
    let c = Config::parse(&["2".into(), "4".into(), "1".into()]).unwrap();
    let mut calls = 0;
    let measured = measure(&c, |rounds| {
        calls += 1;
        kernel::sequential(rounds)
    });
    assert_eq!(calls, WARMUP + 4);
    assert_eq!(measured.samples.len(), 4);
    assert_eq!(measured.checksum, 22384513);
}
