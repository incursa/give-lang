// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text;
using Monad.Computation;
using Monad.MapExecution;

// No Give frontend. This is also the reference model for the compiler's loops.
internal static class IterationModel
{
    private static Activity Arg(int id, string type = "int") =>
        new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);
    private static Activity Int(int id, int n) => new(id, Form.Constant, "Const", "int", [], [], [], Literal: n);
    private static Activity Op(int id, string name, string type, params ImmutableArray<int> inputs) =>
        new(id, Form.Apply, name, type, inputs, [], []);
    private static Plan Body(params ImmutableArray<Activity> steps) => Plan.Create(steps, steps.Length);

    private static void Check(bool ok, string why)
    {
        if (!ok) throw new Exception("Iteration: " + why);
    }

    private static void Fails<T>(Action action, string why) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception("Iteration expected " + typeof(T).Name + " for " + why);
    }

    private static ScalarPlan Program(Plan body, Plan step)
    {
        var model = new ScalarPlan(body, [new("Advance", step)]);
        string json = model.Write();
        var restored = ScalarPlan.Read(Encoding.UTF8.GetBytes(json));
        Check(restored.Write() == json && restored.Version == ScalarPlan.IterationSchema, "unstable schema");
        Fails<InvalidDataException>(() => ScalarPlan.Read(Encoding.UTF8.GetBytes(
            json.Replace(ScalarPlan.IterationSchema, ScalarPlan.FormatSchema))), "downgraded loop");
        return restored;
    }

    private static Plan Step(int stopAt, bool capture = false) =>
        Body(Arg(1), Arg(2), capture ? Arg(3) : Int(3, 5), Int(4, stopAt),
            Op(5, "Same", "bool", 2, 4), Op(6, "Flag", "int", 5),
            Op(7, "Add", "int", 1, 3) with { Guards = [-6] },
            new(8, Form.Select, "Select", "int", [6, 1, 7], [], []),
            Op(9, "IterationResult", "iteration.int", 5, 8));

    private static ScalarPlan Count(int seed = 0, int stopAt = -1) =>
        Program(Body(Arg(1), Int(2, seed), Op(3, "Iterate.Advance", "int", 1, 2)), Step(stopAt));

    public static void Run()
    {
        var count = Count();
        var overflow = Count(int.MaxValue - 5 * 65536);
        var early = Count(stopAt: 0);
        var capture = Program(Body(Arg(1), Int(2, 0), Int(3, 5), Op(4, "Div", "int", 3, 1),
            Op(5, "Iterate.Advance", "int", 1, 2, 4)), Step(-1, capture: true));
        var bytes = Program(Body(Arg(1, "bytes"), Int(2, 0), Op(3, "IterateBytes.Advance", "int", 1, 2)), Step(255));
        Check(!overflow.Proof.Proven(overflow.Functions["Advance"], 7), "borrowed a fold bound");

        foreach (bool guided in new[] { false, true })
        {
            int Execute(ScalarPlan program, object input, IterationOptions? options = null, CancellationToken token = default) =>
                (int)(guided ? ScalarRunner.Run(program, input, token, options)
                             : ScalarRunner.RunChecked(program, input, token, options));
            foreach (int bound in new[] { int.MinValue, -1, 0, 1, 100, 65536, 65537, 1_000_000 })
                Check(Execute(count, bound) == 5 * Math.Max(0, bound), $"bound {bound}");
            Check(Execute(overflow, 65536) == int.MaxValue, "last safe sum");
            Fails<OverflowException>(() => Execute(overflow, 65537), "overflow after proof budget");
            Check(Execute(early, int.MaxValue, new(1)) == 0, "source length charged up front");
            Check(Execute(capture, 0, new(0)) == 0 && Execute(capture, 2) == 4, "capture");
            Check(ScalarRunner.Trace(capture, 2).Events.Count(e => e.Operation == "Div") == 1, "shared capture");
            var input = new byte[65537];
            foreach (int stop in new[] { 1, 65536, 65537, 0 })
            {
                if (stop > 0) input[stop - 1] = 255;
                int expected = stop > 0 ? stop : input.Length;
                var events = new List<IterationEvent>();
                Check(Execute(bytes, input, new(expected, events.Add)) == 5 * (stop > 0 ? stop - 1 : input.Length),
                    "early exit result");
                Check(events.Count == expected + 2 && events[0] == new IterationEvent("Advance", IterationPhase.Open, 0, input.Length)
                    && events[^1] == new IterationEvent("Advance", IterationPhase.Close, expected, input.Length), "dormant suffix");
                if (stop > 0) input[stop - 1] = 0;
            }
            var trace = new List<IterationEvent>();
            Fails<IterationLimitException>(() => Execute(bytes, input, new(65536, trace.Add)), "quota");
            Check(trace.Count == 65538 && trace[^1] is { Phase: IterationPhase.Close, Visits: 65536 }, "quota release");
            trace.Clear();
            using var cancel = new CancellationTokenSource();
            Fails<OperationCanceledException>(() => Execute(count, 99, new(null, e =>
            {
                trace.Add(e);
                if (e.Visits == 2) cancel.Cancel();
            }), cancel.Token), "visit cancellation");
            Check(trace.Count == 4 && trace[^1] is { Phase: IterationPhase.Close, Visits: 2 }, "cancellation release");
            trace.Clear();
            Fails<OverflowException>(() => Execute(Count(int.MaxValue), 2, new(null, trace.Add)), "state fault");
            Check(trace.Count == 3 && trace[^1].Phase == IterationPhase.Close, "fault release");
        }
        var invocation = Op(3, "Iterate.Advance", "int", 1, 2);
        Fails<InvalidDataException>(() => Program(Body(Arg(1), Int(2, 0), invocation, Int(4, 7)),
            Step(0, capture: true)), "dormant wrong closure arity");
        Fails<InvalidDataException>(() => Program(Body(Arg(1), Int(2, 0), invocation), Body(Arg(1), Arg(2))), "missing result tag");
        Fails<InvalidDataException>(() => Program(Body(Arg(1), Int(2, 0), invocation),
            Body(Arg(1), Arg(2), Op(3, "IterationResult", "iteration.int", 1, 2))), "non-Boolean stop");
        Fails<InvalidDataException>(() => new ScalarPlan(Step(5)), "published private result");
        Fails<InvalidDataException>(() => Program(Body(Arg(1), Int(2, 0), invocation with { Name = "Fold.Advance" }),
            Step(0)), "loop as a fold");
        Console.WriteLine("PASS direct model loops through 1,000,000, stop, overflow at 65,537, quota, cancellation, release and wire rejection");
    }
}
