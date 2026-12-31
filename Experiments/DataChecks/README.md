# Differential checks for mixed data programs

Run from the repository root with the .NET 10 SDK, Python 3.10 or newer and Node.js 20 or newer. No third-party Python or Node packages are needed.

```sh
python3 Experiments/DataChecks/check.py
```

The command builds [Data.csproj](../Data/Data.csproj) in Release, including the legacy text CLI dependency. Use `--no-build` to reuse those binaries. Each program is compiled into a fresh directory under `tmp/` and removed at the end. To reproduce a mismatch, use the same command and the program name, host and zero-based case index in the error.

## What is checked

[fixtures.py](fixtures.py) generates inputs, programs and expectations before compilation. The Python oracle uses arbitrary-precision arithmetic with explicit signed 32-bit wrapping and truncation toward zero. It counts UTF-16 units separately from UTF-8 bytes and applies explicit line splitting, whitespace and ordinal sorting rules. Seed `20261212` makes the generated pipelines reproducible.

[check.py](check.py) compares the expected result, scope success, failing operation and supplier outcome separately with the CLI and the [Node runner](wasm.cjs). Node loads the shipped JavaScript hosts and executes each emitted WebAssembly module. It checks that observer callbacks agree with the report and that reuse leaves the graph unchanged. The suite also samples raw CLI output and compares 44 pure cases with the original text executable.

Node checks the graph's required imports, the single `eval` export and traps for invalid and host-only slots. Run `node Experiments/PlanWasm/boundaries.cjs` for incompatible modules and for missing, repeated or mismatched managed calls.

The graph also supplies the expected event dependencies. Starts require resolved guards, successful or skipped predecessors and available inputs. A selection needs just its chosen value after the predicate. The checks cover one terminal transition per node, bounded previews, peak live counts, publication with one retained value, and drain with none. Hosts may differ in the physical order of independent events.

* The parallel quote publishes 48 for four units and cancels an outstanding read. A serial call retains it. A zero-delay supplier fault can still fail the scope after publication.
* One skipped branch must avoid a read entirely. A separate shared-read example must retain the provider when only one consumer drops the value.
* An ignored ordinary helper can disappear. Its serial counterpart must complete an otherwise unused validation. Additional fixtures cover all four selection result kinds, divide and remainder edge cases, malformed encodings, integer grammar and size limits.

The finite suite covers 42 programs (27 generated or hand-built, four mixed examples and 11 legacy text examples), 227 paired runs including 39 expected runtime failures, 12 invalid programs and three malformed raw input streams. Timer cases assume the synthetic provider can remain outstanding during a short synchronous calculation. The suite does not measure speed, enumerate all schedules, check heap reclamation or drive a browser UI.
