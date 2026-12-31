# Byte graph placement inside a CIL host

This experimental host runs a closed Give byte graph on the CPU, on an
optional Windows OpenCL GPU, or on both. It always builds the CPU path
from the same verified entry package. Placement never changes the package
or selects a deployment target. The [Metal host](../MetalHost/Loops.md)
has its own bridge, residency policy and commands.

## Run a graph

Build the checks and host with the .NET 10 SDK. Once restore assets are
present, run these commands from the repository root in PowerShell.

```powershell
dotnet build Experiments/AcceleratorChecks -c Release --no-restore -m:1
$graph = 'Experiments/AcceleratorHost/bin/Release/net10.0/AcceleratorHost.dll'
$source = 'Experiments/ArrayFusionChecks/Monitor.gv'
dotnet $graph explain --graph Monitor.Inspect $source
dotnet $graph cpu --graph Monitor.Inspect $source pixels.bin samples.bin secondary.bin
dotnet $graph compare --graph Monitor.Inspect $source pixels.bin samples.bin secondary.bin
dotnet $graph auto --model inspection.json pixels.bin samples.bin secondary.bin
```

Supply one raw file per argument in declaration order. Repeat complete
groups of files for a series of calls. Each input may contain up to
1,048,576 bytes. The last example takes a saved single-entry
`EntryPackage` with the same signature and needs no Give source.

- `explain` reports sources, passes, placement eligibility and output slots.
- `cpu` uses emitted CIL without opening a device.
- `gpu` requires a GPU for the proved transforms. Joins stay on the CPU.
- `compare` requires a GPU and compares every transform with its CPU
  result, including hidden intermediates. It checks every byte.
- `auto` starts on the CPU. Repeated expensive inputs can trigger paired
  comparisons and a different choice for each eligible transform.

Automatic mode stays on the CPU where the Windows adapter can't run.
On Windows, the first probe checks every required OpenCL function in
the system loader before creating a context. This includes readback,
synchronization and release. A missing function is a discovery failure.
The current comparison keeps its CPU result, later transforms run on
the CPU and subsequent calls on that runner skip discovery. Forced
`gpu` and `compare` calls report the failure.

Execution writes one line per completed call to standard output. A line
contains the numeric status followed by one base64 field per output, in
declaration order. An oversized join returns status 5 and empty fields.
Placement reports on standard error include a digest of the verified
model, the reason for each choice, host intervals and completed transfers.
Device time includes setup, buffer allocation, upload, launch, synchronization
and readback. Transfer and compute intervals are parts of that time.
They are host measurements. A failed transfer has no confirmed byte count.

## Read a placement report

Each JSON line identifies the model, requested `mode` and one-based
`call` within the command. It describes computation before the output
write. A successful report alone cannot confirm publication. A failed
trace write stops the command. Once an output write starts, even a
partial failure consumes that result's single publication attempt.

For each slot, compare `plannedRoute` and `plannedReason` with the actual
`route` and `reason`. The `bytes` field is the logical size of the slot.
Only completed device results contribute to `uploaded` and `downloaded`.
A zero count on an outage makes no claim about bytes in flight.

| `recovery` | Meaning |
| --- | --- |
| `Recompute` | The device failed. After draining it, the CPU computed this missing transform once. |
| `UseReference` | The comparison already had a private CPU answer. The runner kept it. |
| `Bypass` | Work planned for that device moved to the CPU before submission. |
| `null` | The original choice ran. |

The `outage` object keeps the first failed slot and failure category.
`stage` and `nativeStatus` identify the operation and driver return code
when available. For example, the driver can report an allocation failure
during upload. Only the invocation that observed the failure sets
`detectedThisCall` to true. Later reports retain the cause while that
runner keeps the device offline. A CPU run without a device has no
outage record. An unknown failure code or operation makes the device
report invalid. The runner drains the queue, stops the call and refuses
further work. A preflight refusal has an empty visit list and a
`rejectedJoin` object with its slot, required bytes and limit.

## What can move

