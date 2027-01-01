# Give scale controls

Run `dotnet run -c Release --project Experiments/ScaleChecks` to check 2,048 retained definitions, malformed tables and counts, and the canonical package hashes of three portable ownership benchmarks.

Build the four Release projects in [Limits.md](../LanguageBreadth/Limits.md), then run these checks from the checkout root. They use disposable inputs and take no timings.

```sh
python3 -B Experiments/ScaleChecks/replay.py
python3 -B Experiments/ScaleChecks/compatibility.py
dotnet run -c Release --project Experiments/ExpressionChecks
```

[SelectionChecks](../ExpressionChecks/SelectionChecks.cs) changes the selected roots without rebinding source. It checks both execution modes on a thousand additions, a loop, shared cells, cancellation, overflow and discarded results with mandatory writes. [Compatibility](compatibility.py) pins a loop plan emitted at `412093c` and verifies old v5 and compacted v6 bundles independently.

Use the LanguageChecks, ExpressionChecks and RecordInputChecks suites for validators, demand, serial failures, guarded reads, ordered writes, borrowed values and incremental linking.

## Boundaries

Standalone code selects main. Service applications still export every eligible public application function by default. Supply one or more `--entry Qualified.Name` pairs immediately after `package` to restrict that set. A pinned module never supplies an application root. Its checked source archive retains all advertised contracts. Rebinding validates even unused declarations, initializers, signatures and cycles. The reverse walk keeps all possible value inputs, guards, success intervals, ordered calls and serial completions. Read instructions retain their declared authority without forcing a read. The compiler builds selected bodies lazily. Existing model readers still validate all supplied bodies.

When expansion exceeds the scalar limit, the compiler can retain separate function bodies. A transform with scalar ports uses `give.transform.v1`, a JSON object with schema and package properties. The nested document is a checked entry package containing one pure root with zero or one input and exactly its dependencies. It has no scalar library or host bindings. A returned integer remains data. Console entry packages keep their exit-code semantics. Use run, run-plan, test, static inspect, analyze and bundle. Numeric CIL, Wasm, JS scalar loading, model conversion of the outer wrapper and dynamic source replay do not support transforms. The underlying entry package can be converted using its supported model profile. A bundle whose plan changed uses `give.bundle.v6`. Readers for v1 through v5 rebuild the original layout. To regenerate the older slots explicitly use `./give plan --rebuild-original SOURCE.gv`, or `./give bundle --rebuild-original SOURCE.gv NEW.zip` with its test cases. Use `--legacy-text` for the original scalar-by-scalar spelling of text. Keep published data and downstream pins intact when rebuilding source. A formerly unused pure producer can disappear from a plan even when the program gives identical answers.

## Record inputs and results

A pure standalone program can accept one owned record, return a record, or do both. If the scalar expansion still fits, the compiler keeps that plan. Otherwise a representable record boundary selects `give.transform.v2`. This format keeps a single logical input even when the underlying entry takes many field values.

| Member | Meaning |
| --- | --- |
| `schema` | `give.transform.v2` |
| `recordInput` | The exact input layout, such as `record.Query.n.int`. It is explicitly `null` for a scalar or nullary entry returning a record. |
| `package` | One pure export and exactly its dependencies, with the record result described by the entry package when present. |

[TransformPlan.Read](../Computation/TransformPlan.cs) checks that the layout's leaves match the entry arguments in order. The v2 reader requires canonical bytes and rejects unknown or duplicate properties. [TransformArguments.Bind](../MapExecution/TransformArguments.cs) validates the record tag, names and field types and snapshots byte and line values. The compiled input adapter satisfies child validators before their parents, including fields the main body never reads. A failing output field prevents publication of the entire record. A malformed input fails framing and cannot satisfy an expected language failure.

Try [three searches in one call](../TypesBcl/ScalarText/Substring.md) and [a decimal receipt](../DecimalChecks/Receipts/Receipt.gv). Use `./give inspect SOURCE.gv` for static dependencies. Inspecting with an input is unavailable on this path. A v2 transform requires at least `give.bundle.v29` on a fresh build. Generic loops using a [projected source or computed return](../GenericForeachChecks/README.md) select v30. [The bundle check](../ExpressionChecks/record_transforms.py) compares the rebuilt plan before running the examples and rejects an older label. The service API still takes individual built-in input values.

## When a function exceeds 256 activities

Give first tries the existing scalar expansion. If two calls to the same helper would overflow that plan, a supported pure transform can keep one definition with two calls. Each call has its own arguments and evaluation state. A package already keeps these calls separate.

For a body that still exceeds the partition target of 256 activities, the compiler first tries a suffix with at most 32 live inputs. A loop step first tries a private expression with a single result. If a condition spans the possible cuts, the [region search](../../Compiler/DataCompiler.Partition.cs) can move part of the guarded computation into a private function.

