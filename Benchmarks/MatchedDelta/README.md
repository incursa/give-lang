# Give compiler comparison

Across five matched numeric problems the combined compiler (`b43f9c7`) took **57.9% less time on JIT**, **61.7% less on Native AOT**, and **12.7% less on Wasm** than the original (`82371e0`). These are medians of family changes on one machine. Each deployment was compared with its own earlier version using the same inputs and byte-identical serialized plans. All 30 distinct case and deployment combinations stayed clear of a recurring slowdown over 10%.

| Time per query relative to the original | JIT | Native AOT | Wasm |
|---|---:|---:|---:|
| Shipping capacity | −20.1% | −24.2% | −6.5% |
| Alpha blending | −64.0% | −65.6% | −21.8% |
| Route selection | −64.4% | −71.2% | −12.7% |
| Orientation | −57.9% | −61.7% | −8.8% |
| Calendar minutes | −54.0% | −53.5% | −28.6% |

## Distance to the targets

Each vote needs two passes. Each ratio is the median across families, with lower values better. A score of four out of five meets the numerical threshold within this subset.

| Deployment and control | Limit | Before | After | Passing families before → after |
|---|---:|---:|---:|---:|
| CIL JIT / C# JIT | 1.10× | 1.880× | 0.836× | 0 → 4 |
| Native AOT / C# AOT | 1.10× | 1.909× | 0.814× | 0 → 4 |
| Native AOT / C | 1.25× | 4.249× | 1.436× | 0 → 1 |
| Wasm / C Wasm | 1.20× | 1.151× | 1.005× | 3 → 5 |

Calendar minutes still missed both C# targets. Against C, only shipping capacity passed. Calendar's mixed case took 2.050× and 2.012× the native reference time. A separate ARM64 diagnostic using the same mixed input found 1,100 bytes for Give JIT versus 624 for C# JIT. Both use multiply-high instructions for constant division. The Give listing uses more compare-and-branch-on-nonzero instructions (19 versus 3). Counting all conditional branches gives 26 versus 27 because C# also tests overflow. The larger body warrants checking value copies and temporary storage. A JIT listing cannot isolate a Native AOT versus C gap.

## What changed

The source, serialized computation and checked behavior stayed the same. The new analysis carries a successful condition into the work that needs it. A value used through two paths may rely only on facts common to both. For example, an earlier square can use a later -300 to 300 requirement when that is its only use. Add an independent path to the same square and that path must still report overflow. Folding a failing constant eagerly would also be wrong if the containing branch never ran.

The analysis establishes safety for 36 of 42 recorded checks across the five plans, up from 7. This is a static count. A check may run zero or many times. The combined compiler also reuses validated inputs, tracks which results are available across a branch, avoids flags nobody reads, and emits simpler conditions in CIL and Wasm.

## Interpreting the measurements

The [protocol](Protocol.md) was frozen before acquisition. Each column in the comparison uses a **new run of both sides**, with the same five domains and the same original `82371e0` compiler as the baseline. No archived timing enters a new ratio. The three campaigns ran at different times. Do not subtract their percentages to assign time to individual instructions.

- **Identical code** uses `2d7a423`. All five generated DLLs, AOT executables and Wasm modules matched byte for byte. No family or case changed by over 10% twice. Route AOT still varied by −12.5% and −4.1% in the two repeats.
- **Proof alone** uses `c85a7bc`, before changing the emitters. Median time fell 19.6% on JIT, 19.0% on AOT and 6.1% on Wasm. One regression stood out. Shipping capacity JIT was 25.6% and 15.6% slower across the family. On valid data the two increases were 45.8% and 27.3%. In a separate [follow-up](confirm.py), 16 further alternating pairs on each input gave median ratios of 1.232× valid and 1.046× mixed. Ten valid pairs and five mixed pairs exceeded 1.10×. The ARM64 method shrank from 444 to 396 bytes. The removed subtraction checks are visible in the assembly. The reason for the timing variance is unresolved. These extra launches do not count toward any vote.
- **Combined** uses `b43f9c7`. The shipping regression reversed. The valid JIT case moved from 2.563 to 2.124 ns per query. The method is 204 bytes, with one sign test across all four inputs. The division by zero check stays on the path that uses capacity.

