# Bounded ordered streams

Write an ordinary function for **one item**. The build can specialize a verified function into a synchronous stream driver. One invocation processes a finite input sequence with a private decision resource and a separate output resource. The compiler does not introduce a loop keyword or infer ownership of arbitrary objects.

## Try it

From the repository root with the .NET 10 SDK, use a fresh output directory for the last command.

```sh
dotnet run -c Release --project Benchmarks/StreamPilot
dotnet run -c Release --project Benchmarks/StreamPilot -- --test
dotnet run -c Release --project Experiments/Library -- plan Benchmarks/Dedup/Rules.msproj.json
dotnet run -c Release --project Experiments/Library -- build Benchmarks/Dedup/Rules.msproj.json tmp/compiled-stream --stream Encode
```

Set `<MonadSharpStream>Encode</MonadSharpStream>` in an [SDK project](../../Benchmarks/Dedup/Dedup.csproj) for the equivalent incremental build. The generated library ships with Monad.Runtime.dll. The compiler and plan model are build dependencies only.

## What the plan means

The [Dedup item](../../Benchmarks/Dedup/Rules.msf) expands to nine activities. The [recognizer](../Computation/StreamPlan.cs) walks the graph by roles. Classification and payload construction can live in different helpers. Project and transform take the same bytes. The decision and commit have distinct ordered resources. A nonzero decision is true, including a negative integer.

```text
                           one input
                         /           \
                 project(bytes)       |
                     |      \         |
               decide(key)   |        |
                     |       |        |
                 select 0/1  |        |
                     |       |        |
                  tag = 0    |    tag = 1
                     |       |        |
                     |    use key   transform(bytes)
                     |       |        |
                     |       +---+----+
                     |           |
                     +---- commit(tag, payload)
                                 |
                              receipt
```

Both literal arms must select complementary zero and one values. The transform must be guarded by the positive tag. The projection supplies the other arm. All four host operations must have distinct names. Extra operations, serial barriers, grouped claims, changed wiring, and unsupported signatures fail the requested specialization before publication. This narrow rule preserves the producer's choices. There is no general transformation for arbitrary loops.

The ordinary method still uses its scalar ABI, including snapshot validation and async ordered callbacks. A requested stream build adds three entry points. The runtime does not invoke the scalar method for each item.

| Method | Work |
| --- | --- |
| `EncodeStream(input, options, project, decide, transform, commit, token)` | Full execution. Only selected inputs invoke transform. |
| `EncodeOwned(input, options, project, decide, transform, commit, token)` | Rolling execution with one fresh `StreamInput` per item. The receiver releases transferred buffers. |
| `EncodeDecisions(input, options, project, decide, token)` | Explicit prefix measurement. Decisions still mutate the index. No transform, sink or receipt result. Use fresh owners for a subsequent full run. |

All return `StreamReport`. The CIL contains the classification test compiled from the select and calls the shared executor. The executor implements the proven ordering, demand and iteration. The synchronous binding order follows the table above regardless of manifest order. The selected export's `api.json` entry has a `stream` object with schema `monad.stream.v1`, method names, role slots, polarity, ordered resources and provider names. Join the slots to `graph.nodes` to locate the source. `isAsync` describes the scalar method.

For an independent producer, construct a [Plan](../Computation/Plan.cs) or load one with [PlanDocument.Read](../Computation/PlanDocument.cs). [StreamBinding.Run and RunOwned](../StreamExecution/StreamBinding.cs) check the same shape, resolve exact operation names, check declared resource names and reject identical owner objects before touching input. See [independent execution](../StreamPlanChecks/Parity.cs). The binding has no compiler dependency. The direct CIL entry takes typed delegates. Its caller must supply separate, exclusive resource owners. Neither path detects hidden state shared through aliases.

## Portable operation contract

* A source supplies complete, stable byte sequences in order. Empty items are valid. A repeated array must stay immutable until every use settles. Each occurrence is charged separately.
* A pure kernel reads its input and writes a prefix of separate storage. It returns the exact prefix length. Given nonnegative integers F and N, and positive D, the maximum is `F + ceil(N × inputLength / D)`. Overflow and lengths outside the bound fail. No view survives a synchronous call. Kernels may overlap and must be deterministic and safe to call concurrently.
* One ordered decision consumes each projected prefix. Tag zero forwards that prefix. Tag one demands a transform of the **original** item. The ordered sink receives only the selected prefix and returns an integer. The final sink result is `LastReceipt`, null for an empty or decision-only run.
* Across items, decisions preserve source order and commits preserve source order. There is no edge from commit of item i to decision of item i+1. An index update must therefore be private or independently recoverable. A failure can leave more decisions than commits. A sink's successful return is its acknowledgment. If it requests cancellation and returns normally, the receipt observer still runs for that committed item. A throwing sink has no receipt. A throwing observer cannot undo a commit.
* A failed run has no automatic rollback. Do not retry against partially advanced state without a recovery protocol. Dedup discards its private index and unpublished staging files. These are application policies.

## Current .NET implementation

