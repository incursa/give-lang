# Warm record pipeline probe

Use the generated [Give and jq cases](../Jq/README.md) to check whether the
.NET interpreter and emitted CIL demand the same records and compute the same
sum. This is a diagnostic on stable bytes in memory. The jq process runs
separately in the original application comparison.

From the repository root with .NET 10, Python 3.10+ and jq installed, first
run `python3 -B Benchmarks/Jq/run.py --check`. Pass the directory containing
the printed `evidence.json` to the following commands as `$1`. An existing
complete capture can be reused without jq. Both plans, all five generated
input files and the original application evidence must remain together.

```sh
dotnet build Benchmarks/StageProbe -c Release -m:2 --artifacts-path tmp/probe-build
dll=tmp/probe-build/bin/StageProbe/release/StageProbe.dll
DOTNET_PROCESSOR_COUNT=1 dotnet "$dll" "$1" > tmp/stage-probe.json
DOTNET_PROCESSOR_COUNT=1 python3 -B Benchmarks/StageProbe/check.py \
  "$dll" "$1" tmp/stage-probe.json
```

The probe checks SHA-256 against the supplied manifest, parses each
`PipelinePlan` once, and checks identical filter/map/filter/map bodies across
full and Take(10). `PipelineRunner.Run` and a delegate from `Cil.EmitPipeline`
receive the same byte array, `Records.NextBlock`, `Records.NextLine`,
`Records.Int32` and `RangeOptions(1, 0)`. Each arm has one untimed decoder
count per case and four uninstrumented warmups. Every workload warms before
any measured call. Six pairs per case alternate which arm runs first.
Every result is checked outside the clock.

The JSON retains raw elapsed nanoseconds and current-thread managed bytes
per invocation, their medians, decoder counts, build hashes and input
identities. The boundary includes record traversal, stage execution,
reduction and result allocation. It excludes reading files, loading plans,
emission, decoder instrumentation and output verification. No worker pool,
index, forced GC or JIT tuning is used. Very short prefixes approach timer
resolution. Runtime tier changes and host load can still affect results.

Eight untimed checks put an invalid token after nine or ten survivors.
Only Take(10) after ten survivors may ignore the token. The checker
recomputes the filters, sums and demand from the input, compares original
jq and Give outputs, audits paired order and medians, then tests rejection
of altered plans, input bytes, sums and demand counts on disposable copies.

The [integer interpreter](../../Experiments/MapExecution/MapRunner.cs)
uses stack spans for the values and settlement state of up to 256 slots.
Earlier captures used two managed arrays per invocation. The emitted loop
uses compiled stage methods. Allocation deltas cover the
whole invocation and cannot attribute each byte to a particular stage.
Decoder calls do not measure physical I/O or every stage invocation.
The probe uses original generated benchmark inputs and no vendored jq code.
