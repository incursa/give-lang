# Matched numeric workloads

To replay the archived campaign from the repository root using Python 3.10 or later, run the following commands.

```sh
mkdir -p tmp
python3 -B Benchmarks/MatchedView/build.py tmp/matched.html --archive
```

For fresh local measurements, build the standalone HTML from the [matched protocol](../Matched/Protocol.md) after sealing its raw evidence and summary. Choose a fresh output path. This reader reruns the measurement validator and checks the sealed summary before writing. It never alters a measurement.

```sh
python3 -B Benchmarks/MatchedView/test_build.py
python3 -B Benchmarks/MatchedView/build.py tmp/new-matched.html
```

During local capture, add `--partial` to verify the current files against the pinned binaries and show pending cases. Only complete, validated pairs get numbers. A failed family remains visible with the reported failure. This view stays separate from the [Preview comparison](../Preview/README.md) because the workload set and revision differ.

Each column has its own time budget. Cell color shows repeat agreement and the bold number is the predeclared aggregate. Two case medians and two run medians give the same overall value here because there are exactly two cases and two runs. Counts at the bottom are stricter than passing in the aggregate. Split and missing families do not count as repeat passes. The five domains share a scalar interface, so these figures only describe this experiment.

Select a family to see all case and run medians. Select a time for all nine samples. Single-query process times include startup and exit. These are separate observations with one launch per run, outside the steady-state ratios.

For an offline rehearsal of a complete successful campaign, run `node Benchmarks/MatchedView/browser.cjs tmp/matched.html` with Playwright and Chromium installed. Optional `CHROME` selects a browser executable. A second argument specifies a screenshot filename prefix.

## Original measurement

Use `--archive` with the [original gzip evidence file](../Matched/evidence/evidence.json.gz) for an offline replay without the deployed binaries. This option verifies the pinned source, compressed file and canonical evidence digest and recomputes the comparisons with the campaign reader.

At `82371e0`, zero of five workloads met the .NET JIT, .NET AOT or native time limits. Three met the Wasm limit. The respective medians across the five workload ratios were 1.805×, 1.881×, 4.198× and 1.157×. Each ratio is relative to its own control. For example, on valid route inputs the first run took 20.12 ns in Wasm against 17.65 ns in C Wasm, versus 5.77 ns for Give Native AOT against 0.99 ns for C. Wasm is closer to its comparison target while taking longer per query.

### Where to investigate

These applications use the checked [numeric emitter](../../Experiments/Library/NumericTarget.cs). Its 4,096-expansion guard rejects an oversized program. The 32-slot heuristic in the scalar library emitter does not participate. Both managed controls have the same input array, output status and result convention. To inspect the exact JIT binaries after local capture on the original machine, run the first query separately from the timing campaign.

```sh
for family in capacity alpha route orient civil
do
  for arm in jit cs-jit
  do
    DOTNET_PROCESSOR_COUNT=1 DOTNET_TieredCompilation=0 \
    DOTNET_JitDisasm="Give.Generated.Numeric:Run" \
    DOTNET_JitStdOutFile="$PWD/tmp/$family-$arm.txt" \
      "tmp/matched/$family/$arm/Measure" "tmp/matched/$family/first.csv" 0 0
  done
done
```

On the original Apple M4 Pro with .NET 10.0.16 the ARM64 JIT listed these method sizes. The final column counts statically proven checks from the plan controls. It does not count emitted machine branches.

| Domain | Give bytes | C# bytes | Checks proved |
|---|---:|---:|---:|
| Capacity | 444 | 212 | 0 / 5 |
| Alpha | 680 | 276 | 0 / 9 |
| Route | 468 | 188 | 3 / 6 |
| Orientation | 520 | 220 | 4 / 8 |
| Calendar | 2,356 | 624 | 0 / 14 |

For route selection the generated listing materializes separate signed lower and upper comparisons and retains flags for fields used after short-circuit tests. C# combines each bounds test into an unsigned comparison. The interval recognizer in the numeric emitter currently recognizes a limited set of constant forms. The route upper bound uses an expression. Proving bounds on immutable inputs and recognizing equivalent constant expressions are candidates for general investigation. Preserve operand demand, failure order and overflow when testing them. Code size alone cannot assign a fraction of elapsed time to any one cause.
