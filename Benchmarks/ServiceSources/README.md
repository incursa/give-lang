# Rebuild a measured CLR service

These files reproduce the source inputs for the [service comparisons](../../GIVE_SCORECARD.md#compiler-and-runtime-overhead). They separate the measured compiler and runtime from later changes to either one. Each row starts with the signed Give 0.14.33 source. A build name selects the exact patches in [inputs.json](inputs.json), in order. The compressed [inputs](inputs.zip) contain source diffs only.

Use a checkout with the baseline commit available. Choose a fresh destination. The preparation command reads the historical tree from local Git, checks every input digest and materializes the requested build outside the current source files. It leaves the index and the current checkout untouched. Run it without arguments to verify the catalog alone.

```sh
scratch=$(mktemp -d)
python3 -B Benchmarks/ServiceSources/prepare.py
python3 -m zipfile -e Benchmarks/ServiceSources/inputs.zip "$scratch/patches"
python3 -B Benchmarks/ServiceSources/prepare.py seq "$scratch/reference"
python3 -B Benchmarks/ServiceSources/prepare.py guard "$scratch/candidate"
for tree in "$scratch/reference" "$scratch/candidate"
do
  dotnet build "$tree/Experiments/Library" -c Release -m:2 -nr:false
done
```

Keep the benchmark harness in the checkout containing this guide. Use the staged compiler and its matching runtime for each arm. The later tests and harness may require APIs absent from earlier builds.

| Build | Change from the reference or earlier named build |
| --- | --- |
| `base` | Signed implementation before the new sequence fast path |
| `seq` | Shared reference for the later CLR studies. A successful callback can continue within the current generated call. |
| `settlement` | Handwritten provider state machine, including the correction to cancellation and context handling |
| `untraced` | Smaller provider methods for unobserved calls |
| `trace` | One tracing choice on entry, with both traced and unobserved methods |
| `activation` | Explicit provider activation with ordinary asynchronous settlement |
| `shared` | Shared continuation on eligible waits after trace selection |
| `traceActivation` | Trace selection and explicit provider activation |
| `pair` | Specialization for two independent reads, preserving all five context boundaries |
| `guard` | Trace selection, grouping of identical guards and a verified immediate join |
| `guardActivation` | Same emitted guard code with explicit activation |
| `lean` | Smaller shared suspension state after trace selection |
| `pairValue` | Private single-consumer value tasks after independent read specialization |
| `closed` | Verified binding of the chosen total unary calculation, with an ordinary dynamic export |
| `direct` | Guard simplification and direct completed or suspended delivery, including the single continuation |
| `pairDescriptor` | Independent reads with one immutable descriptor per export |
| `pairJoin` | Same descriptor and two observed tasks passed to the span overload of `Task.WhenAll` |
| `adaptive` | One runtime picks the measured JIT and Native AOT provider paths for the guarded service |
| `privateRead` | Same runtime with a verified closed calculation, its private unobserved core and the original dynamic entry |

## Read the comparisons

The [latency control](../ServiceLatency/), [variants](../ServiceVariants/), [closed read](../ServiceClosed/), [independent reads](../ServiceBalance/), [fixed-arity join](../ServiceJoin/Protocol.md), [combined closed read](../ServiceCore/Protocol.md) and [Directory](../ServiceDirectory/) have separate schedules. Reproduce the inputs before consulting their manifests. Published DLL identities are specific to the compiler inputs, assembly identity, SDK and flags in the corresponding report. Some configurations include test files to preserve the exact input hashes. No timing command is part of this preparation step.

An implementation under study can save allocation while taking more time. Consult both columns in each report before picking a build for further work. An unchanged CLR callback must still be isolated from execution context changes when another thread completes its task. That obligation belongs to .NET integration. The portable operations and effect ordering are common to every build.
