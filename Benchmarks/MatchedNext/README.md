# Matched streams and demand

[Protocol](Protocol.md) · [Async service extension](Service/README.md) · [Earlier scalar campaign](../Matched/README.md)

These matched .NET comparisons use a shared process image per deployment. Both arms process the same deterministic bytes and use the same provider and cancellation contracts. The HTTP and settlement loops are generated from Give or handwritten in C#. Alerts share the segment visitor, and dispatch shares the window scheduler, projection, decision, copy and sink. Those two rows diagnose generated bindings. None are portfolio votes.

## Observations

Apple M4 Pro, macOS 27.2.1 arm64, .NET SDK 10.0.302, runtime 10.0.16. Ratios are Give time divided by C# time. Each value is the median of A and B ratios. Each ratio divides medians from nine measured batches. Absolute times below are microseconds per complete query on 324ab82, medians of the corresponding two arm medians. The ratio of those two absolute times can differ slightly from the median of ratios.

| Workload | JIT 82371e0 | JIT 324ab82 | JIT µs Give / C# | AOT 82371e0 | AOT 324ab82 | AOT µs Give / C# |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| HTTP compact | 0.990 | 1.001 | 599 / 599 | 1.003 | 0.968 | 559 / 577 |
| HTTP paths | 1.018 | 1.019 | 717 / 703 | 1.009 | 1.007 | 674 / 670 |
| Settlement dense | 1.009 | 0.972 | 9.3 / 9.6 | 0.999 | 1.000 | 9.0 / 9.0 |
| Settlement sparse | 0.992 | 0.994 | 277 / 279 | 0.990 | 0.999 | 277 / 277 |
| Alerts dense | 1.001 | 1.022 | 107 / 105 | 1.093 | 1.059 | 72.8 / 68.7 |
| Alerts sparse | 1.031 | 1.014 | 1,703 / 1,679 | 1.041 | 1.062 | 1,117 / 1,053 |
| Dispatch rare | 0.983 | 1.001 | 419 / 419 | 1.042 | 1.003 | 343 / 342 |
| Dispatch dense | 0.955 | 0.969 | 2,390 / 2,467 | 1.002 | 1.005 | 2,358 / 2,346 |

Every two-repeat median is below 1.10. The alert AOT repeats straddle 1.10 twice, dense on 82371e0 (1.110 and 1.076) and sparse on 324ab82 (1.131 and 0.992). Only the latter repeat ratio shifted by over 10%. Six of the sixteen paired rows had at least one arm range above 10% of median. These were compact HTTP and dense dispatch on both deployments, plus dense settlement and dense alerts on AOT. All launches remain in the evidence.

The four generated assemblies and Monad.Runtime.dll were byte-identical across these revisions. The compiler, host builds and RecordBcl binary differed. The relative observations include host, build and run variation. They give no evidence of a compiler speedup. The service extension has separate results. No timings include process launch, input generation or file loading.

## Work checks

Each revision passed 108 preflight launches and 64 timing launches. Each fixture has a Python oracle. All 27 fixtures ran in both arms on both deployments. Every first observation is checked against the oracle. Subsequent queries are checked against that observation. In preflight the ordered packet output and dispatch receipts are also compared in full.

- Settlement accepted 256 credits after 512 or 16,384 decodes and stopped before the malformed tail. Reversing competing errors reported overflow or a bad decimal at byte five, each on the third decode.
- Alerts published 128 pairs after 256 or 4,096 visits and consumed 37,780 or 613,289 bytes, one byte short of each input. Failing the third sink call left exactly two published pairs.
- Dispatch copied 112 or 4,080 of 4,096 messages and committed 60,544 or 1,044,608 bytes. A failed decision in the second window left 16 commits, a failed publication left 20. The scheduler may project and transform ahead within one window.

## Offline replay

Run from the repository root with Python 3.11 or later. Use a fresh output directory. No compiler, packages or original inputs are needed for replay.

```sh
python3 -B Benchmarks/MatchedNext/report.py --output tmp/matched/streams-replay
python3 -B Benchmarks/MatchedNext/test_report.py
```

The two archived bundles under `evidence/` contain SHA-256 pins, raw launch arguments, output, UTC stamps, return codes, preflights, first calls, warmups and samples. Replay verifies each archive digest before recalculation. Per-revision `summary.json` uses `give.matched.streams.v1`. Each row includes work, scope, repeat arm times in ns/query, thread allocations, ratio, threshold and variability. `comparison.json` uses `give.matched.streams.delta.v1`. Its `relative_change` is the later ratio divided by the earlier one minus one. `after_over_before` compares each arm separately. Both summaries have `eligible: false`.

## New captures

Use a clean checkout on osx-arm64 with the pinned SDK and populated local .NET 10.0.16 Native AOT package cache. Point NUGET_PACKAGES to the cache. The runner supplies an empty local feed. Use two source tar archives carrying the full revision in their global PAX comment. Use a fresh output tree. The shared lock serializes all timing with release captures.

```sh
runner=Benchmarks/MatchedNext/run.py
for archive in "$before" "$after"; do
    for phase in build check measure verify; do
        python3 -B "$runner" "$phase" "$archive" || exit 1
    done
done
python3 -B Benchmarks/MatchedNext/report.py --output tmp/matched/streams-new \
    --pair tmp/matched/next/"$old7"/evidence.json.gz tmp/matched/next/"$new7"/evidence.json.gz
```

Set before and after to the two archive paths, old7 and new7 to the first seven hexadecimal revision digits. Keep the generated `tmp/matched/next/<revision>/` directories for the service extension. An interrupted or failed run leaves the launch data in place. Use a separate scratch checkout for another attempt. The custom pair mode validates inputs and observations, while archive provenance must be supplied by the caller.
