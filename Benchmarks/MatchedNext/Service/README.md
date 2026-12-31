# Authorization and optional quote

[Protocol](Protocol.md) · [Source](Quote.msf) · [Paired host and C# reference](Driver.cs) · [Method evidence](../Shape/analyze.py)

The largest separation in the new workloads is a **local, sequential async export with completed providers**. Give takes about 20–31× the C# time under these conditions. The difference is visible in both revisions and deployments. Responses, work counts and provider order match. Neither revision changed Quoting.dll or Monad.Runtime.dll. These results say little about services dominated by remote waiting.

Each query processes 2,048 requests. Rare admits 128 and dense admits 1,920. Each admitted call reads a factor, divides and publishes a receipt. Denied calls skip both downstream providers. Timed observations include the same callback digest in both arms, and exclude input preparation, process start, first call, tracing and warmups. The C# async method uses the runtime's own integer division. Both paths use cancellation tokens and Task-returning callbacks with identical arguments, work and results on the specified workload. This comparison does not establish general equivalence for arbitrary provider fault behavior.

| Mix | Runtime | Give/C# 82371e0 | Give/C# 324ab82 | ns/request 324ab82 Give / C# | B/request both revisions Give / C# |
| --- | --- | ---: | ---: | ---: | ---: |
| Rare | JIT | 30.65 | 30.92 | 493.0 / 16.0 | 1,918 / 13.5 |
| Rare | AOT | 22.67 | 22.67 | 372.2 / 16.4 | 1,859 / 13.5 |
| Dense | JIT | 20.66 | 20.83 | 932.8 / 44.8 | 3,346 / 202.5 |
| Dense | AOT | 20.62 | 20.30 | 860.4 / 42.4 | 3,245 / 202.5 |

The ratio is the median of two paired ratios. Each arm time shown is the median of its A/B medians. Individual repeat ratios ranged from 19.88 to 31.72. Six of eight revision rows had at least one range above 10% of median. No repeat ratio shifted over 10%, and none crossed the 1.10 target. Raw ranges and flags remain in both archives. All 72 preflight and 32 timing launches passed. Each measured batch reported the same per-request thread allocation for its arm and mix across repeats and revisions. All timed tasks completed synchronously, so the thread counter covers each invocation on its caller. It excludes any unrelated allocations on other threads.

In the five-request controls, a failure of authorization, lookup, arithmetic or publication at request three left exactly two receipts. Cancellation before admission made no provider calls. Denying request three suppressed a provider that would have failed. In a separate suspended-read check the third task stayed incomplete with two publications until the provider was released. Neither the asynchronous wait nor fault handling contributes to the time table.

## What the binaries show

The [emitted plan](../Shape/evidence/api.json) and both IL metadata scans are bound by SHA-256 to the measured assemblies. All 49 inspected methods have the same selected metadata across revisions. The scans describe managed IL. They do not count executed native instructions or assign nanoseconds to individual operations.

- The generated Quote entry is 105 IL bytes and 36 instructions. It checks callbacks, creates an object array for the request and three callbacks, boxes the integer request and calls AsyncFrame.Invoke. A separate 327-byte type initializer installs the nine-node plan once. The first-call measurement is excluded, so repeated plan construction cannot explain this gap.
- The plan has three roots, result 9, authorization 2 and conditional publication 7. AsyncFrame.Invoke creates an Invocation. Its constructor creates a slot array. On first demand, Claim constructs a closure, delegate and Lazy cell, then uses CompareExchange. The result path selects completion tasks, constructs an array, joins the required roots and validates the result. Guarded publication may be requested as a completion even on a denied request, but its provider is skipped. The oracle confirms that no denied lookup or publish occurred.
- C# Reference has an 88-byte entry and a 550-byte MoveNext with three direct provider invocations, cancellation checks and the same division helper. Its state machine has no plan slot array or per-node lazy cell. Completed tasks allow a short synchronous path. The denied result of −1 and gate outputs of 0 or 1 can also benefit from runtime task caches.

The allocation contrasts are consistent with substantial per-invocation overhead even on denial. A linear model with constant bytes per approved and denied request and no fixed batch cost predicts 1,816 B denied and 3,448 B approved for Give JIT, 1,760 and 3,344 for Give AOT and 0 and 216 for both C# deployments. These are estimates from two mixtures. Whole-batch allocation totals are the direct observations. Two points cannot establish linearity or attribute bytes to specific classes.

## Recommended controls

1. Predeclare all-denied, all-allowed and 50% cases, with equal payloads and shuffled order. Vary batch size to test the predicted intercept and per-request allocations. Include cached and uncached response values in both implementations.
2. Factor the same contract into identity, gate-only, read-only and full paths. Compare generated CIL, direct async C#, and a handwritten binding to the same AsyncFrame. Record task, closure and array allocations by type in a separate diagnostic run. Keep single-invocation sharing, fault identity, cancellation and skipped callbacks as mandatory gates.
3. Separate always-completed providers from a deterministic suspension and controlled delay series. Track admission, read and publish counts, continuation scheduling, request latency and process-wide allocations when work can leave the caller thread. Require the same order and failure frontier before comparing throughput.
4. Keep startup and first-call plan creation separate. For any proposed lowering change, pair revisions under the shared lock and inspect generated JIT and AOT code independently. Repeat with equivalent caller and result types. Do not extrapolate this local gap to a network service.

## Replay

From the repository root, the archived checks and method analysis require Python only.

```sh
python3 -B Benchmarks/MatchedNext/Service/results.py --output tmp/matched/service-replay
python3 -B Benchmarks/MatchedNext/Service/test_results.py
python3 -B Benchmarks/MatchedNext/Shape/analyze.py
```

The archive reader checks both service bundles against their digest manifest and the pinned parent stream captures. The per-revision summary schema is `give.matched.service.v1`. It retains each first query, median, range, bytes per request, repeat ratio and work. The comparison schema is `give.matched.service.delta.v1`. Both are provisional. To inspect trusted original assemblies again with SDK 10.0.302, run the following commands.

```sh
sh Benchmarks/MatchedNext/Shape/inspect.sh tmp/matched/next/service tmp/matched/shape-review
python3 -B Benchmarks/MatchedNext/Shape/analyze.py --fresh tmp/matched/shape-review
```

For a new pair, first prepare both parent stream builds and checks using [the parent instructions](../README.md). Use a fresh output tree. Run both service builds, checks and the balanced pair under one timing lock.

```sh
service=Benchmarks/MatchedNext/Service
for archive in "$before" "$after"; do
    python3 -B "$service/service.py" build "$archive" || exit 1
    python3 -B "$service/service.py" check "$archive" || exit 1
done
python3 -B "$service/pair.py" "$before" "$after" || exit 1
for archive in "$before" "$after"; do
    python3 -B "$service/service.py" verify "$archive" || exit 1
done
python3 -B "$service/results.py" --output tmp/matched/service-new \
    --pair tmp/matched/next/service/"$old7"/evidence.json.gz tmp/matched/next/service/"$new7"/evidence.json.gz
```
