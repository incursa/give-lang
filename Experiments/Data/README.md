# Mixed data programs

A single typed graph can now carry text, signed 32-bit integers, immutable bytes and lists of lines through helper calls, arithmetic and decisions. Start with the [offline Data Lab](../DataLab/README.md) or [VS Code](../Editor/DEBUGGING.md). The same source runs from the shell with the .NET 10 SDK.

## Try it

From the repository root run

```sh
dotnet build Experiments/Data -c Release
host=Experiments/Data/bin/Release/net10.0/Monad.Data.dll
examples=Experiments/Data/examples
printf 'Oslo\n Lima\nOslo\n' | dotnet "$host" run "$examples/postage.msf" --json
printf 4 | dotnet "$host" inspect "$examples/quote.msf"
printf 4 | dotnet "$host" run "$examples/serial.msf" --fail
printf 10 | dotnet "$host" run "$examples/quote.msf"
```

- [Postage](examples/postage.msf) can overlap two reads. Cleaning and deduplicating the input leaves two destinations. Deferred requests only the base fee, giving 13 + 2 × 15 = 43. Add Tokyo on its own line to retain both suppliers and get 13 + 3 × 13 = 52.
- [Quote](examples/quote.msf) publishes 48 for four units without starting the unused supplier. Ten units require the supplier and give 140. The [serial version](examples/serial.msf) retains the supplier in either case. Its intentional failure above exits 2 with no price.
- [Inventory](examples/inventory.msf) counts distinct nonblank lines after trimming. [Hex](examples/hex.msf) returns the UTF-8 byte count and lowercase hex on separate lines.

Use `printf` for precise input. The CLI reads strict UTF-8 until EOF and writes the exact result without a newline. With `--json`, stdout carries the report. The `inspect` command includes the source, graph, demand policy, report and per-event explanations, including failed runs. Match explanations to events by zero-based index. Dependencies are slot IDs. Treat traces as local data because they include previews. Exit code 1 indicates a command, compile or input error. Exit code 2 indicates a failed execution. A published result can survive a later failure in the report. Plain output is emitted only for successful runs.

`--rate TEXT` supplies the same text to every synthetic provider, defaulting to 13. `--delay MS` accepts 0 through 60000 and defaults to 900. `--fail` injects a provider fault on completion. For a real network call use the separate [local HTTP supplier](../DataRemote/README.md).

## Decide when to start

Use `--demand deferred|prefetch|eager` with run or inspect. A policy applies to one invocation. A function boundary alone never orders independent reads.

| Policy | Work eligible to start once prerequisites are ready |
| --- | --- |
| deferred (default) | Work needed by a definite consumer. A supplier used only by one branch can wait for the condition. |
| prefetch | Also isolated reads and total operations with a possible consumer. A fallible conversion waits for a definite need. |
| eager | All enabled operations, including unused ones. Guards still exclude untaken branches. |

For a [rate conversion before the branch](../DataLab/examples/outside.msf), run this comparison.

```sh
for mode in deferred prefetch eager; do
    printf 4 | dotnet "$host" inspect Experiments/DataLab/examples/outside.msf --rate bad --demand "$mode"
done
```

The last run intentionally exits 2. The early result 48 survives the later conversion error. A prefetched read can itself fail before the provider acknowledges a stop. Check success at drain before treating a published value as final. The [outcomes example](../Outcomes/) separates complete, partial and failed results and traces blocked operations to observed faults.

## Source and execution

The entry point is `text main(text source)`. Use typed helpers, `var` bindings, arithmetic, named serial or parallel regions and a terminal if with returns in both arms. Give an invocation its own binding before using it in another expression. A call to `ReadText(input.name)` names an isolated read-only provider. The host supplies the implementation. Arbitrary effects, user-defined records and writes are outside this profile.

The [17 text operations](../Text/README.md) use the same value limits and codec rules. `Count(lines)` counts entries. `Length(text)` counts UTF-16 units. `ByteCount(bytes)` counts bytes. `ParseInt(text)` accepts canonical signed decimal integers, rejecting whitespace, leading zeroes, + and negative zero. `FormatInt(int)` returns the corresponding text. Arithmetic wraps, division truncates toward zero and division or remainder by zero fails.

- Slot zero holds the input. Each node has a distinct ID, result kind, source span and enclosing caller spans. The compiler checks all definitions and limits expansion to 256 nodes, 1,024 bindings and 128 helper calls along a path.
- Value inputs supply operands. A signed guard requires a true or false predicate. Select takes its predicate and just the chosen alternative. After requires prior success or a guarded skip. A serial function retains its own work. A discarded serial helper still gates the caller's result through a compiler-generated copy.
- A potential consumer keeps an input alive. Under prefetch, isolated reads and operations that cannot fail on valid operands can start early. A fallible conversion waits for definite demand. See [the two-read regression](fixtures/choice.msf). An already attempted provider can still fail the scope. To require validation even if its value is discarded, put it in a serial helper.
- The scheduler publishes a ready result, requests cancellation after the last possible use disappears, and drains admitted providers and cancellation callbacks. A stop request requires cooperation. The host cannot guarantee completion of an uncooperative provider.
- Live counts successful values in the slot table. The output and operands briefly coexist at an operation's success event. The next demand pass releases unused values. An After edge retains status alone. See [retention checks](../DataMemory/README.md) for the distinction between slot counts and allocated memory.

This is an experimental compiler profile. Existing integer and straight-line text commands remain available. The original text command evaluates every step, including unused conversions. The editor and mixed inspector share the data graph for compatible straight-line text. The original Text CLI remains available for comparison. A text-only helper whose name collides with a new data operation can still use that older profile.

## Build and inspect

```sh
dotnet "$host" check "$examples/quote.msf"
dotnet "$host" build "$examples/quote.msf" tmp/quote-data
sh Experiments/DataLab/build.sh
```

Keep the generated `app.json` and `app.wasm` together. The graph JSON includes the original source. .NET emits in-memory CIL dispatch and calls the typed library. WebAssembly executes integer instructions and calls named library imports for managed data. The [JavaScript host](Browser.md) owns scheduling, reads, handles and cleanup. Load [the shared text library](../Text/browser.js) before [the graph host](browser.js). The offline lab bundles these dependencies.

## Verify

```sh
dotnet "$host" test
dotnet run -c Release --project Experiments/DemandChecks
dotnet run -c Release --project Experiments/DataLifetime
dotnet run -c Release --project Experiments/DataMemory
dotnet run -c Release --project Experiments/DataRemote -- test
python3 Experiments/DataChecks/check.py
node Experiments/Data/browser-test.cjs
```

Add `--browser` to the last command for Playwright and Chromium. The [differential suite](../DataChecks/README.md) compares values and failures independently. Structural validation cannot establish that the compiler preserved every ordering obligation. The deletion control removes serial edges, preserves the price and exposes the incorrect cancellation. These are bounded tests, with no guarantee that all schedules have identical fault sets.
