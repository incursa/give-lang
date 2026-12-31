# Native AOT from emitted CIL

Run from the repository root with Python 3.10+, the .NET 10 SDK, the host's
Native AOT toolchain (including a native linker) and `file`. The driver targets
the current macOS or Linux RID. The first restore may download runtime and
compiler packs from NuGet.org. Build outputs, logs, SDK home, NuGet configuration,
package cache and evidence stay under `tmp/`.

```sh
python3 Benchmarks/NativeAot/run.py --check
python3 Benchmarks/NativeAot/run.py --repeat 5
```

The last stdout line names the evidence JSON. Each run uses a fresh directory.
`--check` runs one checked sample per case. Use `--source REVISION` to label an
experiment, `--library-cli PATH/Monad.Library.dll` to substitute a prebuilt
compiler, or `--runtime-version 10.0.16` to select a matching servicing version
for both self-contained publishes (10.0.16 by default). No SDK install or global
NuGet change is required. The runner requests one MSBuild node and one ILC
compilation thread. It sets the .NET processor count to two, disables tiered
compilation and requests workstation GC.

## What becomes native

The build-time compiler emits Kernels.dll and Shipping.dll from [Kernel.msf](Kernel.msf)
and the repository's [Shipping project](../../Experiments/Interop/Shipping).
The driver checks their hashes and verifies they agree on Monad.Runtime.dll.
[NativeBench.csproj](NativeBench.csproj) takes just these three library file
references. Both consumer builds compile the same [C# host](Program.cs). One
ships CoreCLR and JITs the application code. The other compiles reachable IL
ahead of time. The runner copies only the native executable into a fresh folder
and executes it there. Both programs must confirm their runtime version and
whether dynamic code is supported. Compilation, code generation and NuGet
restore are outside all measurements.

Direct static calls keep the exercised exports reachable under trimming. There
is no runtime emission, assembly discovery, reflection-based invocation or
trimmer root list. The build treats IL warnings as errors. Success here only
covers the linked methods. Updating a DLL requires republishing the native
program. Dynamically discovered exports, plugins, reflection-heavy callbacks and
other operating systems need separate verification. A native executable can
still depend on system libraries. The JIT payload size includes its runtime
and excludes PDBs. Native bytes count the executable alone, excluding debug
symbols.

## A · Matched synthetic kernel

Each pair starts at 123456789 and 987654321. Each unsigned 32-bit chain applies
three XOR shifts (left 13, right 17, left 5) per round. The two results add
modulo 2^32. The non-inlined loop is C# in **both** paths. The direct C# control
calls it twice. MonadSharp owns the two independent delegate calls, dependency
join and addition in the export path. This measures the generated call boundary
and execution policy. It cannot establish native code quality for a loop written
in MonadSharp.

The driver checks six fixed round counts against independent reference answers,
including 2,918,781,402 at 8,000,000 rounds per arm. Each process warms the
selected variant, times one batch and consumes every result in a checked
wrapping checksum. The evidence records elapsed nanoseconds and process-wide
managed bytes allocated during the batch. Allocations can include background
activity. The main statistic is the median of per-pair batch means. Whole-process
wall and CPU samples also include startup, warmup, checking, output and exit.

The original compiler runs synchronously. If Pair's API advertises
`adaptive-pair`, the driver also measures explicit one- and two-worker limits.
A separate process warms the site four times and traces the next call. The
report shows the decision, distinct managed threads and overlap of the two
recorded intervals. Overlap includes any descheduling and does not prove CPU
residency. A single worker must show zero overlap. The probe stays outside
timings. Separate checks count two independent calls, one shared call and zero
calls for the unselected path.

## B · Shipping application

Each launch reads 4,096 deterministic synthetic TSV orders. C# parses the input,
calls the generated price, carton, manifest and decoding exports and hashes
the full receipt stream. The library handles branch choice, integer arithmetic,
route cleanup, byte snapshots and UTF-8 conversion. The fixture includes 1,539
retail orders with an intentionally unusable bulk rate and 820 saved-manifest
branches. Python independently constructs all expected receipts. Every launch
must match the digest and branch counts. The primary measurement includes the
entire fresh process, file I/O, checksumming and exit. Fixture generation is
excluded. File and executable caches may already be warm.

The JSON stores all samples, hashes, compiler mode and run order. Treat runs on
a busy machine as exploratory. Repeat on an idle host before comparing small
differences. The driver makes no performance assertions.

## Attribution

The sources and generated orders are project fixtures. The xorshift workload
uses the team-specified recurrence, with reference answers cross-checked against
the independent arithmetic implementation in the Rayon track. No upstream
benchmark corpus, third-party source or binaries are vendored. The .NET SDK
resolves Microsoft.DotNet.ILCompiler, Microsoft.NET.ILLink.Tasks and Microsoft
runtime packs under their package licenses (MIT with bundled third-party notices).
Retain the applicable runtime notices when redistributing a published application.