Every campaign includes 90 untimed checks and 400 measured launches, each with three discarded warmups and nine retained batches. Each input includes 2,048 queries. Cases are valid or mixed with 128 faults. Pair observations inside a block and take the median of two opposite orders. Give each case and each independent problem equal weight. Counts in the overview require the threshold in both repeats. Percentages describe elapsed time. A change of −50% means half the time. The mark ~ flags variation in at least one case, including the contemporary reference. All observations remain available.

These are steady preloaded calls on one Apple M4 Pro with tiering disabled and one worker. C# has the same array and status interface. The C comparison includes argument passing differences. Wasm includes the same Node boundary per query for both versions. The AOT comparison uses the same timings against two different controls. See the [matched domains](../Matched/Protocol.md) for the independent oracles and the [North Star](../../NORTH_STAR.md) for scope. These five problems share one numeric interface. No startup, whole-application or cross-platform inference follows.

## Replay the evidence

From the root, Python 3.10+ can rebuild the report from the archived launches without any SDK, browser or executable workload. Use fresh output paths. The verifier checks the pinned baseline, challenge data, runtime, launch sequence, results and samples. The tests also reconstruct all ratios directly from process ticks. The archives record local observations. They cannot authenticate execution independently of the capture host.

```sh
d=Benchmarks/MatchedDelta
mkdir -p tmp
python3 -B "$d/test_paired.py" -v
python3 -B "$d/view.py" "$d/evidence.json.gz" tmp/comparison.html --stages "$d/control.json.gz" "$d/proof.json.gz"
python3 -B "$d/confirm.py" "$d/proof.json.gz" "$d/confirmation.json.gz"
```

To see all raw medians and both repeats for an intermediate campaign, pass its archive to `view.py` instead of the combined archive and omit `--stages`. With Playwright available to Node, run `node Benchmarks/MatchedDelta/browser.cjs tmp/comparison.html` to exercise the report offline. Set CHROME to override the Chromium executable.

## Recapture on the original host

Requires the exact [original lab](../Matched/README.md), including the unchanged deployment and toolchain hashes, package cache, timing lock and a fresh `tmp/matched-delta` directory. The capture code refuses baseline drift. Both AOT arms are linked afresh without debug symbols to keep the managed host input identical. The JIT arm uses the original deployed host with just the new kernel swapped in. Run commands from the root. Building and correctness checks do not measure time.

```sh
d=Benchmarks/MatchedDelta
python3 -B "$d/capture.py" prepare
python3 -B "$d/guarded.py"
for rev in 2d7a423 c85a7bc b43f9c7; do
    id=$(git rev-parse "$rev")
    python3 -B "$d/capture.py" build "$id"
    if [ "$rev" != 2d7a423 ]; then python3 -B "$d/guarded.py" "$id"; fi
    python3 -B "$d/capture.py" measure "$id"
    if [ "$rev" = c85a7bc ]; then
        python3 -B "$d/confirm.py" "tmp/matched-delta/$id/evidence.json.gz" tmp/matched-delta/confirm.json.gz --capture
    fi
done
```

[guarded.py](guarded.py) generates 14 extra small programs with 2,048 rows apiece from independent Python integer calculations. Cases include multiple demand paths to the same slot, cancellation of equal terms, a dormant overflowing constant, division before or after a contract, reversed and extreme bounds, shifts and a serial conversion. Each runs on checked .NET, guided .NET, CIL JIT and Wasm. Five extra bound and alias programs were added after the first proof comparison and checked on both compilers before measuring the combined compiler. These rows are untimed. AOT runs the matched families and their separate challenge vectors.
