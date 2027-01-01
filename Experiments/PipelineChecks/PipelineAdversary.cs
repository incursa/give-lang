// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using Monad.Computation;
using Monad.Library;
using Monad.MapExecution;
using Monad.Runtime;

/// <summary>Source-free checks shared by the wire reader, record cursor and both execution paths.</summary>
internal static class PipelineAdversary
{
    private static T Expect<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T error) { return error; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}");
    }

    private static void Check(bool ok, string claim)
    {
        if (!ok) throw new InvalidOperationException(claim);
    }

    public static void Test()
    {
        // Keep nonzero x, then map x < 0 ? -x : x + 1 using wrapping i32.
        Activity arg = new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0);
        var filter = MapPlan.Create(Plan.Create([arg], 1));
        var map = MapPlan.Create(Plan.Create([
            arg, new(2, Form.Constant, "Const", "int", [], [], [], Literal: 0),
            new(3, Form.Apply, "Less", "int", [1, 2], [], []),
            new(4, Form.Apply, "Sub", "int", [2, 1], [3], []),
            new(5, Form.Constant, "Const", "int", [], [-3], [], Literal: 1),
            new(6, Form.Apply, "Add", "int", [1, 5], [-3], []),
            new(7, Form.Select, "Select", "int", [3, 4, 6], [], [])
        ], 7));
        var range = new RangePlan("Test.Block", "Test.Byte", 1);
        string wire = new PipelinePlan(range, "Test.Decode", filter, map, "sum", 1).Write();
        PipelinePlan Parse(string json) => PipelinePlan.Read(Encoding.UTF8.GetBytes(json));
        Expect<InvalidDataException>(() => Parse(wire.Replace("Test.Byte", "Test.Block")));
        Expect<InvalidDataException>(() => Parse(wire.Insert(wire.IndexOf('{') + 1, "\"bins\":1,")));
        var omitted = JsonNode.Parse(wire)!;
        var step = omitted["map"]!["item"]!["exports"]![0]!["plan"]!["steps"]![1]!;
        Check(step["activity"]!.AsObject().Remove("effect"), "Missing wire fixture effect");
        Expect<InvalidDataException>(() => Parse(omitted.ToJsonString()));

        var plan = Parse(wire);
        int[] values = [0, int.MinValue, -1, 1, int.MaxValue, int.MaxValue, int.MaxValue];
        byte[] input = [0, 1, 2, 3, 4, 5, 6];
        var source = new RecordSource(range.Reset, range.Cut, 1, plan.Decode.Name,
            (s, _) => Math.Min(3, s.Length), (_, _) => 1, s => values[s[0]]);
        var emitted = Assembly.Load(Cil.EmitPipeline(plan)).GetType("Monad.Generated.RecordPipeline")!
            .GetMethod("Run")!.CreateDelegate<Func<byte[], RecordSource, RangeOptions, CancellationToken, long[]>>();
        long[] Interpret(byte[] bytes, RecordSource provider, RangeOptions options, CancellationToken token) =>
            PipelineRunner.Run(plan, bytes, provider, options, token);

        // Four results wrap to int.MinValue, the other retained records contribute 1 and 2.
        const long expected = 4L * int.MinValue + 3;
        foreach (var run in new[] { emitted, Interpret })
        {
            foreach (int budget in new[] { 0, 16, 64 })
                Check(run(input, source, new(2, budget), default) is [expected], "Signed reduction");

            int calls = 0;
            var counted = source with { NextRegion = (_, _) => ++calls, NextRecord = (_, _) => ++calls };
            Expect<InvalidDataException>(() => run(input, counted with { NextRegion = null! }, new(1), default));
            Expect<InvalidDataException>(() => run(input, counted with { NextRecord = null! }, new(1), default));
            Check(calls == 0, "Boundary invoked before binding preflight");

            // Cancel while building an index, before the first decoder invocation.
            using var stop = new CancellationTokenSource();
            using var trace = TraversalTrace.Begin();
            var cancel = source with { NextRecord = (_, _) => { stop.Cancel(); return 1; }, Decode = _ => ++calls };
            var canceled = Expect<OperationCanceledException>(() => run(input, cancel, new(1, 64), stop.Token));
            Check(canceled.CancellationToken == stop.Token && calls == 0, "Cancellation crossed a record boundary");
            Check(trace.Snapshot().Events.Single(e => e.Kind == "lease").Count == 3, "Abandoned batch");
        }

        // A failed cursor must release its current batch even before the owner unwinds.
        using var audit = TraversalTrace.Begin();
        var fault = new InvalidDataException("invalid data");
        var bad = source with { Decode = s => s[0] == 2 ? throw fault : s[0] };
        using var cursor = bad.Open(input, new(1, 64), default, range.Reset, range.Cut, 1, plan.Decode.Name);
        Check(cursor.Read(out int a) && a == 0 && cursor.Read(out int b) && b == 1, "Cursor prefix");
        var failure = Expect<InvalidDataException>(() => cursor.Read(out _));
        Check(failure.InnerException == fault && failure.Message.Contains("byte 2"), "Decoder fault location");
        Check(audit.Snapshot().Events.Count(e => e.Kind == "lease") == 1, "Fault retained index");
        Expect<ObjectDisposedException>(() => cursor.Read(out _));
        cursor.Dispose();
        Check(audit.Snapshot().Events.Count(e => e.Kind == "lease") == 1, "Repeated index release");
        Console.WriteLine("PASS adversarial pipeline wire, signed arithmetic, preflight, cancellation and disposal");
    }
}
