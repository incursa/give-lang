// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Text.Json;
using Monad.Runtime;

namespace ClrTrace;

internal static class Checks
{
    internal static void Verify(List<Recording> runs, SourceMap map)
    {
        // A new public property would also enter the JSON trace. Keep data out.
        using var json = JsonDocument.Parse(Program.Json(runs));
        Fields(json.RootElement, "runs");
        foreach (var run in json.RootElement.GetProperty("runs").EnumerateArray())
        {
            Fields(run, "case", "export", "status", "events", "omitted");
            foreach (var e in run.GetProperty("events").EnumerateArray())
                Fields(e, "sequence", "phase", "slot", "import", "location", "callSites");
            foreach (var site in run.GetProperty("omitted").EnumerateArray())
                Fields(site, "slot", "import", "location", "callSites");
        }
        Fields(json.RootElement.GetProperty("runs")[0].GetProperty("omitted")[0].GetProperty("location"),
            "file", "start", "length", "line", "column");

        static void Fields(JsonElement value, params string[] fields) =>
            Require(value.EnumerateObject().Select(p => p.Name).ToHashSet().SetEquals(fields));

        var byCase = runs.ToDictionary(run => run.Case);
        var retail = byCase["retail"];
        foreach (var run in runs.Where(r => r.Case is not ("failure" or "cancel")))
        {
            Require(run.Status == "ok" && run.Events.All(e => e.Phase is "start" or "ok"));
            if (run.Case != "retail") Require(run.Omitted.Length == 0);
        }
        Require(retail.Events.Length == 0 && retail.Omitted.Select(s => s.Import).SequenceEqual(["Fetch", "JsonRate"]));
        var bulk = byCase["bulk"];
        Require(bulk.Events.Select(e => e.Phase).SequenceEqual(["start", "ok", "start", "ok"]));
        Require(bulk.Events[0].Location is { File: "Quotes.msf", Line: 20, Column: 16, Length: 12 });
        Require(bulk.Events[2].Location is { File: "Quotes.msf", Line: 11, Column: 20, Length: 14 });
        Require(bulk.Events[2].CallSites is [{ File: "Quotes.msf", Line: 21, Column: 17 }]);
        Require(bulk.Events.Where(e => e.Phase == "start").Select(e => e.Slot)
            .SequenceEqual(retail.Omitted.Select(s => s.Slot)));

        var pair = byCase["pair"].Events;
        Require(pair.Length == 8 && pair.Take(2).All(e => e is { Import: "Fetch", Phase: "start" }));
        Require(pair[0].Slot != pair[1].Slot && pair[0].Location == pair[1].Location);
        Require(pair[0].CallSites is [{ File: "Comparisons.msf", Line: 22, Column: 16 }]);
        Require(pair[1].CallSites is [{ File: "Comparisons.msf", Line: 23, Column: 17 }]);
        var serial = byCase["serial"].Events;
        Require(serial.Length == 8 && serial[3] is { Import: "JsonRate", Phase: "ok" }
            && serial[4] is { Import: "Fetch", Phase: "start" });
        var shared = byCase["shared"].Events.Where(e => e.Phase == "start").ToArray();
        Require(shared.Select(e => e.Import).SequenceEqual(["Fetch", "JsonRate", "JsonRate"]));
        Require(shared[1].CallSites.Single().Line == 6 && shared[2].CallSites.Single().Line == 7);
        Require(shared[1].Location.File == "Quotes.msf" && shared[1].CallSites.Single().File == "Comparisons.msf");

        var failure = byCase["failure"];
        Require(failure.Status == "failed" && failure.Events.Length == 4 &&
            failure.Events[^1] is { Phase: "failed", Import: "JsonRate" });
        Require(failure.Omitted.Length == 2 && failure.Omitted.All(s => s.CallSites.Single().Line == 32));
        var canceled = byCase["cancel"];
        Require(canceled.Status == "canceled" && canceled.Events is [{ Phase: "start" }, { Phase: "canceled" }]
            && canceled.Omitted is [{ Import: "JsonRate" }]);

        var start = new CallbackEvent(1, "Price", bulk.Events[0].Slot, "Fetch", "start");
        var ok = start with { Sequence = 2, Phase = "ok" };
        Reject(start);
        Reject(start, ok with { Sequence = 3 });
        Reject(start, ok, start with { Sequence = 3 }, ok with { Sequence = 4 });
        Reject(start with { Phase = "ok" });
        Reject(start, start with { Sequence = 2 }, ok with { Sequence = 3 });
        Reject(start with { Export = "Shared" }, ok);
        Reject(start with { Import = "JsonRate" }, ok);

        void Reject(params CallbackEvent[] events)
        {
            try { map.Map("bad", "Price", "ok", events); }
            catch (TraceException) { return; }
            throw new TraceException("Accepted invalid callback trace.");
        }
    }

    private static void Require(bool condition, [CallerLineNumber] int line = 0)
    {
        if (!condition) throw new TraceException($"Trace assertion failed at Checks.cs:{line}.");
    }
}
