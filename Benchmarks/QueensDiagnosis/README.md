# Diagnose direct prefix traversal

Run offline from the repository root with the .NET 10 SDK and CoreCLR, Python 3.10+ and Clang. All products stay in `tmp/queens-diagnosis/`.

```sh
python3 Benchmarks/QueensDiagnosis/run.py
python3 Benchmarks/QueensDiagnosis/run.py --check
```

The [driver](run.py) records [measurements](../../tmp/queens-diagnosis/evidence.json), [checks](../../tmp/queens-diagnosis/checks.json), ARM64 JIT listings named after each predicate, and native assembly `c-OFFSET-COUNT.s`, where each flag is 0 or 1. This is a one-worker diagnostic of warm full searches. No network, native reference archive or compiler modification is required.

## Controls

[Program.cs](Program.cs) compiles the original [Attacks and Decide](../Queens/Rules/Queens.msf) and two [alternative pair rules](Variants.msf) using the current [prefix emitter](../../Experiments/Library/Cil.Search.cs). Generated CIL owns recursion, placement, pair enumeration, early exit, action dispatch and checked work counts. All managed cases use the same [prefix runtime](../../Experiments/Runtime/PrefixExecution.cs), split depth three, cancellation checks, private boards, Map and reduction. The C# controls implement Visit directly, using the same predicate inputs and action semantics.

* **Bottom** tests the inner loop at its end, as the original emitter did.
* **Guard** adds a redundant entry test for the second index.
* **Hoist** adds a local copy of the first symbol outside the inner loop.
* **Batch** also derives the pair count from the terminating index, charging the successful comparison too.

The managed timer covers the complete search call. Compilation, loading, predicate checks and validation are outside it. Tiering is off. Each of two processes per rule warms all five paths then rotates the start order over five measured rounds. Process order reverses for the second batch. JIT inspection runs separately at size eight. The reported instruction lists start at the first byte load and may include alignment directives. Inspect the raw listings for loop boundaries.

## Observations

Baseline at revision 05897e8 before direct equality branches, loop changes and redistribution support. Warm median milliseconds, ten samples per managed cell on a shared Apple M4 Pro with .NET 10.0.10. No CPU affinity or load control. The measurements are exploratory.

| Predicate | Direct CIL | C# bottom | Guard | Hoist | Batch |
|---|---:|---:|---:|---:|---:|
| Queens 12, column difference | 206.472 | 212.535 | 216.352 | 225.669 | 206.745 |
| Queens 12, diagonal offsets | 222.781 | 197.764 | 198.322 | 198.912 | 198.994 |
| Permutations 9, equal symbols | 71.476 | 74.876 | 75.647 | 71.440 | 73.938 |

1. **The direct traversal had no consistent penalty against similarly shaped C#.** For column differences both Visit bodies were 648 bytes with matching opcode sequences in the first ARM64 pair loop. Both retained a range check between two byte loads. The additional entry guard removed that inner check in a smaller pilot but failed to remove it in the final five-way build. JIT decisions depend on surrounding code. Hoisting and batching did not yield a reliable general improvement.
2. **Arithmetic rewrites alone did not reproduce C# equality lowering.** The original tests `(left - right) ± distance` against zero. The offset version tests `left - (right ± distance)`. C# can express direct equality and short-circuit OR. Its offset loop uses `cmp/ccmp` with two conditional exits. The generated offset loop uses three subtraction tests with three exits. Consider a general equality operation or direct equality branches for zero-tested wrapping differences when safe. Preserve predicate order and guarded evaluation. Avoid unconditional reassociation or changes specific to one puzzle.
3. **Native code has other differences.** [control.c](control.c) is an independent local serial DFS, not upstream BOTS. Clang 21 at `-O3` measured 151.4845 ms for column differences and 167.162 ms for offsets with counts, versus 143.9795 and 167.1085 ms counting solutions only. Each used six measured runs after one warmup. In `c-0-1.s` the inner loop loads one symbol, combines comparisons with two conditional compares and takes one conflict exit. The compiler moves pair accounting out of that loop. This code lacks managed array checks, checked additions, cancellation, the copied frontier and Map. These results cannot assign the native gap to any one feature.

## Correctness

Each emitted pair rule runs 1,584 board-domain triples and 1,331 combinations including signed 32-bit extremes. A 64-bit oracle reduces differences modulo 2³². In particular, zero-testing a wrapping subtraction is valid for equality across overflow. Its sign is unsafe as a general signed-order comparison.

All five paths must return identical reports for every trial. The [independent Queens oracle](../Queens/compare.py) predicts 14,200 solutions, 10,103,868 placements, 9,247,680 rejections and 284,436,724 pair comparisons with 756 prefixes. The permutation control rejects a symbol already in the prefix. At depth d, each valid prefix has n − d children. The pair scan charges d − i comparisons to each of the n − i candidates surviving to row i. At n=9 it yields 362,880 solutions, 5,611,770 placements and 133,975,233 pair comparisons. The separate check exercises sizes 1, 2, 3, 4, 8 and each full input, including empty frontiers. Disabled native counters report zero by construction.

## Follow-up

[Isolating the permutation regression](Layouts.md) compares eight generated scan layouts with the same controls, separate JIT dumps and independent work checks.
