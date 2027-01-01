# Matched scalar domains

The [numeric workload viewer](../MatchedView/README.md) renders the original campaign from the archived data. The [predeclared protocol](Protocol.md) fixes the case matrix, controls, timing boundaries and voting rules. These five problems share a scalar record interface. They are provisional evidence about that interface, with no conclusion about the language-wide portfolio.

## Replay without building

Use Python 3.10 or newer from a checkout with both benchmark directories. The original [compressed evidence](evidence/evidence.json.gz) contains the 135 preflight launches, 180 warm benchmark processes and 90 fresh single-query processes. It includes the plan, executable and input hashes, compiler and runtime identity, load, raw batch clocks, failure totals, results and process envelopes. The inputs are reproducible from [fixtures.py](fixtures.py).

```sh
python3 -B Benchmarks/Matched/report.py archived
mkdir -p tmp/matched
python3 -B Benchmarks/Matched/report.py archived --output tmp/matched/replayed.json
python3 -B Benchmarks/MatchedView/build.py tmp/matched/replayed.html --archive
python3 -B Benchmarks/Matched/test_matched.py -v
```

Use new output paths. The reader checks the compressed bytes, pinned source files, regenerated fixture hashes and every retained launch. It reconstructs all medians directly from the retained samples. The canonical evidence digest is `efc014e81e030b94702db0bf4ed2e6de64c5446b1c1ba52296e45a983e59f56e`. The archive does not contain any runtime or executable. Rehashing the original deployed files additionally requires the intact lab scratch tree.

## Capture on the original platform

The harness uses an isolated, initially empty tmp/matched directory in the shared checkout. On Apple Silicon macOS use Python 3.12 or later, .NET SDK 10.0.302, Node 25.2.1, Apple Clang 21 with wasm32 support, the cached Rust 1.90 wasm-ld and previously populated .NET 10.0.16 NuGet packs. Paths and the source archive digest are defined in [campaign.py](campaign.py). The release archive is tmp/give-preview/release-82371e0/source.tar, with revision `82371e06f5bf3cbec84e5749ab8cd8cee6db2c8d`. Set MATCHED_CACHE to a populated directory if the default local package cache is unavailable. An existing shared tmp/give-preview/measure.lock coordinates all timing jobs. Building, preflight, proofs and sanitizer controls need no timing lock. Do not change frozen sources or binaries between steps.

```sh
python3 -B Benchmarks/Matched/campaign.py build
python3 -B Benchmarks/Matched/campaign.py check
python3 -B Benchmarks/Matched/challenge.py
python3 -B Benchmarks/Matched/campaign.py measure
python3 -B Benchmarks/Matched/report.py seal
python3 -B Benchmarks/Matched/report.py verify
python3 -B Benchmarks/Matched/report.py replay
python3 -B Benchmarks/Matched/test_matched.py -v
python3 -B Benchmarks/Matched/explain.py
```

The original capture used the same release compiler, project files, flags and inputs, building in stages while the reader was developed. The capture command groups the build steps for reuse. It never invokes the live checkout compiler or edits a release archive. A partial report may be obtained during acquisition with `report.py partial`. Pending families have no ratio. A missing required launch blocks sealing. Captured failed launches retain their command, output and error reason, exclude the family and appear in the failure list. No failed arm is replaced by another deployment.

### Summary contract

The local output path is tmp/matched/summary.json. `give.matched.v1` includes the following arrays.

- `rows` holds one pair per family, case and target. Each run A and B gives its nine ns/query values per arm, median, extrema, CV, ratio and pass flag. The case ratio is the median of repeat ratios. The work block covers one pass. Multiply by queries_per_sample divided by 2,048 for timed batch totals.
- `families` gives per-repeat medians across the two cases, per-repeat pass flags, disagreement, aggregate ratio, variability, validation status and provisional status. Each candidate family has equal weight. The two case votes never count separately.
- `controls` retains checked and proof-guided interpreter measurements, check counts and proved checks. The evaluator performs owned record construction before timing. Its object representation differs from the compiled ABI.
- `process` gives a single fresh first-row process per arm and repeat in ms. It includes runtime startup, one-row input, status verification, output and exit. The sample size does not support percentile claims.
- `coverage`, `pending` and `failures` disclose the actual denominator and missing evidence. The raw archive also preserves the three excluded warm-up batches in each timed process. The summary counts Wasm argument and result bytes logically, with no linear-memory transfer.

### Semantics and diagnostic controls

Capacity validates nonnegative inputs before arithmetic. Demand at or below free inventory skips division even with a zero divisor. On excess demand a zero divisor returns status 2. For a positive divisor, `units - free - 1` is nonnegative and the ceiling count fits signed 64-bit. The final reservation addition may overflow. Both handwritten controls check the remaining headroom before adding and return status 1 on overflow.

Orientation rejects inputs outside signed 32-bit bounds before multiplication. Every valid product lies between −2⁶² + 2³¹ and 2⁶². The largest absolute determinant is therefore 2⁶³ − 2³¹. A row with four signed-64 maxima is invalid even if unrestricted arithmetic would cancel the products. Alpha performs the range guard before products, then skips the zero-weight divide. Route checks the prefix range before narrowing and shifting, including shift 32 at prefix zero. Civil validates month lengths, year and minute before computing the ordinal. All invalid contracts return status 4 and zero payload.

[challenge.py](challenge.py) generates 2,048 additional inputs per family. It runs all nine arms plus an undefined-behavior-sanitized C binary without timing. [explain.py](explain.py) inspects Apple Silicon symbols and instruction spans from the actual binaries. These static counts cannot assign cycles to particular instructions.

The [caller controls](Bridge/Protocol.md) investigate the four repeated native gaps above 2×. They never change the original measurements. After the main capture and challenge run, use the following commands on the lab host.

```sh
python3 -B Benchmarks/Matched/Bridge/build.py
python3 -B Benchmarks/Matched/Bridge/diagnose.py check
python3 -B Benchmarks/Matched/Bridge/diagnose.py measure
python3 -B Benchmarks/Matched/Bridge/diagnose.py verify
python3 -B Benchmarks/Matched/Bridge/diagnose.py replay
```

See [native caller findings and offline replay](Findings.md).
