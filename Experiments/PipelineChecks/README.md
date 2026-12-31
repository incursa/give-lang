# Compile or interpret an ordered record pipeline

An application can supply stable bytes and three synchronous providers. The document specifies how to turn them into a result. The interpreter and compiler consume the same [PipelinePlan](../Computation/PipelinePlan.cs).

```text
stable bytes → independent regions → input-ordered slices
             → decode → ordered filters and maps → optional Take → checked sum or histogram
```

## Reproduce

From the checkout root with .NET 10 and Python 3.10+ run the following commands. Choose a fresh output directory for each build.

```sh
python3 -B Experiments/PipelineChecks/check.py
d=Experiments/PipelineChecks
tool=tmp/pipeline-checks/build/bin/Library/release/Monad.Library.dll
dotnet "$tool" pipeline-plan "$d/Bytes.msproj.json" "$d/recipe.json" > tmp/bytes.json
dotnet "$tool" compile-plan --target cil tmp/bytes.json tmp/byte-report
```

[Bytes.msf](Bytes.msf) supplies the filter and projection as ordinary integer functions. The [recipe](recipe.json) names both exports and the external operations. The compiler embeds closed item graphs in `monad.pipeline.v1`. A null filter admits all decoded values. The second command that invokes the compiler needs only the resulting JSON. The [Python author](check.py) also constructs an equivalent pipeline directly without the frontend. The two predicate graphs differ in structure. The tests compare results to an independent arithmetic oracle and check the order of every decoder invocation.

## Portable stage sequence

The [records profile](../RecordRunner/) retains the v1 wire form for a single map with an optional preceding filter and no limit. In `monad.pipeline.v2` the two fields `filter` and `map` are replaced by `stages` and `take`. Each of 1–32 stages has a `kind` of `filter` or `map` and a `body` containing a closed `monad.map.v1` integer graph. At least one map is required. The required `take` field is null or a nonnegative Int32. The reader accepts documents up to 3 MiB.

A filter discards its input on zero and otherwise preserves it. A map replaces the current value. Take counts outputs after the final stage across the entire input. No decoder or stage is called beyond demand. The [stage tests](StageAdversary.cs) cross a block boundary to find two matches, check absolute error offsets, and exercise canceled and malformed inputs.

`CanCombinePartitions(recordBound)` rules out independent partial reductions with Take. Without a limit, at most 2³² signed Int32 contributions fit any checked Int64 partial sum. Counts fit any nonnegative Int64 record bound. The host must also establish independent boundaries, pure callbacks and ordered error handling.

The [v3 wire form](../RecordRunner/#integer-arithmetic) requires an arithmetic mode on every stage. [CollectionAdversary.cs](CollectionAdversary.cs) exercises signed overflow including differences used as predicates. It also checks the separate [segment contract](../Computation/SegmentPlan.cs), provider mismatch, cancellation and invalid ordinals through the reference engine and loaded CIL.

Stage graphs support `RotateLeft(word, count)` and `RotateRight(word, count)`
on signed 32-bit words. The result preserves the rotated bit pattern.
For example, `RotateRight(1, 1)` returns −2,147,483,648. A demanded count
must be in 0..31 even inside a wrapping stage. An earlier filter or
unselected branch can prevent demand. The [stage tests](StageAdversary.cs)
compare all 32 counts against individual bit positions. The
[JavaScript and Wasm tests](../PipelineJS/check.cjs) extract the expected
window from two copies of the word.

## Bind and run

```csharp
var source = new Monad.Runtime.RecordSource("Bytes.Block", "Bytes.One", 1, "Bytes.Value",
    (s, _) => Math.Min(s.Length, 4096), (_, _) => 1, s => s[0]);
var options = new Monad.Runtime.RangeOptions(Workers: 4, IndexBytes: 1 << 20);
byte[] input = [0, 1, 128];
long[] output = Monad.Generated.RecordPipeline.Run(input, source, options, default);
```

Here the sum is −1. The filter drops 128. The projection wraps at signed 32 bits before the checked 64-bit sum. The generated method needs RecordPipeline.dll and Monad.Runtime.dll. For [reference execution](../MapExecution/PipelineRunner.cs), pass the deserialized plan first and use the same four invocation arguments. The reference path also supports closed map graphs with barriers and partial arithmetic. For this v1 example CIL excludes Div, Mod and After. Straight-line rules can use all 256 slots. Rules with guards or selections are limited to 32 slots and 64 expanded occurrences. It rejects unsupported rules before publishing any output.

## Operation and lifetime contract

- The schema fixes the order, synchronous execution of each callback, and application result type. Reset and cut return positive byte lengths. They must be pure, total and safe for concurrent calls. Reset must end on an independent record boundary. Each slice remains borrowed for one call. No callback may retain its span.
- The decoder is pure, consumes one complete record and returns one signed integer or fails. Decode precedes filtering. Nonzero admits the value. Map returns a signed integer. Histogram uses 1–65,536 bins and rejects out-of-range indices. Sum requires one bin. Each output element starts at zero.
- The three distinct qualified names and the minimum record length must match the binding before any input is visited. A typed delegate enforces the CLR signature. The host must supply truthful, stable providers. The model cannot prove purity or alias independence.
- Range indexing can run ahead within the invocation's worker and index budgets. Exhausting the index budget selects serial scanning. The caller owns the stable source until return. Input bytes, results and worker state are outside that index budget.
- The generated loop fuses decode, filter, map and reduction in input order. It calls into the runtime cursor for decoding and cancellation. No intermediate category array is needed. A fault closes the cursor and releases the current index. Cancellation is cooperative between calls. Already running callbacks must return. No partial result is published.
- This version supports one range source and one reduction. Arbitrary joins, unbounded input, cross-stage transactions, asynchronous providers and independent parallel reductions are outside this contract.

[LogScan](../../Benchmarks/LogScan/) shows an application deployment. [PipelineAdversary.cs](PipelineAdversary.cs) checks ambiguous names, malformed contracts, signed values, canceled indexing, decoder failure and repeated disposal.
