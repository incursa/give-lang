// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad;

internal static class SerialCase
{
    private const string LoadId = "main/s/work/load";
    private const string Publish = "main/s/publish";

    internal static void Verify(string text)
    {
        var source = Frontend.Parse(text);
        var graph = Validation.Compile(source);
        int cases = 0, schedules = 0;
        foreach (var faults in Validation.FaultSets(graph, 2))
        {
            bool blocked = faults.Contains(LoadId);
            bool failedWrite = !blocked && faults.Contains(Publish);
            var expected = Expected(blocked, failedWrite);
            var explored = Simulator.Explore(graph, faults, 10);
            Require(explored.Complete && explored.Runs.Length == (blocked ? 3 : 2), "schedule set");
            Require(Compare.Equal(Reference.Evaluate(source, faults), expected), "reference observation");
            foreach (var run in explored.Runs)
            {
                var publish = run.Trace.Single(f => f.Id == Publish);
                Require(publish.State == (blocked ? "blocked" : failedWrite ? "failed" : "ok"), "publish disposition");
                Require(Compare.Equal(run.Observation, expected), "serial observation");
                schedules++;
            }
            cases++;
        }
        var mutant = Validation.RemoveSuccess(graph, Publish, LoadId);
        Verifier.Verify(mutant);
        var leak = Simulator.Execute(mutant, [LoadId]).Observation;
        Require(leak.World.GetValueOrDefault("audit") == 7 && leak.Values.GetValueOrDefault("published") == 7,
            "missing-edge control");
        Require(cases == 4 && schedules == 10, "fault set and schedule counts");
        Console.WriteLine($"PASS {cases} fault sets, {schedules} schedules, 0 mismatches. Removing the load success edge leaked audit=7.");
    }

    private static void Require(bool condition, string invariant)
    {
        if (!condition) throw new InvalidDataException(invariant);
    }

    private static Observation Expected(bool blocked, bool failedWrite)
    {
        // Normalized attempts sort audit before db even though the read physically precedes the write.
        var read = new Event(LoadId, "db", "read", blocked ? null : 0, blocked ? "injected" : null);
        if (blocked)
            return new(new() { ["available"] = 7 }, [read], [new(LoadId, "injected")], []);
        if (failedWrite)
            return new(new() { ["available"] = 7 }, [new(Publish, "audit", "write", null, "injected"), read],
                [new(Publish, "injected")], []);
        return new(new() { ["available"] = 7, ["published"] = 7 },
            [new(Publish, "audit", "write", 7, null), read], [], new() { ["audit"] = 7 });
    }
}
