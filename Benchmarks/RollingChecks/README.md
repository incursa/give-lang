# Rolling stream checks

Run from the repository root with the .NET 10 SDK.

```sh
sh Benchmarks/RollingChecks/run.sh
```

The script builds against the local runtime with an empty package feed. Standard output contains one JSON record. Build files stay under `tmp/rolling-checks`. Alternatively run `dotnet run -c Release --project Benchmarks/RollingChecks`.

[The overlap probe](Gates.cs) uses three lanes, leaving one coordinator and room for two transforms. Item 0 waits for item 1 to enter. Item 1 holds its borrowed input and output until the test releases it. At widths 2 and 4 the test checks two behaviors.

- In the original windowed control, commit and refill both occur after release.
- In rolling mode, item 0 commits and its receipt is observed. Item 1 still holds its buffers while the **first replacement item actually runs its projection**. The checkpoint therefore records one receipt and exactly width + 1 source pulls.

The remaining gates inject a first-commit fault, cancellation inside a successful commit, and a held transform fault after refill. They check the exact visible prefix, exception or token identity, source disposal, exit of the held callback, and worker permit reuse. A successful commit retains its receipt even if it requests cancellation.

[The credit checks](Program.cs) independently count live items and bytes from source pull through receipt. Each generated input has 1–8 bytes and two 16-byte reservations, including skipped transforms. A new pull needs 40 bytes of remaining credit. The checks also cover the raw threshold, ordered callbacks on the coordinator thread, shared worker limits and the rolling window-equivalent count.

These are direct runtime checks with generated inputs. They do not exercise the source compiler, compression, transport, all schedules or simultaneous competing faults. The 15-second watchdog catches stalls. No timing comparison determines whether overlap occurred.

[Ownership checks](Ownership.cs) exercise the transfer API on success, cancellation during a pull, source and observer exceptions, an oversized item and a repeated lease. A 17-byte input with two equally sized outputs requires three 32-byte buckets. A 95-byte limit must reject before taking the input. A 96-byte limit runs both cold adaptive kernels inline and releases the input.
