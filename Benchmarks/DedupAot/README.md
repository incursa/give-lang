# Native AOT for the Dedup encoder ROI

Run from the repository root with Python 3.10+, a .NET 10 SDK, the platform's
Native AOT compiler and linker prerequisites, and system libz. The shared
[Dedup host](../Dedup/) uses LP64 macOS or Linux. Tested on macOS arm64.
Restore uses nuget.org with auditing enabled. Native AOT and runtime packs
are pinned to 10.0.16. The .NET CLI home, package cache, scratch space and
build outputs stay under `tmp/`.

```sh
python3 Benchmarks/DedupAot/build.py
```

This builds the Release library compiler and emits `Rules.msproj.json` with
`--stream Encode`. For a paired comparison, reuse the managed build's exact
DLLs instead. With the [managed benchmark](../Dedup/) already built and
the [reference](../DedupReference/) controls prepared, run the following.

```sh
python3 Benchmarks/DedupAot/build.py --library-dir tmp/dedup/bin
python3 Benchmarks/DedupAot/check.py >tmp/dedup-aot-parity.json
tmp/dedup-aot/Dedup roi --input tmp/dedup-reference/inputs/mixed.dat \
  --output tmp/example-aot.ddp --mode cil --cuts pthreads \
  --workers 2 --window 64 --schedule cooperative
```

Use a fresh archive path for each run. The build copies only `DedupRules.dll`
and `Monad.Runtime.dll` as file references. The native executable contains
the compiled code and needs no adjacent assemblies or runtime compiler.
A 64 KiB zero-input smoke test runs before installation. The sibling
`build.json` records SDK, runtime, target and SHA-256 hashes for the
executable, input DLLs and host sources.

The project compiles the same Dedup C# files with `DEDUP_ROI_ONLY` defined.
The entry point accepts only `roi` and uses the shared source-generated JSON
writer. It preserves the managed arguments, timing boundaries and counters.
In CIL mode the generated stream calls the host's SHA-1, ordered index, zlib
and ordered writer operations. In C# mode the host supplies the control
logic directly. Both modes use the same runtime scheduler. The timed region
includes stream work and output creation through close. Input preload,
archive validation and reporting are outside the region. A fresh managed
process may include first-use JIT costs.

The parity check requires matching DLL hashes and compares fresh JIT and
AOT archives byte for byte on the generated mixed, aligned, unique and
zero controls. It checks saved serial and pthreads reference archives when
present, reports which ones it checked, and exercises invalid requests and
overwrite refusal. Use the same zlib for byte comparisons. `--jit-dir` and
`--inputs` select alternate local fixture directories. Schedule counters
and clock readings vary across runs and are unsuitable as equality checks.
