# Isolating the permutation regression

[layouts.py](layouts.py) runs a three-factor experiment on the generic prefix scan using the [existing harness](README.md). Run sequentially from the repository root with CoreCLR, .NET 10 SDK and Python 3.10+. No external packages or native toolchain are needed.

```sh
python3 -B Benchmarks/QueensDiagnosis/layouts.py check
python3 -B Benchmarks/QueensDiagnosis/layouts.py Repeated --pairs 2
python3 -B Benchmarks/QueensDiagnosis/layouts.py Offset --masks 7 5 0
python3 -B Benchmarks/QueensDiagnosis/layouts.py Attacks --masks 7 5 0
```

The script copies the library and harness sources under `tmp/queens-layouts/src` and changes only how the copy emits Visit. Each bit in the mask selects one generic change before emission. Add 1 for an entry guard on the inner loop, 2 to hoist the first symbol load out of that loop and 4 to charge comparisons per row instead of incrementing on every pair. The generated code contains no mask checks. The unguarded version is legal because the outer condition is `i < row` and the first `j` is `i + 1`.

`tmp/queens-layouts/` holds `checks.json`, one JSON report per measured predicate, and separate `RULE-MASK.txt` JIT dumps at size seven. Repeating a command replaces its report. Tiny correctness-only runs may fit within one clock tick. Such medians are null. Timed sweeps reject zero ticks. The check covers eight layouts, three rules and sizes 1, 3, 4 and 7, including both sides of the frontier boundary. It verifies distinct assemblies, unchanged Pair IL and exact agreement of mask 5 or 7 with the unmodified compiler. Each process checks 2,915 predicate inputs and requires identical reports across generated CIL and four C# controls. [run.py](run.py) checks all six fields independently. A changed emitter may require updating the source anchors.

## Observations at 272e254

One worker, split three, tiering off, .NET 10.0.10 on shared macOS ARM64. The table gives the median of per-process medians in milliseconds for warm, complete generated searches including Map and reduction. Each process warms all five engines once and rotates their order over five measured rounds. The permutation sweep launched masks 7, 0, 3, 4, 1, 6, 5, 2 then the reverse, followed by a left rotation of the first sequence by one and its reverse. Each Queens control ran one forward and reverse pair. JIT dumps and compilation are outside timing.

| Mask | Guard | Hoist | Batch | Permutations 9 | Queens 12 Offset | Queens 12 Attacks |
|---:|:---:|:---:|:---:|---:|---:|---:|
| 0 | no | no | no | 69.83 | 212.15 | 212.67 |
| 1 | yes | no | no | 67.62 | — | — |
| 2 | no | yes | no | 79.72 | — | — |
| 3 | yes | yes | no | 80.07 | — | — |
| 4 | no | no | yes | 72.00 | — | — |
| 5 | yes | no | yes | 70.57 | 173.64 | 199.62 |
| 6 | no | yes | yes | 77.64 | — | — |
| 7 | yes | yes | yes | 80.83 | 176.64 | 199.13 |

Masks 7 and 0 reproduced the Round 24 default and simple permutation assembly hashes. Every N=9 run found 362,880 solutions in 5,611,770 placements and 133,975,233 comparisons. Both N=12 rules found 14,200 solutions in 10,103,868 placements and 284,436,724 comparisons.

**Hoisting tracked the regression.** In each of four N=9 sweeps, enabling only the hoist while keeping other settings fixed slowed all four matched configurations. Holding the guard and accounting fixed, mask 7 took 79.96–87.24 ms versus 68.48–71.48 for mask 5. The C# bottom control medians were 73.41 and 73.64 ms respectively.

In `Repeated-7.txt` the first test sits in IG08 and IG09 repeats the right-index bounds check (`cmp/bhs`) with a `bne` backedge. In `Repeated-5.txt` IG08 checks bounds before entering a fast loop in IG09. That loop reloads both bytes, exits on equality and loops with `ble` without a per-pair bounds check. For both Queens forms, masks 5 and 7 have a fast loop without that check. This is consistent with different JIT loop transformations. The experiment cannot apportion time between bounds checks, branch layout and other simultaneous machine-code changes.

The compiler now emits mask 5 for every predicate. Replicate on other runtimes and architectures. The Queens sample is too small to resolve modest differences. The diagnostic makes no production changes or rule-specific choices.
