# Inspect one rolling stream

Run from the repository root with the .NET 10 SDK and a POSIX shell. Python 3 is only needed for the offline viewer.

```sh
sh Benchmarks/StreamTrace/run.sh tmp/stream-trace
python3 Experiments/PlanViewer/build.py tmp/stream-trace/inspect.json \
  --trace tmp/stream-trace/trace.json -o tmp/stream-trace/trace.html
```

Open the resulting HTML locally. For other runs substitute `truncated.json`, `failed.json` or `canceled.json` and a new output name. The script replaces its six named JSON outputs on success. It builds the compiler with a local feed, runs plan, inspect and build against the same [Dedup project](../Dedup/Rules.msproj.json), and references the generated DLL directly. No corpus or external services are required.

## What to look for

The [host](Program.cs) supplies six synthetic blocks. The [item source](../Dedup/Rules.msf) asks for SHA-1, an ordered membership decision, conditional compression and an ordered append. C# implements these callbacks with the BCL and checks each payload in memory. The rolling runtime handles iteration and scheduling. This demo uses the Dedup plan and generated entry points with a synthetic sink. It does not measure archive throughput.

* `trace.json` captures EncodeOwned. Four unique blocks reach compression. The zero-based ordinals 2 and 4 instead pass a 20-byte digest to the sink. Expect 58 events including six releases. Decisions and commits each follow input order. Other stages may interleave.
* `truncated.json` captures the first seven events of a separate EncodeStream run with rolling enabled. Missing transitions in this prefix say nothing about resource leaks or skipped work.
* `failed.json` and `canceled.json` interrupt the second commit. No later commit starts. Every admitted item has been released by the end of the drain. The number of items already admitted can vary.

The checks also cover a run with tracing disabled, nested scope isolation, snapshot mutation, exact and invalid event limits, monotonic timestamps, byte counts, ordered callbacks and output correctness. Thread assignments and event times are observations, never golden values.

## Capture contract

[StreamTrace](../../Experiments/Runtime/StreamTrace.cs) is opt-in. Use one execution-context scope for **one** owned or rolling invocation. Supply the export and four role IDs from `inspect.exports[].stream`. Run additional or concurrent invocations in independent scopes. Dispose in reverse nesting order after draining. Leave capture disabled during benchmarks because timestamps and synchronization affect the schedule.

```csharp
using var trace = StreamTrace.Begin(planSha256, "Encode", projectSlot, decideSlot, transformSlot, commitSlot);
var report = Rules.EncodeOwned(input, options, projection, decide, transform, commit, token);
var json = JsonSerializer.Serialize(trace.Snapshot(), new JsonSerializerOptions(JsonSerializerDefaults.Web));
```

The `monad.stream.trace.v1` envelope carries `planSha256`, `export`, `limit`, `truncated` and `events`. Hash the full PlanDocument.Write UTF-8 document with LF line endings, excluding the console newline. The demo verifies that digest and the embedded inspection document against plan.json, checks the loaded DLL hashes against build metadata and compares the stream roles. The API accepts a caller-supplied binding. A matching digest identifies plan content and cannot authenticate an arbitrary trace, provider or binary.

| Event field | Meaning |
| --- | --- |
| sequence, ordinal, slot | One-based capture order, zero-based item index, one-based original plan slot. Input uses slot 1. |
| stage, phase | Input admit/release. Project, decide, transform and commit have start then ok, failed or canceled. Transform can instead emit a single skip. |
| nanoseconds, thread | Monotonic time relative to the start of the scope, in 100 ns increments, and managed thread ID. Equal timestamps are possible. |
| bytes, reservedBytes | Input events report raw length and per-item reservation. Starts report operand length. Successful projection and transform report output length. Other size fields are zero. |

The default cap is 4,096 events, configurable from 1 to 65,536. An additional event marks the snapshot truncated. The retained prefix never grows past the cap. Take snapshots after drain. An in-progress snapshot can contain unfinished calls. The recorder omits payloads, digests of individual inputs, receipts and exception messages. Sizes, order, thread IDs and branch choices remain visible. The separate inspection document includes source text.
