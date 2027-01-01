// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Acme;
using ClrInterop;
using Monad.Runtime;

namespace ClrTrace;

internal static class Program
{
    private static readonly string[] Cases = ["retail", "bulk", "pair", "serial", "shared", "failure", "cancel"];
    private const string Usage = "Usage: sh Experiments/ClrTrace/run.sh " +
        "[demo|retail|bulk|pair|serial|shared|failure|cancel|test] [--json]";

    private static async Task<int> Main(string[] args)
    {
        bool json = args is [.., "--json"];
        if (json) args = args[..^1];
        string command = args.FirstOrDefault() ?? "demo";
        if (command is "--help" or "-h") { Console.WriteLine(Usage); return 0; }
        if (args.Length > 1 || (command is not ("demo" or "test") && !Cases.Contains(command)))
        {
            Console.Error.WriteLine(Usage);
            return 1;
        }

        try
        {
            var map = new SourceMap();
            var runs = new List<Recording>();
            foreach (var example in command is "demo" or "test" ? Cases : [command])
                runs.Add(await Invoke(example, map));
            if (command == "test") Checks.Verify(runs, map);

            if (json) Console.WriteLine(Json(runs));
            else if (command == "test") Console.WriteLine("PASS emitted CLR callbacks, source maps and trace checks");
            else
            {
                Console.WriteLine("   #  Phase     Slot Callback  Source path (callers first)");
                foreach (var run in runs) Print(run);
            }
            return 0;
        }
        catch (TraceException error)
        {
            Console.Error.WriteLine(error.Message);
            return 2;
        }
        catch (Exception error)
        {
            // Never echo exception messages from providers.
            Console.Error.WriteLine($"Unable to complete the callback trace ({error.GetType().Name}).");
            return 2;
        }
    }

    internal static string Json(List<Recording> runs) =>
        JsonSerializer.Serialize(new { runs }, JsonSerializerOptions.Web);

    private static async Task<Recording> Invoke(string example, SourceMap map)
    {
        const string firstReply = """{"rate":13}""";
        const string secondReply = """{"rate":11}""";
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var held = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<string> Fetch(int units, CancellationToken token)
        {
            if (example == "cancel")
            {
                cancel.Cancel();
                return Task.FromCanceled<string>(token);
            }
            if (example == "failure") return Task.FromResult("{}");
            if (example == "pair")
            {
                // Release the first reply only once the other read has entered.
                if (units == 10) return held.Task.WaitAsync(token);
                held.SetResult(firstReply);
            }
            return Task.FromResult(units == 10 ? firstReply : secondReply);
        }

        string export = example switch
        {
            "pair" => nameof(Quotes.Pair),
            "serial" or "failure" => nameof(Quotes.SerialPair),
            "shared" => nameof(Quotes.Shared),
            _ => nameof(Quotes.Price)
        };
        using var trace = CallbackTrace.Begin();
        string status;
        try
        {
            var token = cancel.Token;
            int result = await (export switch
            {
                nameof(Quotes.Pair) => Quotes.Pair(10, 20, RateJson.Parse, Fetch, token),
                nameof(Quotes.SerialPair) => Quotes.SerialPair(10, 20, RateJson.Parse, Fetch, token),
                nameof(Quotes.Shared) => Quotes.Shared(10, RateJson.Parse, Fetch, token),
                _ => Quotes.Price(example == "retail" ? 4 : 10, RateJson.Parse, Fetch, token)
            });
            if (result != (example switch
                { "retail" => 48, "bulk" => 140, "pair" or "serial" => 24, "shared" => 294, _ => null }))
                throw new TraceException($"Unexpected outcome for {example}.");
            status = "ok";
        }
        catch (InvalidDataException) when (example == "failure") { status = "failed"; }
        catch (OperationCanceledException e) when (example == "cancel" && e.CancellationToken == cancel.Token)
        {
            status = "canceled";
        }
        return map.Map(example, export, status, trace.Snapshot());
    }

    private static void Print(Recording run)
    {
        Console.WriteLine($"Quotes.{run.Export}  [{run.Case}]  {run.Status}");
        foreach (var e in run.Events) Show(e.Sequence.ToString(), e.Phase, e);
        foreach (var site in run.Omitted) Show("-", "omitted", site);
        Console.WriteLine();

        static void Show(string sequence, string phase, Site site)
        {
            var path = string.Join(" -> ", site.CallSites.Append(site.Location));
            Console.WriteLine($"  {sequence,2}  {phase,-8}  ${site.Slot,-3} {site.Import,-9} {path}");
        }
    }
}
