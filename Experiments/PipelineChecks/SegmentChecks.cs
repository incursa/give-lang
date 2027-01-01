// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Text;
using Give.Bcl;
using Monad.Compiler;
using Monad.Computation;
using Monad.Library;
using Monad.MapExecution;
using Monad.Runtime;

internal static class SegmentChecks
{
    private delegate int Publish(SegmentSource source, CancellationToken token, Action<long, long> sink);
    private delegate long[][] Collect(SegmentSource source, CancellationToken token);

    private static void Assert(bool ok)
    {
        if (!ok) throw new InvalidOperationException("Segment publication mismatch.");
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T)}");
    }

    private static IEnumerable<(Publish, Collect)> Engines(SegmentPlan plan)
    {
        string text = plan.Write();
        var copy = SegmentPlan.Read(Encoding.UTF8.GetBytes(text));
        Assert(text == copy.Write());
        yield return ((source, token, sink) => SegmentRunner.Visit(copy, source, sink, token),
            (source, token) => SegmentRunner.Run(copy, source, token));
        var type = Assembly.Load(Cil.EmitSegments(copy)).GetType("Monad.Generated.SegmentPipeline")!;
        yield return (type.GetMethod("Visit")!.CreateDelegate<Publish>(), type.GetMethod("Run")!.CreateDelegate<Collect>());
    }

    public static void Test()
    {
        static SegmentSource Bind(byte[] bytes) => new(Packets.Contract,
            (width, consume, token) => Packets.Visit(bytes, width, consume, token));
        byte[] input = [3,0,0,0,9,1,2, 3,0,0,0,9,3,4, 1];
        var prefix = Bind(input);
        var all = Bind(input[..^1]);
        var identity = new Activity(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0);
        var add = MapPlan.Create(Plan.Create([identity,
            new(2, Form.Constant, "Const", "int", [], [], [], Literal: int.MaxValue),
            new(3, Form.Apply, "Add", "int", [1,2], [], [])], 3));
        foreach (var (visit, run) in Engines(new(Packets.Contract, 3, new(1, 2), "sumBytes", null, false, [], null)))
        {
            List<(long, long)> receipts = [];
            void Sink(long index, long value) => receipts.Add((index, value));
            Throws<InvalidDataException>(() => visit(prefix, default, Sink));
            Assert(receipts.SequenceEqual([(0L,3L), (1L,7L)]));
            Throws<InvalidDataException>(() => run(prefix, default));
            Assert(run(all, default) is [[0,3], [1,7]]);
            receipts.Clear();
            Throws<IOException>(() => visit(all, default, (i, v) =>
            {
                if (i == 1) throw new IOException();
                Sink(i, v);
            }));
            Assert(receipts.SequenceEqual([(0L,3L)]));
            using var stop = new CancellationTokenSource();
            receipts.Clear();
            Throws<OperationCanceledException>(() => visit(all, stop.Token, (i, v) =>
            {
                Sink(i, v);
                stop.Cancel();
            }));
            Assert(receipts.SequenceEqual([(0L,3L)]));
            Throws<InvalidDataException>(() => run(Bind([1,0,0,0,0]), default));
            Throws<InvalidDataException>(() => run(all with { Contract = Segments.Contract }, default));
        }
        foreach (var (visit, run) in Engines(new(Packets.Contract, 3, null, "lengths", null, false, [], 2)))
        {
            Assert(run(prefix, default) is [[0,3], [1,3]]);
            Assert(visit(Bind([0,0,0,0]), default, (i,v) => Assert(i == 0 && v == 0)) == 1);
        }
        foreach (bool check in new[] { true, false })
        foreach (var (_, run) in Engines(new(Packets.Contract, 3, null, "countWhere", add, check, [], 1)))
        {
            if (check) Throws<OverflowException>(() => run(prefix, default));
            else Assert(run(prefix, default) is [[0,3]]);
        }
        foreach (string modifier in new[] { "", "Wrapping" })
        foreach (string operation in new[] { "1<<n", "RotateLeft(1,n)" })
        {
            string source = $$"""
                indexed main(bytes b){
                    var p=Packets(b,3);
                    return Indexed({{modifier}}CountWhere(p,TestBit));
                }
                int TestBit(int n){return ({{operation}}) & 10;}
                """;
            var analysis = DataCompiler.AnalyzeGive(SyntaxTree.ParseText(source));
            var plan = analysis.Segments ?? throw new InvalidOperationException(string.Join(", ", analysis.Diagnostics));
            foreach (var (visit, run) in Engines(plan))
            {
                // 1 and 3 pass the predicate. An invalid count in packet two
                // must not publish that packet or erase the first receipt.
                Assert(run(all, default) is [[0,1], [1,1]]);
                var bad = Bind([2,0,0,0,1,3, 1,0,0,0,32]);
                List<(long, long)> receipts = [];
                Throws<ArgumentOutOfRangeException>(() => visit(bad, default, (i, v) => receipts.Add((i, v))));
                Assert(receipts.SequenceEqual([(0L,2L)]));
            }
        }
        Console.WriteLine("PASS interpreted and generated segment collection, prefix failures, cancellation and packet demand");
    }
}
