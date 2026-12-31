# Provider access and work admission

Run from the repository root with the .NET 10 SDK and a POSIX shell.

```sh
sh Benchmarks/Access/run.sh --check
mkdir -p tmp
DOTNET_PROCESSOR_COUNT=2 sh Benchmarks/Access/run.sh > tmp/access-evidence.json
```

The script builds the local MonadSharp compiler, emits `AccessRules.dll` and builds the C# host. It uses an empty package feed and removes its private scratch directory. Diagnostics go to stderr. Stdout contains one JSON document. The check mode verifies every path once. Use the full run for exploratory measurements.

## Who decides what runs?

[Access.msf](Access.msf) expresses a pair of independent calls and a conditional fingerprint. Both use the existing omissible CLR `read` contract. Generated CIL implements the dependencies, branch choice, result handling and callback invocation. C# implements the kernels, file access, queue, prediction, cancellation, cleanup and updates. No compiler or runtime changes are required.

Three questions need separate answers.

| Question | Decision in this pilot |
| --- | --- |
| Does the application need the result? | The source branch selects a fingerprint only for a repeated size. Host policy may start eligible work earlier. |
| Who may use this state concurrently? | The providing object binds its gate and shared or exclusive claim to the method. Access lasts through the returned task, including asynchronous cleanup. |
| What must change together? | An increment owns one exclusive claim from load through store. Separate protected calls can lose an update even if the caller awaits them in order. |

[AccessGate.cs](AccessGate.cs) grants the leading batch of readers or one writer. Later readers cannot overtake a queued writer. A canceled waiter withdraws, while cancellation of an active task leaves ownership intact until settlement. Fairness assumes finite holders. The order is arrival at this gate. It gives no source-order or minimum-ordinal guarantee.

A typed delegate checks method shape. The binder additionally matches provider identity, access, settlement and requested omission, cancellation or whole-update promises. These are host assertions. A negative control shows a dishonest cursor can satisfy the declared shape and consume input. Cursor aliases need one owner. Separate cursors can advance independently. Two file handles to the same mutable ledger share its gate. A provider must keep handles alive until tasks drain.

## A · Matched CPU pair

`generated=false` calls C# Task.WhenAll and `generated=true` calls the emitted Pair. Both use the same two Task.Run callbacks and one provider with the indicated claim. The uint32 xorshift kernel applies left 13, right 17 and left 5 to seeds 123456789 and 987654321. Every pair checks the unsigned wrapping sum. For 0, 1, 256 and 8,000,000 rounds per seed it must equal 1111111110, 2963372350, 2463607591 and 2918781402 respectively.

Each row in `a` measures nanoseconds per pair, including scheduling and the result check. Small batches contain 128 pairs and the long batch contains one. Grants and queued requests cover the full batch. Peak readers counts shared ownership, so it is zero for exclusive callbacks. Grants can overlap without proving simultaneous CPU execution.

## B · Synthetic file application

A seeded generator writes 48 files of roughly 64 KiB. Twelve pairs share a size. Four pairs differ only in the final byte and eight are identical. The other 24 sizes are unique. Each scan enumerates metadata, groups sizes, probes two paths at a time, groups full SHA-256 results in input order, updates a local ledger once per pair and verifies the exact expected pairs and digest. The digest oracle uses bytes before writing the fixtures. Hash agreement is adequate for this fixture, not a general proof of byte equality.

| Host policy | File probes | Never started | Stopped after 4,096 bytes | Full hashes | Payload bytes read |
| --- | ---: | ---: | ---: | ---: | ---: |
| OnDemand | 24 | 24 | 0 | 24 | 1,572,996 |
| Prefetch | 36 | 12 | 12 | 24 | 1,622,148 |
| Eager | 48 | 0 | 0 | 48 | 3,148,848 |

Prefetch deliberately predicts every other file before consulting the computed size frequency. A gate holds each prediction after a real prefix read. Losers stop and drain. Winners reuse the same task. Eager completes all probes. Each path must invoke exactly 24 selected callbacks and record eight ledger updates. Payload counts exclude metadata and ledger I/O. The `b` rows measure milliseconds from directory enumeration through final verification. Generation and compiler startup are outside the timer. Warm caches, per-file allocation, seeks, task dispatch and host policy affect these numbers.

## Interpretation and limits

The full run disables tiering, warms each path once and alternates direct and emitted order across five measured batches. Process count settings affect the runtime's processor view without pinning threads. Use the per-sample fields to inspect contention. Timings from a busy machine cannot establish a general speedup.

[Checks.cs](Checks.cs) uses explicit gates for reader overlap, a waiting writer with 32 later readers, cancellation during cleanup, withdrawal, reentry, failure and reacquisition. It also samples 64 grant/cancel races, exercises aliases, and contrasts a lost update with 64 serialized increments. The test deadline only detects stalls.

This experiment has one claim per operation. Multi-group atomic acquisition, durable transactions, cross-process exclusion, automatic alias or inode detection, mutable file versions and storage queue budgets remain outside it. A language extension would need to represent shared versus exclusive claims separately from demand and verify binding across physical instances. Whole updates and logical ordering still need explicit contracts.

All files are generated locally. The fixture and harness are original research code using the repository's compiler and .NET BCL. The CPU recurrence follows the team's common comparison specification. No upstream benchmark implementation, dataset or third-party package is redistributed. This workload is synthetic and is independent of PARSEC Dedup and fclones.
