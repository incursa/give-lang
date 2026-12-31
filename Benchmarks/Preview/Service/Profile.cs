using System.Diagnostics;
using System.Text.Json;
using Monad.Computation;
using Monad.MapExecution;
using ProductionRunner = Monad.MapExecution.EntryRunner;

namespace Benchmarks;

/// <summary>Time a retained entry directly on one worker. Keep the same
/// calendar binding, cancellation token and expected publication on each
/// invocation. Exclude JSON, transport, queues and response delivery.</summary>
internal sealed class Profile
{
    private sealed record Case(string Name, string Entry, object[] Arguments, string Policy, object? Value,
        int Calls = 0, string? Failure = null);

    private static readonly Case[] Cases =
    [
        new("duration", "Duration", [2L, 12L], "allow", 10L),
        new("contains", "Contains", [2L, 12L, 5L], "allow", true),
        new("overlap", "Overlap", [2L, 12L, 5L, 14L], "allow", 7L),
        new("approved", "Book", [2L, 12L, 5L, 14L], "allow", 7L, 2),
        new("denied", "Book", [-1L, 12L, 5L, 14L], "deny", -1L, 1),
        new("contract", "Book", [-1L, 12L, 5L, 14L], "allow", null, 1, "Contract"),
        new("cancelled", "Book", [-1L, 12L, 5L, 14L], "cancel", null, 1, "Cancelled")
    ];

    private const string Prefix = "host.Calendar.Api.";
    private CancellationTokenSource? cancellation;
    private string policy = "";
    private int calls;
    private long? pending;

    private object Host(HostBinding binding, object[] values)
    {
        if (binding.Contract.Name == Prefix + "Admit" && calls == 0 && values.Length == 0)
        {
            calls++;
            if (policy == "cancel") cancellation!.Cancel();
            return policy == "allow";
        }
        if (binding.Contract.Name == Prefix + "Publish" && calls == 1 && policy == "allow" && values is [long ticks])
        {
            calls++;
            pending = ticks;
            return 0L;
        }
        throw new InvalidDataException("Unexpected provider or callback order.");
    }

    private void Invoke(Case test, Func<object[], CancellationToken, object> run)
    {
        using var source = new CancellationTokenSource();
        cancellation = source;
        policy = test.Policy;
        calls = 0;
        pending = null;
        object? answer = null;
        string? failure = null;
        try { answer = run(test.Arguments, source.Token); }
        catch (ContractException) { failure = "Contract"; }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { failure = "Cancelled"; }
        if (!Equals(answer, test.Value) || failure != test.Failure || calls != test.Calls ||
            pending != (test.Calls == 2 ? (long)test.Value! : null) ||
            source.IsCancellationRequested != (test.Policy == "cancel"))
            throw new InvalidDataException($"Unexpected result or publication in {test.Name}.");
    }

    public int Measure(EntryPackage package, string engine)
    {
        var linked = package.Link(package.Exports, [
            new(new(Prefix + "Admit", [], "bool", Effect.Ordered, "calendar"), "calendar"),
            new(new(Prefix + "Header", [], "long", Effect.Read)),
            new(new(Prefix + "Publish", ["long"], "long", Effect.Ordered, "calendar"), "calendar")
        ]);
        Func<object[], CancellationToken, object> Bind(LinkedEntry entry) => engine switch
        {
            "control" => new CalendarControl(entry, Host).Run,
            "checked" => new ProductionRunner(entry, Host).RunChecked,
            "proof" => new ProductionRunner(entry, Host).Run,
            _ => throw new ArgumentException("Unknown engine")
        };
        var routes = linked.ToDictionary(pair => pair.Key, pair => Bind(pair.Value));
        foreach (var test in Cases)
        {
            int count = test.Failure == null ? 4096 : 256;
            var run = routes["Calendar.Api." + test.Entry];
            for (int trial = -3; trial < 9; trial++)
            {
                long allocated = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                for (int i = 0; i < count; i++) Invoke(test, run);
                long elapsed = Stopwatch.GetTimestamp() - start;
                long bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
                if (trial >= 0)
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        name = test.Name, engine, trial, count, bytes, ns = elapsed * 1e9 / Stopwatch.Frequency
                    }));
            }
        }
        return 0;
    }
}
