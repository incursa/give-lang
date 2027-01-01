// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Text;
using Give.Bcl;
using Monad.Computation;
using Monad.Library;
using Monad.MapExecution;
using Monad.Runtime;

internal static class CollectionAdversary
{
    private static readonly Activity Argument = new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0);
    private static MapPlan Rule(string op, int rhs, bool asCondition = false)
    {
        Activity literal = new(2, Form.Constant, "Const", "int", [], [], [], Literal: rhs);
        Activity expression = new(3, Form.Apply, op, "int", [1, 2], [], []);
        return MapPlan.Create(asCondition ? Plan.Create([Argument, literal, expression,
            new(4, Form.Constant, "Const", "int", [], [3], [], Literal: 0),
            new(5, Form.Constant, "Const", "int", [], [-3], [], Literal: 1),
            new(6, Form.Select, "Select", "int", [3, 4, 5], [], [])], 6)
            : Plan.Create([Argument, literal, expression], 3));
    }

    private static void Fails<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private static void Check(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Unexpected collection result.");
    }

    private static void Arithmetic()
    {
        var source = new RecordSource("Lines.NextBlock", "Lines.NextLine", 1, "Numbers.Int32",
            Records.NextBlock, Records.NextLine, Records.Int32);
        var range = new RangePlan("Lines.NextBlock", "Lines.NextLine", 1);
        var wrap = PipelinePlan.Explicit(range, source.Decoder, [new("map", Rule("Div", -1))], null, "sum", 1);
        var wrapped = Assembly.Load(Cil.EmitPipeline(wrap)).GetType("Monad.Generated.RecordPipeline")!
            .GetMethod("Run")!.CreateDelegate<Func<byte[], RecordSource, RangeOptions, CancellationToken, long[]>>();
        Check(wrapped("-2147483648"u8.ToArray(), source, new(1), default) is [int.MinValue]);
        foreach (var (op, rhs, input) in new[] {
            ("Add", 1, int.MaxValue), ("Sub", 1, int.MinValue), ("Mul", 2, 1073741824),
            ("Div", -1, int.MinValue), ("Sub", -1, int.MaxValue) })
        {
            var plan = new PipelinePlan(range, source.Decoder,
                [new("map", Rule(op, rhs, asCondition: op == "Sub"), true)], null, "sum", 1);
            string wire = plan.Write();
            Check(PipelinePlan.Read(Encoding.UTF8.GetBytes(wire)).Write() == wire);
            Fails<InvalidDataException>(() => PipelinePlan.Read(Encoding.UTF8.GetBytes(
                wire.Replace("checked-i32", "signed"))));
            var emitted = Assembly.Load(Cil.EmitPipeline(plan)).GetType("Monad.Generated.RecordPipeline")!
                .GetMethod("Run")!.CreateDelegate<Func<byte[], RecordSource, RangeOptions, CancellationToken, long[]>>();
            byte[] bytes = Encoding.ASCII.GetBytes(FormattableString.Invariant($"0\n{input}\n"));
            Fails<OverflowException>(() => emitted(bytes, source, new(1), default));
            Fails<OverflowException>(() => PipelineRunner.Run(plan, bytes, source, new(1)));
            using var stream = new MemoryStream(bytes);
            Fails<OverflowException>(() => PipelineRunner.RunLines(plan, stream, source, 2));
            Check(emitted("0"u8.ToArray(), source, new(1), default).Length == 1);
        }
    }

    private static void Slices()
    {
        var plan = new SegmentPlan(2, Rule("Less", 32),
            [new("map", Rule("Mul", -2), true), new("filter", Rule("Add", 0))], 2);
        string json = plan.Write();
        Check(SegmentPlan.Read(Encoding.UTF8.GetBytes(json)).Write() == json);
        foreach (string key in new[] { "borrowed-call", "reject-demanded", "countWhere",
                     "Give.Segments.Fixed.v1", "indexed", "checked-i32" })
            Fails<InvalidDataException>(() => SegmentPlan.Read(Encoding.UTF8.GetBytes(json.Replace(key, "invalid"))));
        Fails<InvalidDataException>(() => new SegmentPlan(1, MapPlan.Unary("A.Effect", "int", "int"), [], null));
        var emitted = Assembly.Load(Cil.EmitSegments(plan)).GetType("Monad.Generated.SegmentPipeline")!
            .GetMethod("Run")!.CreateDelegate<Func<SegmentSource, CancellationToken, long[][]>>();
        foreach (var run in new Func<SegmentSource, CancellationToken, long[][]>[] {
            emitted, (source, token) => SegmentRunner.Run(plan, source, token) })
        {
            using var stream = new MemoryStream([32,255, 31,33, 0,1, 5]);
            SegmentSource binding = new(Segments.Contract, (width, visit, token) =>
                Segments.Visit(stream, width, visit, token));
            Fails<InvalidDataException>(() => run(binding with { Contract = "Give.Segments.Fixed.v2" }, default));
            Fails<OperationCanceledException>(() => run(binding, new(true)));
            Check(stream.Position == 0);
            Check(run(binding, default) is [[1, -2], [2, -4]] && stream.Position == 6);
            Fails<InvalidDataException>(() => run(binding, default));
            Fails<InvalidDataException>(() => run(new(Segments.Contract, (_, visit, _) => visit([0,0], 1)), default));
            Fails<InvalidDataException>(() => run(new(Segments.Contract, (_, visit, _) => visit([0], 0)), default));
            Fails<InvalidDataException>(() => run(new(Segments.Contract, (_, visit, _) =>
            {
                for (int i = 0; i < 3; i++) visit([1,1], i);
            }), default));
        }
    }

    public static void Test()
    {
        Arithmetic();
        Slices();
        Console.WriteLine("PASS checked arithmetic, ordered segment demand, binding and deployment parity");
    }
}
