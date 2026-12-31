# Calling a mixed graph from C#

Run the headline recovery sample and assertions from the repository root with the .NET 10 SDK and demand modes integrated.

```sh
dotnet run -c Release --project Experiments/Outcomes
```

Reference `Experiments/Outcomes/Outcomes.csproj` from a C# project. The executable assembly exposes `Monad.Outcomes` and references the data runtime. Given a verified `DataGraph graph`, `string input` and a provider `read`, a caller can handle each settled outcome explicitly.

```csharp
using Monad.Data;
using Monad.Outcomes;

var report = await DataRuntime.RunAsync(graph, input, read);
var outcome = DataOutcome.From(graph, report);
switch (outcome)
{
    case DataOutcome.Success success:
        Console.WriteLine(success.Value);
        break;
    case DataOutcome.Partial partial:
        Console.WriteLine(partial.Value);
        Console.Error.WriteLine("Published with errors.");
        break;
    case DataOutcome.Failed failed:
        Console.Error.WriteLine($"No value. Root failures of result: {failed.RootFaults(graph.Result).Length}");
        break;
}
foreach (var fault in outcome.Faults)
    Console.Error.WriteLine($"{fault.Node.Span.Start} ({fault.Node.Op}) {fault.Message}");
```

The sample in `Program.cs` uses a local headline if present. With deferred execution the unused feed stays idle. With prefetch an already admitted feed can fail, so the caller shows the local headline with a warning. An unavailable required feed gets an explicit cached fallback. Conversion errors take a different path. These choices belong to the caller.

## What the outcome preserves

- Success and partial both carry the entire published string, including an empty string. Failed has no value. A fault can precede or follow publication. `AfterPublication` refers to runtime event order, which may differ from when a provider task actually completed.
- `Faults` contains one record per failed operation, sorted by source span start, length and node ID. The original node retains its call sites. Messages come directly from the runtime and may already combine or truncate provider errors.
- `Blocked` preserves a graph of immediate causes in event order. A cause identifies a guard, serial prerequisite, ordinary operand, predicate or chosen input that had already failed or been blocked. A failed guard prevents the body from becoming relevant. A skipped serial prerequisite is neutral. Failures observed later never become retroactive blockers.
- `RootFaults(id)` walks those edges back to distinct failed nodes in source order, even when multiple paths reach the same fault. A published result can have no causal failures while other work fails independently.

## Host and execution errors

A conversion error, an admitted provider exception or a failing cancellation callback appears as a failed node. The runtime may clip its message, while the full chain of blocked dependents remains available. Acknowledged cancellation alone adds no fault. Compiler diagnostics, rejected host inputs and observer exceptions sit outside this API. In particular, the runtime can rethrow an observer exception after drain without returning a report.

Pair the original graph with its drained report. The adapter throws `InvalidDataException` on unknown events, incomplete lifecycles, starts without ready dependencies and unexplained blocks. It relies on canonical integer previews for predicate decisions. Reports have no graph fingerprint, so these checks cannot establish provenance or replay the scheduler.

Tests cover concurrent errors, late cleanup, shared and independent causes, both arms of a choice, malformed events and all 255 links from a clipped provider error to a blocked result at the 256-node limit. Gates establish ordering. Timeouts are stall watchdogs.