[BufferOperation](../Runtime/BufferOperation.cs) maps the contract to spans and a checked integer extent. [BufferLease](../Runtime/BufferOperation.cs) reserves zero for empty storage and otherwise a power of two from 16 bytes through 64 MiB. Rents must fit the reservation. The visible region is cleared on rent and the pool receives a clear request on return. Dispose after every borrower has returned. Disposal cannot revoke an already copied span.

By default [OrderedStream](../Runtime/OrderedStream.cs) fills a window, projects, decides in order, transforms selected items and commits in order. It releases each completed row and drains admitted helpers before discarding pending rows or advancing the source. Windows do not overlap. Three limits control admission.

| Limit | Enforcement |
| --- | --- |
| Window | Hard cap of 1 to 4,096 items. |
| RawLimit | Stop after reaching this target. A last item can take the total up to RawLimit + MaxItemBytes − 1. |
| ByteLimit | Before pulling, leave room for one maximum input and every potential output. Charge each actual input length plus its maximum projection and transform buckets, including eventual skips. Omit transform storage in decision-only mode. |

These figures exclude provider state, index growth, iterator read-ahead, idle pool storage, workers, native workspaces and object overhead. They cannot bound process RSS. Only selected items actually rent transform buffers.

Each pure map uses at most the smaller of the work count, configured workers and the available grain count. The default grain is 16 KiB of demanded input per lane. A zero grain disables that filter. The caller participates. Helpers use the shared [CPU budget](../Runtime/CpuExecution.cs) without waiting for a permit. Nested maps stay inline. The worker limit applies to an invocation and spare permits, not callers on unrelated threads. Stopping is cooperative. Already admitted work may finish. The first captured map fault propagates after helpers drain. Concurrent failures are not aggregated. A synchronous provider that never returns can prevent cleanup.

The report counts items, actual transforms, windows, peak items and bytes, queued helpers, peak occupied map lanes and four stage timers in Stopwatch ticks. Queueing alone cannot establish overlap. Timers exclude source enumeration. Commit timing includes observation and normal row release. See [forced overlap and drain](../../Benchmarks/StreamChecks/), [buffer checks](../BufferChecks/), [historical parity](../../Benchmarks/StreamParity/) and [latency routing](../../Benchmarks/StreamPilot/).

## Rolling execution

Set `Rolling = true` on `StreamOptions` for the array driver. The owned driver always rolls. Decisions-only stays windowed. A single caller pulls, decides and commits in order. [RollingStream](../Runtime/RollingStream.cs) admits a replacement as soon as an earlier commit releases enough credit. Later transforms can still be running. It reserves the same worst-case credit before a pull as the windowed mode, including the input bucket for pooled sources. The raw threshold still uses logical lengths.

[StreamInput.Copy](../Runtime/StreamInput.cs) snapshots one chunk into a cleared pool lease. `Borrow` wraps stable storage without copying. Each successful pull transfers one fresh live wrapper to the executor. Do not dispose a transferred wrapper, hold on to a span or yield the same wrapper twice. Each output receipt runs while its projection remains live. On failure or cancellation, the coordinator stops admission and joins started kernels before disposing outstanding inputs and the iterator. Unpulled storage remains the producer's responsibility. An exception in the source, an ordered callback or a kernel stops the run. Concurrent faults have no guaranteed precedence.

The coordinator counts toward the worker limit. Helpers serve both pure stages from one queue. With a single lane, nested work or exhausted permits, everything stays on the caller. Standard rolling mode dispatches both pure stages whenever it has helpers. `Adaptive = true` in rolling mode trains a separate cost per byte on each stage. Inputs below `GrainBytes` start inline. After eight samples, small inputs qualify at an estimated 25 microseconds divided by the square root of spare lanes (capped at eight). The caller helps when the queue already contains at least one item per helper. Zero grain forces dispatch if permits are available.

Rolling reports use `Windows = ceil(Count / Window)` for compatibility. This is a capacity equivalent, not a barrier count. `Queued` counts persistent helpers. `InlineKernels + DispatchedKernels` equals projections plus demanded transforms. `PeakWorkers` counts overlapping pure work, excluding coordination. Project and transform ticks sum lane durations and can overlap. `WaitTicks` measures coordinator waits. See [held-transform checks](../../Benchmarks/RollingChecks/) and [archive parity](../../Benchmarks/RollingParity/).

### Cooperative execution and observation

With `Rolling = true` and `Cooperative = true`, the coordinator serves
ordered commits, decisions and new admissions first. Before waiting it may
take one queued kernel. It then rechecks the ordered head. This uses the
existing caller lane. A long kernel can delay a newly ready commit. The
`cooperative` Dedup setting uses owned input and disables adaptive filtering.
[Caller gates](../../Benchmarks/CooperativeChecks/) and [independent tests](../../Benchmarks/CooperativeAdversary/)
exercise cancellation, receipt ordering, draining and permit reuse.

For a bounded recording of an invocation, use the [stream trace demo](../../Benchmarks/StreamTrace/)
and [plan viewer](../PlanViewer/). The plan fingerprint covers the static
document. Provider identity and the trustworthiness of a recording depend
on the host. Capture changes scheduling and is disabled for timed runs.