- The call keeps the guard shared by the selected operations. Conditions inside the function keep their original sense and order. A value available only in one arm cannot become an unconditional argument.
- Inputs refer to the original producers. When a region changes several scalar locals, it returns a private record of lazy fields. Reading one field leaves a fault in another field dormant. A loop still owns its state, stop decision and visit count.
- Every cut saves slots in the caller. The search prefers larger disjoint cuts and, when one cut suffices, favors a call on a path that can be skipped. A later pass can split an enclosing conditional. The search has a separate work limit.
- The compiler first tries to keep completion dependencies in the caller. When a serial sequence spans every cut, it can [pass a completion](../../Compiler/DataCompiler.Completion.cs) as a lazy input or result. That value becomes available only after the original predecessors settle in order. A skipped branch stays skipped. A required record must still finish every field. Only identical ordered lists share a completion.
- Each helper must pass the same plan and package checks. The compiler refuses to move host operations or borrowed views. A demanded call uses the host call budget. Generated parameters, calls, records, projections and completion cells have no source operation. Original expressions retain their spans.

The [function checks](../ExpressionChecks/FunctionPartitionChecks.cs) cover the scalar threshold, shared definitions, early returns, multiple results, serial callers and build diagnostics. The [loop checks](../ExpressionChecks/LoopPartitionChecks.cs) cover visits and cancellation. The [boundary tests](../LibraryProofChecks/LimitChecks.cs) move a split across both branches and check which faults are observed.

The [serial checks](../ExpressionChecks/CompletionPartitionChecks.cs) build a function with 200 conditional updates after an early return. The early exit uses zero calls. The active branch still observes a failure in an unused assignment. The same rule applies inside a loop with `break` and `continue` and when the compiler evaluates a constant. Separate cases exercise 256 and 257 early returns. The compiler guards against quadratic storage growth when it retains guard prefixes.

If the search runs out of work or cannot split a region safely, the compiler keeps that region together. Entry packages and standalone computation documents verify every activity, including unused bodies. Older entry readers and model conversion tools may reject wider bodies.

The [width check](../ExpressionChecks/RecordTransformThresholdChecks.cs) exercises 254, 255 and 256 fields. A second case requires all 256 child validators even though the main function ignores its input.

Run `python3 -B Experiments/ScaleChecks/records.py` with Node installed. Input validation and ownership still cover the whole snapshot, including every unused child. Only direct projections needed by the selected graph are emitted. Whole consumers, serial edges and publication request all leaves. Old bundles retain their original projections. Extended process layouts select give.scalar.wide.v1. Width follows host storage. Nesting retains a depth guard. A wide input adapter or publication can use a retained body. JS validates the same layout and tag. The numeric host still accepts only 64 leaves. Retained plans conservatively disable 64-bit field analysis on wider bodies. Local records in supported readable and compact profiles now use the same layout verifier.

## Building and serving a catalog

For an ordinary JSON package, omit both occurrences of `--catalog`. The catalog target is useful when independent route families together exceed a single package. With the repository launcher, for example,

```sh
./give check --package --catalog --units 500 --source-bytes 16777216 --declarations 8250 src/*.gv
./give package --catalog --units 500 --source-bytes 16777216 --declarations 8250 src/*.gv > app.gvc
./give serve app.gvc --catalog --proof-slots 65536 --frame-bytes 1048576 --call-limit 100000
```

Place any repeated `--entry` selections among the build options before imports. A source snapshot binds all declarations, including those in pinned modules. Imports and retained call graphs are checked iteratively. The compiler groups selected entry points by shared live dependencies. A component with overlapping private helpers stays together. Loading a scalar library for an ordinary package keeps all signatures available to the editor. The executable receives only called scalar routes and their parts, including the original pins.

The catalog supports pure service entries. Each family must fit one existing entry package. Use a regular package for host effects, imported scalar compositions and route inspection. Every family is verified before publishing any catalog bytes. Output is staged in a temporary file. The wire starts with ASCII `give.catalog.v1` and LF, then a signed little-endian 32-bit family count. Each family has a signed little-endian 32-bit byte length, the 32 raw SHA-256 digest bytes and its entry JSON. The digest detects corruption. It grants no authority. The reader requires a seekable stream, checks the entire document and rejects trailing data, repeated definitions, host operations and embedded libraries. It retains private bytes and restores each verified family on first use. Each route's runner is created on first dispatch. Memory therefore includes all encoded bytes plus the working set of activated routes. Compilation still binds the complete source snapshot. This is a deployment container, with model conversions applying to individual packages.

Current `package` and `check --package` builds, including catalogs, accept each source budget independently. Omit an option to use the full range of its signed 32-bit counter. A single file can use the whole byte budget. The compiler still needs enough memory to hold and bind the snapshot. A budget sets an admission limit and reserves no memory.

The same policy applies to `GivePackage` and `GiveCompilation` when no budget is supplied. To constrain a host, pass a `GiveBuildBudget`. Its constructor defaults to 64 units, 8 MiB total and 1,024 declarations. Legacy text builds keep those defaults and the 1 MiB per-file check. Saved modules and other input formats retain their own reader limits.

