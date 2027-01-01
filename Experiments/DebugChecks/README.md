# Stepping the Apps scheduler

Run from the repository root with the .NET 10 SDK and Python 3.10 or newer. The suite uses the Python standard library and starts a fresh Apps process for each session.

```sh
dotnet build Experiments/Apps/Apps.csproj -c Release
python3 -B Experiments/DebugChecks/verify.py
```

To exercise an existing build, pass its DLL path as the sole argument.

```sh
python3 -B Experiments/DebugChecks/verify.py /absolute/path/to/Apps.dll
```

The suite copies application fixtures into a temporary directory under ignored `tmp/`, adjusts provider delays there and deletes those copies on exit. It does not build or modify Apps. A failed check or watchdog timeout exits nonzero.

## What the checks establish

- The program header contains the compiled source, graph, effective inputs and occurrence sites. Two calls through the same helper map to the same expression and different caller lines. The fixture includes CRLF and a character spanning two UTF-16 code units.
- The host waits for a command after each transition, including drain. A background reader detects unsolicited output and EOF while the driver holds a step. After the final `next` or an explicit `stop`, the host must exit successfully without first needing stdin to close. Closing stdin while paused also stops execution.
- Trip reads reach the requested concurrency limits of 1, 2 and 3. A failed serial predecessor blocks later starts. A supplier read can lose demand before admission or after starting. A second consumer can keep it alive after publication. A provider ignoring cancellation can still fail after publishing the price.
- Every start must have visible inputs, selection, permission and resource predecessors. A select needs only its chosen alternative. Every occurrence has to settle before drain. Publication, cancellation request, drain and process exit are checked separately.

## Live pause probe

Three sessions request a supplier failure for the same small quote. Prompt stepping releases demand and the provider acknowledges cancellation. In the second session the driver withholds `next` at the first synchronous step after provider admission. The timer can finish during this pause. The scheduler can publish the same price after resuming, but it must now report the provider failure. The third session uses `--record`. The same hold must preserve the original cancellation because execution finished before stepping began. The test checks the `recorded` header in all three sessions.

The probe holds the step for three times the configured half-second delay. It compares event order and outcomes, without requiring a particular elapsed time. It assumes prompt stepping is faster than that delay and the provider can progress during the longer hold. A heavily stalled machine can violate those assumptions. The checks observe the CLI boundary and cannot establish physical thread overlap or the lifetime of arbitrary external work.
