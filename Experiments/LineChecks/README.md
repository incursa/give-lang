# Give line reduction checks

Run either command from the repository root with the .NET 10 SDK.

```sh
sh Experiments/LineChecks/run.sh
dotnet run -c Release --project Experiments/LineChecks
```

The shell wrapper builds with at most two jobs and a local empty package feed. Build outputs go under `tmp/line-checks`. A passing run emits one JSON object. An assertion failure or a stalled rendezvous gives a nonzero exit.

[Framing.cs](Framing.cs) uses a generated, forward-only stream and an independent byte-at-a-time line-length check. LF counts toward the limit. CR, NUL and high bytes remain payload. For lengths 0 through 7, it enumerates every placement of LF with five block sizes and three read fragment limits. These 3,825 executions plus UTF-8 and three 1 MiB boundary cases give 3,829 framing cases. Each successful run must reproduce every input byte, expose only complete lines and return the expected totals. Fragment size must preserve the split for a fixed input and block size. The checks allow a full buffer ending in a partial line to emit an earlier complete prefix before EOF is known.

[Program.cs](Program.cs) checks parameter limits, empty input, invalid result widths, signed overflow and stream ownership. A regression uses two blocks in a single wave with one available lane. An earlier data failure must win even when the next callback throws a different CLR exception or input lookahead fails.

Four two-lane cases hold block A while block B finishes, throws, or cancels. Both callbacks must drain before the method returns. The checks cover cancellation observed and ignored by the callbacks, failure order, and admission of a second wave on success. The 15-second watchdog detects stalls. No elapsed time determines correctness.

Run `MONADSHARP_STRESS=1 sh Experiments/LineChecks/run.sh` to generate exactly 4 GiB of LF bytes and then one byte over the limit. A synthetic reducer charges one minimum signed integer per byte. This exercises absolute block origins, the minimum valid 64-bit sum and the admission cap without a large file. The test copies about 8 GiB cumulatively. The regular suite leaves it off.

These are direct C# checks of the synchronous runtime API. The [cross-engine suite](../RecordChecks/check.py) covers compiled Give programs.
