# DataRuntime slot retention

From the repository root with the .NET 10 SDK and the mixed data runtime integrated, run

```sh
dotnet run -c Release --project Experiments/DataMemory
dotnet run -c Release --project Experiments/DataMemory -- --allocations
```

The default run checks 21 hand-built graphs against the public `DataRuntime.RunAsync` API and exits with a failure on any mismatch. Hand-built graphs fix the number of slots and their consumers independently of compiler optimizations. Cancellation cases use the provider token to open a gate after publication. A 15-second watchdog catches hangs. No timing measurement decides the outcome.

## Reading the table

- `input-utf8` counts bytes in the input encoded as UTF-8.
- `hold-peak` models keeping the input and every successful value until drain on the same execution schedule. Failed, skipped and canceled nodes never add slots.
- `model-peak` comes from offline last-use intervals. `live-peak` is the runtime's reported peak. Every event's `Live` must also match, including publication and drain.
- `hold-sum` and `live-sum` add the respective slot counts over events. Events have unequal durations, so compare these sums only within a row.

| Graph | Hold peak | Runtime peak | What determines the peak |
| --- | ---: | ---: | --- |
| Unused read and invalid parse | 2 | 2 | Both stay unstarted |
| Two consumers of split lines | 7 | 3 | Shared lines survive the first use |
| 64 copies and a concatenation chain | 128 | 65 | All copies become ready before reduction |
| Early branch collapse with total operations | 6 | 3 | The losing input expires when the predicate arrives |
| Same branch with an independent consumer | 7 | 4 | The independent consumer extends the losing input's lifetime |
| 256 alternating UTF-8 encodes and decodes | 257 | 2 | The old operand and new result coexist at each successful operation |

## Independent checks and limits

The model uses event order for materialization and termination, fixture-supplied predicate outcomes and a single reverse pass over graph edges. It computes inclusive intervals ending at the latest consumer, capped for losing branches. A status prerequisite can force a computation without keeping its result. A late successful provider occupies a slot for its own completion event. A late fault preserves the published result and fails the run. The model reads neither previews nor live counters to construct intervals.

Six negative controls inject early release at first use, an incorrect peak, a pinned status predecessor, over-retention of a losing arm, premature release of a shared losing arm and full retention. The first defect preserves the correct peak. Tests also check outcomes, admission, skips, provider settlement and terminal events.

This checks aggregate counters for these traces. Equal counts can hide swapped values. Copies can share an object, and the published result, trace, provider tasks and other references can outlive slot release. The experiment makes no claim about physical reclamation or peak heap size.

The optional probe samples process-wide `GC.GetTotalAllocatedBytes(precise: true)` deltas around the actual runtime call, including verification, code generation and report construction. It reports a median of five after two warmups for each 64-step graph. Inputs of 4 and 65,536 bytes have the same slot profile. Allocation figures depend on the runtime and background activity and have no pass threshold. The hold baseline is an analytical comparison only.
