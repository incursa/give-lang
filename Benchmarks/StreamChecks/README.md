# Ordered stream contract checks

From the repository root with the .NET 10 SDK, run

```sh
sh Benchmarks/StreamChecks/run.sh
```

The shell wrapper uses an empty local package feed and writes build output under `tmp/stream-checks`. Alternatively run `dotnet run -c Release --project Benchmarks/StreamChecks`. The executable prints one JSON result and exits unsuccessfully on an assertion or stall.

The checks call `Monad.Runtime.OrderedStream.Run` directly from C# with generated arrays and synchronous callbacks. They exercise the runtime boundary. Source compilation, generated CIL, actual compression, file I/O and throughput are separate concerns.

- **Admission and ownership.** Check ceiling arithmetic, overflow, malformed options, pre-cancellation, empty items, oversized items, insufficient byte credit before source advancement and four invalid kernel lengths. A repeated read-only array consumes credit for each occurrence. A one-item window allows reuse after commit. The producer poisons the previous contents on resumption. Padded projections expose only the written prefix.
- **Order and demand.** Eight runs combine both decision polarities with worker, shared budget and grain controls. Ten items yield six transforms and four skips. The four windows contain 4, 3, 2 and 1 items. The second reaches 20 raw bytes with a 13-byte threshold and an 8-byte item limit. The first reaches 140 reserved bytes with two 16-byte buffer charges per item plus 12 raw bytes. These logical reservations exclude other process memory.
- **Stop boundaries.** Twelve inline cases inject a fault or cancellation on the second pull, projection, decision, transform, commit or receipt. The exact callback prefix checks that a successful commit that requests cancellation still delivers its receipt. A throwing commit delivers none.
- **Drain and budget.** Twelve two-lane cases hold either the caller or its helper in projection or transform. The other callback finishes, faults or requests cancellation. Both must leave before the scope exits. A sibling stream using the same policy can run inline during drain. A follow-up stream verifies that the permit returns.

A 15-second watchdog catches stalls. Gates determine ordering. An eligible map can queue a helper without overlapping callbacks, so only the forced rendezvous asserts two concurrent workers. The suite covers these schedules and generated inputs. It does not cover all races, unsafe span retention or simultaneous independent faults.
