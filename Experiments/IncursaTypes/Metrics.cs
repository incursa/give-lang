// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using System.Diagnostics;
using System.Text.Json;

internal static class Metrics
{
    // Collect local build costs independently from the correctness gates.
    public static void Measure(Func<string, ScalarPlan> compile, string path)
    {
        string[] names = ["Period", "LegacyPairs", "Money", "Charge"];
        var rows = new List<object>();
        for (int sample = 0; sample < 8; sample++)
        {
            for (int n = 0; n < names.Length; n++)
            {
                var name = names[(n + sample) % names.Length];
                long start = Stopwatch.GetTimestamp();
                long before = GC.GetAllocatedBytesForCurrentThread();
                var plan = compile(name);
                var checks = plan.Proof.Checks;
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                var elapsed = Stopwatch.GetElapsedTime(start);
                var operations = plan.Body.Steps.GroupBy(s => s.Activity.Name)
                    .ToDictionary(g => g.Key, g => g.Count());
                rows.Add(new { name, sample, ms = elapsed.TotalMilliseconds, allocated,
                    slots = plan.Body.Steps.Length, operations, checks = checks.Length,
                    proven = checks.Count(c => c.Proven), functions = plan.Functions.ToDictionary(
                        f => f.Key, f => f.Value.Steps.Length) });
            }
        }
        File.WriteAllText(path, JsonSerializer.Serialize(new { runtime = Environment.Version.ToString(), rows }));
    }
}
