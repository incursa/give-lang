// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using Monad.Computation;
using Monad.Compiler;
using Monad.Computation.Frozen;
using Monad.MapExecution;

internal static class IterationCaptureReuseChecks
{
    private const string Route = "Reuse.Run", Step = "Reuse.Step";
    private static Activity Arg(int id, string type) =>
        new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);
    private static Activity Num(int id, int value) =>
        new(id, Form.Constant, "Const", "int", [], [], [], Literal: value);
    private static Activity Op(int id, string name, string type, params int[] inputs) =>
        new(id, Form.Apply, name, type, [.. inputs], [], []);

    private static EntryRunner Runner(string source, string item)
    {
        var root = Plan.Create([Arg(1, source), Arg(2, "int"), Num(3, 0),
            Op(4, (source == "text" ? "IterateText." : "IterateBytes.") + Step, "int", 1, 3, 2)], 4);
        var step = Plan.Create([Arg(1, "int"), Arg(2, item), Arg(3, "int"),
            Num(4, -1), Op(5, "Same", "bool", 1, 4),
            Op(6, "Add", "int", 1, 3), Op(7, "IterationResult", "iteration.int", 5, 6)], 7);
        var package = EntryPackage.Read(new EntryPackage([new(Route, root), new(Step, step)], [Route]).Write());
        return new(package.Link([Route], [])[Route], (_, _) => throw new Exception("Unexpected host"));
    }

    private static bool Reuses(EntryRunner runner)
    {
        var prepared = typeof(EntryRunner).GetField("prepared", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(runner)!;
        var body = prepared.GetType().GetProperty("Value")!.GetValue(prepared)!;
        var code = (Array)body.GetType().GetProperty("Code")!.GetValue(body)!;
        var instruction = code.GetValue(4)!;
        return (bool)instruction.GetType().GetField("Reuse")!.GetValue(instruction)!;
    }

    private static bool HasReusableLoop(EntryRunner runner)
    {
        var prepared = typeof(EntryRunner).GetField("prepared", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(runner)!;
        var root = prepared.GetType().GetProperty("Value")!.GetValue(prepared)!;
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var queue = new Queue<object>();
        queue.Enqueue(root);
        while (queue.TryDequeue(out var body))
        {
            if (!seen.Add(body)) continue;
            foreach (var instruction in (Array)body.GetType().GetProperty("Code")!.GetValue(body)!)
            {
                if (instruction == null) continue;
                var kind = instruction.GetType().GetField("Kind")!.GetValue(instruction)!.ToString();
                if (kind == "Iterate" && (bool)instruction.GetType().GetField("Reuse")!.GetValue(instruction)!)
                    return true;
                if (instruction.GetType().GetField("Callee")!.GetValue(instruction) is { } child)
                    queue.Enqueue(child);
            }
        }
        return false;
    }

    internal static int Test()
    {
        int checks = 0;
        foreach (var (source, item, value) in new (string, string, object)[]
            { ("bytes", "int", new byte[] { 1, 2, 3 }), ("text", "char", "abc") })
        {
            var runner = Runner(source, item);
            if (!Reuses(runner)) throw new Exception("Pure captured foreach did not reuse its private frame.");
            foreach (int size in new[] { 0, 1, 3, 3 })
            {
                object input = source == "bytes" ? ((byte[])value).Take(size).ToArray() : ((string)value)[..size];
                var args = new object[] { input, 2 };
                var events = new List<IterationEvent>();
                var reference = new List<IterationEvent>();
                var actual = runner.Run(args, default, new(null, events.Add));
                var expected = runner.RunChecked(args, default, new(null, reference.Add));
                if ((int)actual != size * 2 || !Equals(actual, expected) || !events.SequenceEqual(reference))
                    throw new Exception("Captured foreach changed value or visit observations.");
                checks++;
            }
            var first = new ApplicationLog();
            var second = new ApplicationLog();
            runner.RunObserved([value, 2], first);
            runner.RunObserved([value, 2], second);
            if (!first.Events.SequenceEqual(second.Events))
                throw new Exception("Captured foreach recording changed across requests.");
            checks++;
            int reentered = 0;
            int concurrent = (int)runner.Run([value, 2], default, new(null, e =>
            {
                if (e is { Phase: IterationPhase.Visit, Visits: 1 } && reentered++ == 0 &&
                    (int)runner.Run([source == "bytes" ? new byte[] { 9 } : "z", 5]) != 5)
                    throw new Exception("Reentrant foreach changed a separate invocation.");
            }));
            if (concurrent != 6 || reentered == 0)
                throw new Exception("Reentrant foreach changed outer invocation.");
            checks++;
            using var cancel = new CancellationTokenSource();
            try
            {
                runner.Run([value, 2], cancel.Token, new(null, e =>
                {
                    if (e is { Phase: IterationPhase.Visit, Visits: 2 }) cancel.Cancel();
                }));
                throw new Exception("Expected cancellation.");
            }
            catch (OperationCanceledException) { checks++; }
        }
        var program = new SourceText("""
            namespace Capture;
            private record Limit { int cap; }
            private int CountSelected<T>(T[] xs,int cap) {
                var n=0;
                foreach(T x in xs) { if(cap>0) { n=n+1; } }
                return n;
            }
            public int Run(int n) {
                var limit=Limit(n);
                return CountSelected<int>(Append(Append(int[](),3),4),limit.cap);
            }
            """, "Capture.gv");
        var compiled = EntryPackage.Read(new GivePackage([program], entries: ["Capture.Run"]).Model.Write());
        var captured = new EntryRunner(compiled.Link(["Capture.Run"], [])["Capture.Run"],
            (_, _) => throw new Exception("Unexpected host"));
        // An unused owned backing capture cannot retain a step frame.
        if (!HasReusableLoop(captured))
            throw new Exception("Unused owned backing missed scoped frame reuse.");
        foreach (int cap in new[] { 0, 1, 1 })
        {
            object[] args = [cap];
            if ((int)captured.Run(args) != (cap == 0 ? 0 : 2) ||
                !Equals(captured.Run(args), captured.RunChecked(args)))
                throw new Exception("Guarded generic record capture changed selected visits.");
            checks++;
        }
        var selected = new SourceText("""
            namespace Capture;
            private record Limit { int cap; }
            private T Last<T>(T[] xs,T seed,int take) {
                var r=seed;
                foreach(T x in xs) { if(take) { r=x; } }
                return r;
            }
            public int Run(int n) {
                var limit=Limit(n);
                return Last<int>(Append(Append(int[](),3),4),0,limit.cap);
            }
            """, "Selected.gv");
        var selectedModel = EntryPackage.Read(new GivePackage([selected], entries: ["Capture.Run"]).Model.Write());
        var selectedRunner = new EntryRunner(selectedModel.Link(["Capture.Run"], [])["Capture.Run"],
            (_, _) => throw new Exception("Unexpected host"));
        if (!HasReusableLoop(selectedRunner))
            throw new Exception("Demanded item ColumnGet missed scoped frame reuse.");
        foreach (int take in new[] { 0, 1, 1 })
        {
            object[] args = [take];
            int expected = take == 0 ? 0 : 4;
            if ((int)selectedRunner.Run(args) != expected ||
                !Equals(selectedRunner.Run(args), selectedRunner.RunChecked(args)))
                throw new Exception("Guarded generic ColumnGet changed selected value.");
            checks++;
        }

        foreach (int take in new[] { 0, 1 })
        {
            var first = new ApplicationLog();
            var second = new ApplicationLog();
            if ((int)selectedRunner.RunObserved([take], first) != (take == 0 ? 0 : 4) ||
                (int)selectedRunner.RunObserved([take], second) != (take == 0 ? 0 : 4) ||
                !first.Events.SequenceEqual(second.Events) ||
                first.Events.Count(e => e is { Operation: "ColumnGet.int", Phase: "settled" }) != (take == 0 ? 0 : 2))
                throw new Exception("Recorded ColumnGet admission or settlement changed.");
            checks++;
        }

        EntryRunner Column(bool countInstead = false, int index = 2)
        {
            var root = Plan.Create([Arg(1, "int"), Arg(2, "bytes"), Num(3, 7),
                Op(4, "Iterate." + Step, "int", 1, 3, 2)], 4);
            var body = Plan.Create([Arg(1, "int"), Arg(2, "int"), Arg(3, "bytes"),
                Op(4, "Copy", "bytes", 3),
                countInstead ? Op(5, "ColumnCount.int", "int", 4) : Op(5, "ColumnGet.int", "int", 4, index),
                Num(6, 0), Op(7, "Same", "bool", 1, 6),
                Op(8, "IterationResult", "iteration.int", 7, 5)], 8);
            var model = EntryPackage.Read(new EntryPackage([new(Route, root), new(Step, body)], [Route]).Write());
            return new(model.Link([Route], [])[Route], (_, _) => throw new Exception("Unexpected host"));
        }
        var column = Column();
        if (!Reuses(column) || Reuses(Column(countInstead: true)) || Reuses(Column(index: 1)))
            throw new Exception("ColumnGet gate admitted a different byte operation.");
        byte[] malformed = [0, 1];
        if ((int)column.Run([0, malformed]) != 7 || (int)column.RunChecked([0, malformed]) != 7)
            throw new Exception("Zero visits forced malformed dormant capture.");
        checks++;
        foreach (bool prepared in new[] { false, true })
        {
            try
            {
                if (prepared) column.Run([1, malformed]);
                else column.RunChecked([1, malformed]);
                throw new Exception("Demanded malformed column did not fail.");
            }
            catch (InvalidDataException) { checks++; }
        }
        byte[] valid = OwnedColumn.Append("int", OwnedColumn.Empty("int"), 42);
        if ((int)column.Run([1, valid]) != 42 || (int)column.RunChecked([1, valid]) != 42)
            throw new Exception("Reused ColumnGet changed a valid decoded cell.");
        checks++;
        return checks;
    }
}
