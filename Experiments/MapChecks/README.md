# Map a typed item plan over a collection

Run from the repository root with Python 3 and the .NET 10 SDK.

```sh
python3 Experiments/MapChecks/check.py
```

[check.py](check.py) independently authors three JSON documents. Add `--author-only` to write them to `tmp/map-checks/` using just Python. The standalone check host references [Monad.MapExecution](../MapExecution/MapRunner.cs), [Monad.Computation](../Computation/MapPlan.cs) and [Monad.Runtime](../Runtime/CollectionExecution.cs). It needs no compiler, source file or generated rule assembly.

The host hashes five generated values through an independent read binding, groups equal digests and maps each partition count to a keep flag. A pure callback and a six-step integer graph give the same groups, `[[0,2],[3,4]]`. The host owns grouping. Each map preserves item order even when callbacks finish out of order.

## Reading and running a map

```csharp
using Monad.Computation;
using Monad.MapExecution;
using Monad.Runtime;

using var budget = CpuExecution.Limit(2);
int[] counts = [2, 1, 2];
var keep = MapPlan.Read(File.ReadAllBytes("tmp/map-checks/keep.json"));
var rule = new MapBinding<int, int>("Fclones.Rules.Keep", "int", "int", n => n > 1 ? 1 : 0);
int[] flags = MapRunner.Run(keep, counts, rule, workers: 2);

var closed = MapPlan.Read(File.ReadAllBytes("tmp/map-checks/closed.json"));
int[] same = MapRunner.Run(closed, counts, workers: 2);
```

Use `MapPlan.Create(existingItemPlan)` for an existing graph or `MapPlan.Unary("Fclones.Digest", "Candidate", "bytes", Effect.Read)` for a named capability. Call `Write()` for compact JSON. Pass the same name, labels and effect to `MapBinding<T,TResult>`, with the synchronous delegate as its fourth argument. The default effect is pure. Each read must be independent and safe to overlap, such as hashing a stable file snapshot. Ordered operations, shared mutable provider state and async delegates fall outside this contract.

## Wire and binding rules

A UTF-8 document up to 1 MiB requires exactly `schema` (`monad.map.v1`), `order` (`input`), `input`, `output` and `item`. The last field embeds a [monad.computation.v1 document](../Computation/PlanDocument.cs) with a single export named `Item`. Use the explicit activity fields in the examples, including lowercase effects, empty dependency arrays and null literals, resources and predecessors where applicable. The reader checks redundant roots, order evidence and boundary types. Worker count, item data, paths, provider code and cancellation stay outside the document.

* A single named capability has slot 1 `Parameter`, slot 2 a pure or read Apply of slot 1, and result 2. There are no guards or serial dependencies. Use dot-qualified ASCII identifiers of at most 205 characters, with up to 200 per component. Type labels are single ASCII identifiers up to 200 characters. Built-in `int`, `text`, `bytes` and `lines` bind to `int`, `string`, `byte[]` and `string[]`. Other labels are domain names whose CLR representations the host explicitly supplies. The adapter validates declarations before reading inputs, even for an empty collection. It cannot verify provider honesty or infer nominal types from arbitrary CLR objects.
* A closed pure integer graph starts with a single `Parameter` and supports `Const`, `Copy`, `Add`, `Sub`, `Mul`, `Div`, `Mod`, `Less` and `Select`. The host evaluates the result on demand with private per-item slots. Signed guards precede successful-completion edges. Skipped predecessors are neutral, only the selected operand is evaluated and unused faults stay dormant. Arithmetic wraps at signed 32 bits. Division truncates toward zero. A zero divisor fails.

[CollectionExecution.Map](../CollectionChecks/README.md) supplies the worker budget, nested inline fallback and drain behavior. Inputs must stay stable. Reference values are borrowed and returned directly. Cancellation stops further admission when observed. Already started callbacks must finish. The runtime publishes no partial array on failure.

## Independent checks

The driver checks wrapping arithmetic, conditional faults, serial gating, all 256 slots, reverse completion, cancellation, type and effect mismatches and hostile wire edits. To compare the independently authored integer graph to the compiler's real Keep export, optionally run

```sh
mkdir -p tmp/map-checks
dotnet build -c Release -m:2 --artifacts-path tmp/cli Experiments/Library
dotnet tmp/cli/bin/Library/release/Monad.Library.dll plan Benchmarks/Fclones/Rules/Duplicates.msproj.json > tmp/map-checks/duplicates.json
python3 Experiments/MapChecks/check.py --compare-keep tmp/map-checks/duplicates.json
```

This checks the graph of one rule and generated grouping examples. It does not establish equivalence for arbitrary programs or prove that providers respect declared effects.