| Setting or boundary | Default | Allowed |
|---|---:|---:|
| Source files including pinned units, `--units` | 2,147,483,647 | Positive 32-bit integer |
| UTF-8 snapshot, `--source-bytes` | 2,147,483,647 bytes | Positive 32-bit integer |
| Binding, `--declarations` | 2,147,483,647 | Positive 32-bit integer |
| One package | host | byte array capacity or an explicit caller budget |
| One catalog | host | stream capacity, signed 32-bit segment count and per-package storage |
| Per-route specialization, `--proof-slots` | 65,536 | 0–1,048,576 |
| Request wire bytes excluding LF, `--frame-bytes` | 1 MiB | 1–4,194,304 |
| Per-request dynamic dispatches, `--call-limit` | unlimited | 0–2,147,483,647 |
| Per-request ordinary loop visits, `--iteration-limit` | unlimited | 0–9,223,372,036,854,775,807 |

Proof effort applies to callee and linked-stage specialization. The root still has local analysis. Beyond 64 levels or the slot allowance, unproven calls retain runtime checks. A refused request frame drains through LF and yields InvalidRequest. Decoded input constraints still apply. The optional call quota counts each demanded named call, including a continuation, host dispatch or scalar composition invocation. A composition counts once. The root, ordinary activities and unselected branches cost zero calls. The first excess dispatch aborts the request with CallLimit and a diagnostic. Earlier host observations remain, and staged publication is discarded. An independent `--iteration-limit` charges each ordinary loop visit, including a visit that breaks, before reading the item. Each request starts with fresh allowances shared across its calls. Demanding one more visit produces `IterationLimit` with the same publication rule. A dormant suffix costs nothing. The historical folds keep their own count check. Cancellation is independent. This quota does not bound native memory, CPU time, scalar internals or work performed by a host callback.

## Reproduction

Run small controls after the four Release builds. Node is needed for records. The catalog and budget tests import [large_ports.py](../LanguageBreadth/large_ports.py) for its independent oracle.

```sh
python3 -B Experiments/ScaleChecks/replay.py
python3 -B Experiments/ScaleChecks/records.py
python3 -B Experiments/ScaleChecks/budgets.py
dotnet run --project Experiments/ScaleChecks -c Release
```

Run the larger checks separately. The tier driver uses temporary output, a 4 GiB managed heap ceiling per .NET process and a five-minute timeout per invocation. It verifies one whole catalog at each tier in checked and guided mode. The older large_ports replay continues to exercise the ordinary package target.

```sh
python3 -B Experiments/LanguageBreadth/limits.py
python3 -B Experiments/ScaleChecks/budgets.py --model
dotnet run --project Experiments/ScaleChecks -c Release -- --large
python3 -B Experiments/ScaleChecks/catalog.py --through 1000000
sh Experiments/ModelLanguage/check.sh
```

The original 4,096 and 4,097 activity cases can both convert. In the isolated build based on 1851658, the independent 802-definition model had 80,807 activities. The 100,000-line regular package occupied 12,706,551 JSON bytes, 2,384,154 text bytes and 447,959 compact bytes. Both conversions returned identical JSON bytes and 700 expected replies per mode. The tariff catalog results below include four routes per family and a largest plan of 120 activities.

| Source lines | Files | Declarations | Families | Bodies | Calls | Activities | Catalog bytes | Replies per mode |
|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| 100,000 | 50 | 825 | 25 | 800 | 850 | 74,850 | 12,708,695 | 700 |
| 500,000 | 250 | 4,125 | 125 | 4,000 | 4,250 | 374,250 | 63,545,295 | 3,500 |
| 1,000,000 | 500 | 8,250 | 250 | 8,000 | 8,500 | 748,500 | 127,098,170 | 7,000 |

## A common pinned dependency

Run `python3 -B Experiments/ScaleChecks/shared.py --through 1000000` after the Release builds. The original tariff source gains one import per region plus four lines for a pinned module. Compare a dormant import with a public Rate calling private Cost, an edit to Cost and a second Rate argument. Rebuilding with the previous arity must diagnose MS5107. Compare per-body hashes, retained call sites, module provenance, oracle values, contract failures, host observations and both execution modes. The independent small-body C# checks compare incremental versus clean builds and ordered effects. Run with `--large` for fan-outs of 125 and 250 as well as 25.

In the original measurement with a 1,024-definition cap, the disjoint catalog target handled unused imports at all tiers. At 25 active regions, 100 routes reached 802 definitions including one copy each of Rate and Cost. The private edit changed only Cost. The signature repair changed Rate and all 25 BaseCost bodies. At 125 and 250 active regions, ordinary package assembly rejected 4,002 and 8,002 connected definitions respectively before emitting bytes. Independent groups of 25 still passed 3,500 and 7,000 replies per mode. They duplicated eight and eighteen helper bodies respectively across the separate deployments. The tool reports those groups separately and reuses earlier group results within the run. Use `--require-whole` to fail on any blocked combined build.
