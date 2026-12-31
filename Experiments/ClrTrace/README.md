# Trace callbacks in a compiled Quotes library

Use the .NET 10 SDK and a POSIX shell from the repository root.

```sh
sh Experiments/ClrTrace/run.sh
sh Experiments/ClrTrace/run.sh pair
sh Experiments/ClrTrace/run.sh failure --json
sh Experiments/ClrTrace/run.sh test
```

The launcher builds [Quotes](../ClrInterop/Quotes/Quotes.msproj.json) from a private copy of its source, then compiles [a C# consumer](Program.cs) against the emitted `Quotes.dll` and `Monad.Runtime.dll`. It uses local fixture replies and the [consumer's JSON parser](../ClrInterop/Consumer/RateJson.cs). No supplier server, HTTP requests or package feeds are needed. Build artifacts under `tmp/clr-trace` are removed on exit.

## Read the trace

For example, the beginning of `pair` shows two requests in flight.

```text
   #  Phase     Slot Callback  Source path (callers first)
Quotes.Pair  [pair]  ok
   1  start     $3   Fetch     Comparisons.msf:22:16 -> Comparisons.msf:14:16
   2  start     $5   Fetch     Comparisons.msf:23:17 -> Comparisons.msf:14:16
```

Open [Comparisons.msf](../ClrInterop/Quotes/Comparisons.msf) at line 14. Both requests use that same `Fetch` expression. The callers on lines 22 and 23 and the different graph slots identify the two occurrences. The first reply is held until the other read enters. Completion order can vary. In `serial`, look for the first successful parse before the second read starts. In `failure`, the first parse fails and the second lookup has no starts.

Choose one case, or use `demo` (the default) for all seven.

| Case | Emitted method | What to check |
| --- | --- | --- |
| `retail` | `Price(4)` | Both callback slots omitted |
| `bulk` | `Price(10)` | One fetch and one parse via [PriceJson](../ClrInterop/Quotes/Quotes.msf) |
| `pair` | `Pair(10, 20)` | Both reads start before either finishes |
| `serial` | `SerialPair(10, 20)` | First lookup succeeds before second admission |
| `shared` | `Shared(10)` | One fetch feeds two separately mapped parses |
| `failure` | `SerialPair(10, 20)` | Invalid fixture reply fails parsing and suppresses the second lookup |
| `cancel` | `Price(10)` | Read starts, invocation token is canceled, parse is omitted |

## Machine output and limits

Append `--json` to write one object with a `runs` array to stdout. Each run contains `case`, `export`, `status`, `events` and `omitted`. Each event has a one-based `sequence`, `phase` (`start`, `ok`, `failed` or `canceled`), `slot`, `import`, `location` and outermost-first `callSites`. File names are relative to the Quotes project. Lines and columns start at one. Offsets start at zero. Columns, starts and lengths count UTF-16 code units. Traces omit arguments, replies, results, source snippets and exception messages.

[SourceMap.cs](SourceMap.cs) checks the loaded DLL hashes against `api.json`, validates call ranges against the same source snapshot and joins events by export and slot. It takes each invocation's snapshot after awaiting the generated method. Omitted entries list callback slots with no recorded start, without a sequence or phase. Absence alone cannot distinguish lack of demand from failure or cancellation. The trace covers callback boundaries in these async exports. It cannot reconstruct internal arithmetic, wall time or every permitted schedule.

The `test` command checks the scenarios, caller locations, JSON field sets and invalid event sequences. Exit code 0 includes the expected failure and cancellation fixtures. Usage errors return 1 and consumer trace errors return 2. Build errors stop the launcher before the consumer runs.