[ByteGraph](../Library/ByteGraph.cs) verifies a pure entry and the
[stencil proof](../Library/Stencil.cs) checks each source, offset, border,
intermediate and result. Only total, length-preserving transforms can go
to the device. Ordered work, host reads, escaping guards and unproved
recurrences are refused. Use the ordinary runtime for those programs,
exact visit observations and call budgets.

The host snapshots the arguments and checks extents before dispatch.
A supplied graph iteration limit covers one visit per byte per proved
pass. A shared producer spends that allowance once. A comparison or
recovery implements the same logical visits. Neither receives a fresh
allowance. A CPU join waits for both incoming edges, even when both
refer to the same producer. Independent transforms can overlap on one
CPU lane and one device queue.

OpenCL uses two private buffers for successive passes of a transform.
It transfers one input and reads back one result. Each completed graph
slot is then available on the host, including to a CPU consumer after
device loss. No partial buffer is published. A confirmed device outage
in automatic mode disables the queue on that runner. After drain, keep
completed slots and any private CPU answer from a comparison. Execute
only missing work once on the CPU. A failed drain, invalid completion,
disagreement, cancellation, exhausted limit or publication failure stops
the call. A failed drain prevents reuse of that queue and its buffers.
An in-flight kernel can delay cancellation until the queue drains.

## How automatic placement learns

Each runner keeps four recent lengths per transform. File lengths estimate
future uses. Actual buffer lengths control every dispatch. If a later
file's length is unavailable, the estimate excludes that call. The host
opens each input in call order. An unreadable input stops its own call
without suppressing earlier results or hiding an earlier output error.
Measurements stay in memory. No input bytes, results or decisions go
into the model.

1. Run four CPU calls and ignore the first timing. If the median of the
   other three predicts less than 10 ms over 64 calls, defer testing for
   64 calls. Skip a probe when the series cannot finish the comparisons
   and still have a use left.
2. Compare one startup call and five more pairs. Charge all six device
   calls, including startup. Keep the CPU answers during comparison.
3. Require four of five wins and a device median strictly below 90% of
   the CPU median. Estimated savings over the next 64 uses, or the
   remaining series if shorter, must exceed the full cost of the probes.
4. Review a win after 64 uses. Consecutive losses extend the review
   interval to 128 and then 256 uses. A new runner starts without history.

The report's `remaining` count estimates later calls with the same input
lengths. A decision held between reviews has a `cost` object. Its
`reviewIn` count includes this use. The CPU median is in `cpuMedianUs`.
An inexpensive CPU baseline can defer probing. In that case the device
measurements are null.

After paired comparisons, `wins` counts steady-state device wins and
`deviceMedianUs` includes transfer and synchronization. The runner compares
`probesUs` for all six trials against `savingsUs`, the difference between
the medians multiplied by `uses` at review time. The reason identifies
the first failed test, whether the win count, margin or cost of probing.
The report retains this evidence for a device choice even if a later
outage moves the actual work to the CPU.

## Typed reductions

