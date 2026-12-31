# CPU split hints at source

Run from the repository root with Python 3.10+ and .NET SDK 10. Both commands
require the adaptive library compiler that emits per-export `cpu` metadata.
The original 9b6188d archive alone predates that change. The report fingerprints
the integrated emitter, CPU runtime, root project and built assemblies.

```sh
python3 Benchmarks/Tooling/run.py
python3 Benchmarks/Tooling/run.py --observe
```

The default prints a source view and writes `tmp/tooling/evidence.json`.
`--json` prints that same report on stdout. A failed assertion or process
exits nonzero. Only a successful run replaces the evidence. Build products
and temporary project copies live under `tmp/tooling`. Builds use one MSBuild
node at a time. The script requires no Python packages or VS Code installation.

## What the editor can explain

One real `Monad.LanguageServer` process receives six full-sync versions of
`Pairs.msf` over framed stdio. The client requests `monadsharp/explainLibrary`
and checks the echoed URI and version. For complete buffers it builds the
exact source and manifest bytes in a fresh directory, verifies the emitted
DLL hashes, and joins `api.json` to callback occurrences by export and slot.
The CLI selects the CPU strategy. The LSP supplies the call paths, argument
slots and source ranges. The view uses one-based UTF-16 coordinates. An emoji
and a CRLF edit exercise conversions at both endpoints. In the first version,
`Pair` maps slots 4 and 5 to `Pairs.msf` at 3:16 and 4:26. Slot numbers repeat
between exports and revisions. A slot ID alone cannot identify a source site.

| Export | What to look for |
| --- | --- |
| Pair | Independent pure calls read a common rounds parameter. The sum needs both. |
| Wrapped | Two outer sites expand the same helper. Their inner spans coincide. |
| SerialPair | The second call has a success prerequisite on the first. |
| Chain | A value flows from one callback to the next. |
| Choice | Opposite guards allow only one branch to run. |
| Unused | Returning the first value leaves no demand for the other. |

The replay rejects a stale request, clears hints on incomplete and unbound
input, changes an operand to introduce dependency, repairs the edit, and
changes the import from pure to read. It also intentionally pairs three valid
previews with stale metadata and requires rejection on input, location or
effect mismatch. A formatting edit can move source locations while leaving
the DLL identical. An IDE should key decisions on source and manifest
revisions, then recheck freshness before displaying them.

## Optional observations

`--observe` loads the first generated DLL in a small .NET host. The host
supplies `Mix`, an unsigned xorshift32 loop with shifts 13, 17 and 5. The
generated source program owns the two calls and wrapping sum. Inputs are
123456789 and 987654321. The host checks results at 0, 1, 1000 and 8000000
rounds against constants computed by squaring the linear transformation
over GF(2). Throwing on an unexpected seed in Choice and Unused checks that
undemanded work stays dormant.

The runtime policy limits Pair to one or two workers. The report keeps
actual trace reasons and thread IDs. The last two-worker capture is also
written to `tmp/tooling/pair.json` for the execution viewer. Interval overlap
is wall time between start and end events. Trace overhead, sampling, a
busy scheduler, host load and available CPUs affect it. Eligibility alone
does not guarantee a fork or simultaneous CPU execution.

To overlay the separate optimizer's advice, build it and supply its DLL.

```sh
dotnet build -m:1 -c Release Benchmarks/Optimizer --artifacts-path tmp/tooling/advisor
python3 Benchmarks/Tooling/run.py --observe --optimizer tmp/tooling/advisor/bin/Optimizer/release/Optimizer.dll
```

This checks a two-worker high-cost case against a single worker and a tiny
operation. The supplied 14 ms and 500 ns operation costs and 2500 ns fork
estimate are hypothetical. Predicate alternatives and unused slots remain
separate in the JSON. These recommendations never change compiler strategy
or runtime scheduling.

## Evidence boundaries

* **A, matched kernels.** The optional probe checks generated code against
  reference results. There is no comparative speed measurement.
* **B, tooling workflow.** Session time covers process startup, all LSP
  frames and shutdown. Per-version build times include the library CLI
  process and artifact emission. These exploratory samples exclude SDK
  project builds. The LSP does not supply CPU eligibility itself, so this
  proof pays for a separate build after every valid edit. A versioned
  in-process compiler query could avoid that cost.
* **Scope and attribution.** The fixture is original synthetic project
  code using the shared benchmark's xorshift32 specification. It uses no
  external datasets or third-party packages. The repository's terms apply.
  This is a scripted single-source client with no production editor changes.

To include SDK builds and the probe in a single end-to-end harness check,
use the integrated benchmark harness. Its wall time covers the full command.
The embedded `metrics` distinguish the LSP session and aggregate CLI builds.

```sh
python3 Benchmarks/Harness/run.py --name tooling --track B --variant source-preview \
  --source 9b6188d+adaptive-overlay --input generated-pairs --input-file Benchmarks/Tooling/Pairs.msf \
  --artifact Benchmarks/Tooling/run.py --expect-json '{"ok":true,"schema":"monad.tooling.v1"}' \
  --metrics-key metrics --workers 2 --warmup 0 --repeat 1 --out tmp/tooling-harness.json \
  -- python3 Benchmarks/Tooling/run.py --observe --json
```
