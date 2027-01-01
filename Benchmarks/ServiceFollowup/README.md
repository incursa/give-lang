# Fast local Quote with completed providers

**Give and C# now allocate the same managed bytes on this workload. The generated export still takes 2.39–4.16× the direct C# time.** The two historical captures had a 20–31× gap. Here the largest remaining cost relative to C# is a JIT request usually denied by the first callback. Test the completed-provider path without losing callback isolation, error identity, cancellation or tracing.

This is an **exploratory** observation. No other lab jobs were active, but Finder and mediaanalysisd each used approximately one core. Every row had at least one arm with a range above 10% of its median. No A/B ratio shifted by 10% or crossed the 1.10 target. This is one provisional family under [NORTH_STAR](../../NORTH_STAR.md). It does not establish a regression, service tail latency, throughput under load, CPU scaling or a portfolio result.

## Measurements

[Predeclared protocol](Protocol.md) · [Original comparison](../MatchedNext/Service/README.md) · [Raw launches and pins](evidence/b100aeb.json.gz) · [CPU preflight](evidence/preflight.txt) · [Generated route](evidence/b100aeb.inspect.json) · [Untimed controls](evidence/controls.txt)

Each request authorizes once. Rare admits 128 of 2,048 requests and skips lookup and publication for 1,920. Dense reverses those counts. The C# reference directly awaits the same delegates, uses the same division helper and null and cancellation checks, and returns the same receipt or −1. Both include the common callback and reply digest. Every timed provider and export completed immediately. The two arms share the same driver binary per deployment.

| Mix | Mode | Give / C# ns per request | A ratio | B ratio | Median ratio | Bytes per request, both | Ratio at 324ab82 |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Rare | JIT | 65.42 / 15.73 | 4.147 | 4.172 | 4.160 | 13.5 | 30.92 |
| Rare | Native AOT | 45.82 / 16.92 | 2.733 | 2.684 | 2.709 | 13.5 | 22.67 |
| Dense | JIT | 131.29 / 44.13 | 2.940 | 3.010 | 2.975 | 202.5 | 20.83 |
| Dense | Native AOT | 99.45 / 41.52 | 2.392 | 2.397 | 2.395 | 202.5 | 20.30 |

Each time is the median of two pass medians. Each ratio is the median of two ratios of medians. All 144 measured batches across 16 fresh launches are retained, plus first traversals and three warmups per launch. All 36 driver checks passed. The historical 324ab82 Give arm took 493.0, 372.2, 932.8 and 860.4 ns respectively. Give times here were 85.9–88.4% lower. The C# arm moved −2.1% to +3.0%. Revisions ran at different times with different binaries. The observations cannot assign that difference to a particular edit. Allocation counts cover the calling thread and exclude unrelated background threads. All batches agreed within each row.

## What changed

The older plan used AsyncFrame.Invoke. The b100aeb [emitter](../../Experiments/Library/Cil.AsyncSequence.cs) selects async-sequence with reason sequential-int32. There are nine live operations, three provider resume sites and two saved slots. It needs no invocation object array, slot array or lazy memo cells. The generated value-type state advances through [AsyncSequence.Run](../../Experiments/Runtime/AsyncSequence.cs), using ReadOne and a separate async ValueTask boundary per admitted callback. This isolates synchronous ExecutionContext changes. The C# reference awaits directly. Guard evaluation, state advancement, task validation, tracing and cancellation checks are plausible contributors to remaining time. These measurements do not identify a per-operation cost or justify dropping those semantics.

A separate check held the third lookup until exactly two receipts were published. Authorization, read, division and publication faults stopped at the predicted prefix. Denying a failing read suppressed it. Pre-cancellation issued no calls. [AsyncBench](../../Experiments/AsyncBench/Checks.cs) additionally confirmed skipped, shared, serial and parallel JSON read behavior, including both independent reads starting before either was released. These use the non-integer frame route. They contribute no latency samples.

## Provenance and replay

Signed source b100aebbecf4087dd3efb3c330590678d808e6d5, source tar SHA-256 7edd032714bb9f9abe679a62798c1afc8f19b88dc65879503288f7a0c07b233c. The archive was extracted privately and this harness added separately. The original Quote project and driver, inputs, oracle, host, SDK and runtime match both historical manifests. The generated library, runtime, C# driver build and AOT binary have new hashes. The evidence gzip SHA-256 is a1985f155b075cd799a35d515d3da016e353e1b28ef27094b9bb92ccf8bb81a9. Run from the repository root with Python 3.11 or newer.

~~~sh
python3 -B Benchmarks/ServiceFollowup/replay.py
~~~

This checks the archive, pinned harness, inspection and historical archives, reconstructs every work and trace expectation, checks each launch and prints medians, ranges and differences. The baseline had two load preflights. The first released the lock without launching any driver when six probes fell below an initial 88% idle screen. With persistent macOS work the second checked for competing lab processes and at least 75% idle. It observed 75.98% idle. The real shared lock was held continuously through all driver phases and verification. No timed launch was retried. No system process was altered. Keep this load caveat with the result.

## Rebuilding and reserving a slot

Use a pristine private extraction of the specified archive with this harness added. The source archive and extraction must correspond. Use a fresh absolute output directory. Provide an offline cache matching [the seven published hashes](../ScoreCapture/packages.json). On macOS arm64 SDK 10.0.302 with the local Apple linker, run the following only when other lab reservations allow builds.

~~~sh
lab=Benchmarks/ServiceFollowup
out=$(mktemp -d /private/tmp/quote.XXXXXXXX)
mkdir "$out/feed"
cp "$NUGET_PACKAGES"/*/10.0.16/*.nupkg "$out/feed/"
sh "$lab/build.sh" "$out"
sh "$lab/controls.sh" "$out"
python3 -B "$lab/capture.py" pin "$out" --archive "$archive"
~~~

The feed must contain exactly the seven pinned packages. The build uses its own .NET home, empty package cache and two processors. The controls use the unmodified Job body with a clock-free entry point. The measured driver uses the historical one-processor and no-tiering policy. The extra checks and orchestration are outside the timing interval.

**Only after an explicit exclusive slot grant**, set lock to the absolute path of the coordinator's existing shared tmp/give-preview/measure.lock and hold to the active reservation marker. Use the following wrapper as the single owner of the OS lock. Never call the inner measure command directly or wrap the wrapper in another lock. The initial campaign used an external Python fcntl wrapper with the same shared lock. The archived capture.py intentionally remains byte-identical. Keep the slot log, including load and failed launches. See the separate [repeat policy](Repeat.md).

~~~sh
python3 -B "$lab/slot.py" --lock "$lock" --hold "$hold" --approved "$archive" "$out" > "$out/slot.log" 2>&1
python3 -B "$lab/capture.py" verify "$out/evidence.json.gz"
~~~