[The grouped adapter](OpenClGrouped.cs) implements the existing
`GroupedDevice` delegate for a bound component. Use it with
`RunWithDevice` or `CreateBatchRunner` inside the host. The byte graph
command accepts byte graphs only. The component owns typed admission,
comparison, cancellation and [batch placement](../MetalHost/Grouped.md#repeated-typed-batches).

The adapter checks the detached columns against the invocation's
[range and per-key proof](../Computation/GroupedRows.Bounds.cs).
It initializes sums, minima and maxima to zero, checks the completed row
count and validates the entire table before returning it. Unsafe partial
sums and cross-field dependencies retain ordinary Give execution in
automatic mode. A forced device call requires the proof.

## Check placement and recovery

[ADR 0005](../../docs/decisions/0005-placement.md) and
[X15 through X18](../../docs/specs/execution.md#hardware-and-recovery)
cover these paths. Run the portable checks everywhere. Add `--opencl`
for physical comparisons on a Windows GPU with an OpenCL C 1.2 compiler.
An explicit physical check fails if no compatible device is available.

```powershell
$checks = 'Experiments/AcceleratorChecks/bin/Release/net10.0/AcceleratorChecks.dll'
dotnet $checks
dotnet $checks --filter fallback
dotnet $checks --filter recovery
dotnet $checks --filter diagnostics
dotnet $checks --filter layered
dotnet $checks --filter nested
dotnet $checks --filter device --opencl
dotnet $checks --filter grouped --opencl
```

Use `--filter fallback` to check CPU execution with no adapter and with
each required OpenCL function missing in turn. It runs without a native
loader or GPU. The other filters are `graph` and `placement`.

Use `--filter nested` to check sums, minima and maxima over two fields of
the same nested record type. The check swaps the fields between kernels,
changes the distribution of masked keys and injects a readback failure.
It also checks that unsafe sums and cross-field reads stay on the CPU
and that invalid tables fail before publication.

Use `--filter layered` to exercise all 16 assignments of four transforms
around two CPU joins. The Give entry shares a smoothed buffer and returns
a record with a repeated field. The check loses a readback at each selected
transform and compares all fields with a CPU calculation. Add `--opencl`
to exercise the same assignments and failures on a physical device.

The portable suite uses an independent calculation, the checked evaluator,
controlled timings and a device substitute. It injects allocation, launch, transfer and reset
failures without disrupting hardware. Physical checks also discard a
readback after real GPU execution to exercise recovery with a partially
completed graph. A forced mixed assignment checks
dependencies on real hardware independently of whether the automatic
policy finds a speed advantage.

## Check the browser compiler on the CPU

[BrowserCpu.mjs](../AcceleratorChecks/BrowserCpu.mjs) exercises a separate
WebAssembly target. It takes the trusted artifact directory from the
browser compiler's `check.ps1 -NoBuild -BrowserBackend <library> -ArtifactsPath <directory>`.
Use `BrowserWasm.mjs`, `compiler.mjs`, `compiler.wasm` and `offset.wasm`
from the same build. The check loads those modules as code. Run it only
against a build you trust.

```powershell
node Experiments/AcceleratorChecks/BrowserCpu.mjs ./compiler-output
```

For the standalone check, use a trusted `give-compiler.wasm` and its
matching `BrowserWasm.Standalone.mjs`. These two files are sufficient.
The compiler requires Wasm garbage collection and exception handling.
Missing files, unsupported features and unexpected imports fail the
check. The check never substitutes a hosted entry.

```powershell
node Experiments/AcceleratorChecks/BrowserCpu.mjs --standalone ./standalone-output
```

To compare both compiler paths, build them from the same verified package.

```powershell
node Experiments/AcceleratorChecks/BrowserCpu.mjs ./compiler-output --standalone ./standalone-output
```

For a browser integration build, pass the exact standalone file. The
check uses the adapter beside that file and never guesses which of
the two files named `compiler.wasm` is the standalone image.

```powershell
node Experiments/AcceleratorChecks/BrowserCpu.mjs ./browser-check/bundle --standalone ./browser-check/standalone/compiler.wasm
```

The check starts one Node worker at a time. It changes the reported CPU
count from one to eight with WebGPU absent, then keeps eight and simulates
an unavailable adapter and denied GPU access. Each worker compiles the
same [edits](../AcceleratorChecks/BrowserPrograms.mjs). The emitted bytes
and refusal offsets must agree across workers and selected compiler paths.

- Run each emitted program without imports. Check both status and result
  through `run`, then the value or trap through `main` on the same instance.
- Check swapped record fields, unused faults, nested loop exits, signed
  overflow, string iteration and indexing by Unicode scalar. For nested
  loops the reference sums each row independently of the loop control flow.
- Require exact UTF-16 refusal positions, including after a surrogate pair
  and a combining mark. An invalid host input must fail before compilation
  can return a program or a source diagnostic.
- Keep earlier output buffers across edits. A refusal must leave the next
  compilation usable, and equal-length edits with different shift operators
  must produce their own results.

This exercises the compiler and emitted modules independently of the page
and its user interface. For runtimes supporting V8's `--wasm-jitless` or
`--liftoff-only` switches, pass the switch before the script to repeat
the check with the Wasm interpreter or baseline compiler.
