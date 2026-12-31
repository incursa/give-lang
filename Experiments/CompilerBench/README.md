# CompilerBench

Standalone .NET 10 full-reparse experiment. Run from the repository root with an idle machine if possible.

```sh
dotnet build -c Release Experiments/CompilerBench
dotnet Experiments/CompilerBench/bin/Release/net10.0/CompilerBench.dll --check
dotnet Experiments/CompilerBench/bin/Release/net10.0/CompilerBench.dll
```

The quick check exercises 20 edits at each size, verifies seed repeatability, phase counts, exact text and diagnostic equality, and exits nonzero on failure. The last command runs the complete benchmark. Redirect stdout to keep the tables. Record the Git revision, processor and any runtime overrides alongside the output. The experiment references only the compiler project. The CLI excludes experiment sources.

## Input and phase gates

The base documents contain exactly 1,024, 16,384 and 131,072 ASCII characters with LF line endings. Each starts with main and a series of calls. Fill the remainder with three-addition helpers and trailing spaces. Main calls 2, 32 and 96 helpers respectively. Unused helpers exercise whole-file checks while the expanded program stays within the existing 1,024-unit limit. This stresses declaration volume and trivia. It does not model dense effect edges, long dependency chains, multi-file projects or arbitrary editor sessions.

Each size uses seeds 20261211, 20261212 and 20261213 with .NET 10 Random. Each series shuffles 200 edits of each kind. Apply every edit independently to the same clean base. This makes every case replayable without undoing previous errors. The edit location or replacement is seeded. Repeated inputs are intentional.

| Edit | Expected result | Last phase |
| --- | --- | --- |
| Change a comment character in a helper | Valid | Lower |
| Replace the one-digit input to all calls | Valid | Lower |
| Replace the space following a helper's fn keyword with ? | MS1001 | Parse |
| Delete the closing parenthesis of a helper's first add | MS2001 | Parse |
| Rename a called helper without updating its caller | MS3010 | Bind |

A deletion shortens the base by one code unit. After each series, independently recreate each edit and use SyntaxTree.ParseText and ToFullString to check exact reconstruction. Compare the ordered diagnostic records, including codes, spans and messages, with the direct phase run. Replay binds only clean syntax. It builds no graph. Each 1,000-edit series must record 1,000 lexes and parses, 600 binds and 400 lowerings.

## Measurement protocol

* **Cold** measures a fresh child process from launch to exit once per size. It includes runtime initialization, base document generation, first analysis and lowering of the clean base. OS caches may be warm. It is a separate observation, excluded from all phase quantiles.
* **Warm** uses 50 unreported edits and their checks before each series. The benchmark project disables tiered compilation to avoid mid-series tier changes. Both parent and fresh child use Release settings. Run all nine series in one parent process. Natural garbage collection remains in the measurements.
* **Time and allocation** use Stopwatch ticks and current-thread managed allocation deltas around synchronous calls. Index constructs SourceText. Lex uses Lexer.Lex. Parse consumes the existing LexResult. Bind consumes the existing root. Lower calls Frontend.Lower, including v0 validation. Timed intervals exclude generating edits, combining diagnostics, checking the output, rendering, verification, serialization and simulation. The metrics include timer overhead and may include GC pauses. Allocation excludes native and other-thread work.
* **Statistics** use the mean of the two middle samples for even counts and nearest-rank p95. Compute each per-edit sum before sorting. The pooled tables combine individual samples from all three series. Lex+parse includes malformed edits. Analysis-ok sums index, lex, parse and bind for valid edits. Total-ok adds lowering. Tick shares are sums across the same valid edits divided by valid analysis time. Skipped phases never count as zeroes.
* **Memory** uses a separate balanced set of 20 newly edited strings and their public SyntaxTree snapshots. Measure managed heap size less fragmentation after a blocking compacting collection. Subtract the reading after dropping the roots from the reading with all trees held live. Report the residual after release relative to the pre-construction heap. Report construction allocation separately and reject implausible retained values outside the construction allocation. Treat this as an estimate sensitive to heap noise. It excludes semantic models and graphs.

## Decision rules

Compare pooled results on the same hardware and runtime, inspect each series for variance and repeat near a threshold. A lex+parse p95 over 20 ms with over 40% of analysis time warrants a function-level reuse trial. If valid analysis misses 50 ms p95 and binding consumes over 40%, investigate repeated semantic queries. If 20 snapshots retain over 64 MiB, investigate snapshot lifetime and representation. These thresholds trigger experiments only. A change still needs exact differential checks against full parsing, including error recovery, and a measured improvement on representative files.

## Snapshot lifetime experiment

Run `dotnet Experiments/CompilerBench/bin/Release/net10.0/CompilerBench.dll --retention` after the Release build. This mode applies the same 20 edits independently at 128 KiB per seed and keeps the most recent 1, 4, 8 or 20 syntax trees in a circular buffer. Weak references check the exact set still reachable after collection and verify that every tree becomes collectible after dropping the buffer. Use the results as an estimate of managed memory for this workload. The compiler itself does not retain a history buffer. This experiment excludes the editor, semantic models, runtime caches and unrelated documents.
