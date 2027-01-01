// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Computation;
using Monad.MapExecution;
using Monad.Runtime;

internal static class RangeChecks
{
    private static void Check(bool ok)
    {
        if (!ok) throw new Exception("Range check failed.");
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Invalid range accepted.");
    }

    public static void Test()
    {
        var plan = new RangePlan("sample.Block", "sample.Item", 3);
        var json = plan.Write();
        Check(RangePlan.Read(Encoding.UTF8.GetBytes(json)).Write() == json);
        foreach (var bad in new[] { "null", json.Replace("v1", "v2"), json.Replace("input", "completion"),
            json.Replace("sample.Item", "a..b"), json.Replace(":3", ":0"), json.Replace("{", "{\"order\":\"input\","),
            json.Replace("{", "{\"extra\":1,") })
            Reject(() => RangePlan.Read(Encoding.UTF8.GetBytes(bad)));

        var binding = new RangeBinding(plan.Reset, plan.Cut, 3,
            (s, _) => Math.Min(17, s.Length), (s, _) => Math.Min(3, s.Length));
        byte[] data = new byte[257];
        var expected = new List<ByteSlice>();
        for (int i = 0; i < data.Length; i += 17)
        for (int j = i; j < Math.Min(i + 17, data.Length); j += 3)
            expected.Add(new(j, Math.Min(Math.Min(i + 17, data.Length) - j, 3)));
        foreach (var budget in new[] { 0, 16, 31, 32, 63, 64, 128, 1024 })
        foreach (var workers in new[] { 1, 2 })
        {
            using var trace = TraversalTrace.Begin();
            Check(RangeRunner.Run(plan, binding, data, new(workers, budget)).SequenceEqual(expected));
            var events = trace.Snapshot().Events;
            Check(events.Where(e => e.Kind == "lease").All(e => e.Bytes <= budget));
            Check(events.Where(e => e.Kind != "lease").Sum(e => e.Count) == expected.Count);
            Check(events.Any(e => e.Kind == (budget >= 32 ? "index" : "stream")));
        }
        foreach (var invalid in new[] { binding with { Minimum = 1 }, binding with { Reset = "other.Block" },
            binding with { Cut = "other.Item" }, binding with { NextRegion = (_, _) => 0 },
            binding with { NextRecord = (_, _) => 1 }, binding with { NextRecord = (s, _) => s.Length + 1 } })
            Reject(() => RangeRunner.Run(plan, invalid, data, new(2)).ToArray());

        using var stop = new CancellationTokenSource();
        using var capture = TraversalTrace.Begin();
        using (var rows = RangeRunner.Run(plan, binding, data, new(2, 64), stop.Token).GetEnumerator())
        {
            Check(rows.MoveNext());
            stop.Cancel();
            try { rows.MoveNext(); throw new Exception("Ignored cancellation."); }
            catch (OperationCanceledException) { }
        }
        Check(capture.Snapshot().Events.Last() is { Kind: "lease", Bytes: 64 });
        using (var prefix = TraversalTrace.Begin(1))
        {
            Check(RangeRunner.Run(plan, binding, data, new(2)).Take(1).Single() == expected[0]);
            Check(prefix.Snapshot() is { Truncated: true, Events.Length: 1 });
        }
        Console.WriteLine("PASS range binding, ordered output, serial fallback, stop and index lifetime");
    }
}
