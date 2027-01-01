// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Monad.Computation;
using Monad.ModelLanguage;
using Monad.MapExecution;

// Direct construction and the arithmetic oracle have no frontend dependency.
// AutomaticPartitions uses the same cases against the compiler's cuts.
internal readonly record struct PartitionCase(int Increments, bool FinalAdd)
{
    public int Size => 5 + 2 * Increments + (FinalAdd ? 1 : 0);
    public static PartitionCase[] Cases => [new(125, false), new(125, true), new(126, false),
        new(126, true), new(510, false), new(2046, false)];

    public void Verify(Func<int, object> evaluate)
    {
        int last = FinalAdd ? (int.MaxValue - Increments) / 2 : int.MaxValue - Increments;
        foreach (int n in new[] { int.MinValue, -1, 0, 1, 7, last, last + 1, int.MaxValue })
        {
            int expected;
            try
            {
                int x = n > 0 ? checked(n + Increments) : n;
                expected = FinalAdd ? checked(x + n) : x;
            }
            catch (OverflowException)
            {
                try { evaluate(n); }
                catch (OverflowException) { continue; }
                throw new Exception($"Missing overflow at {Size} slots, input {n}.");
            }
            if (!evaluate(n).Equals(expected))
                throw new Exception($"Wrong result at {Size} slots, input {n}, expected {expected}.");
        }
    }
}

internal static class PartitionChecks
{
    private const string Root = "Counter.Run";
    private static Activity Arg(int id) => new(id, Form.Argument, "Parameter", "int", [], [], [], Literal: id - 1);
    private static Activity Op(int id, string name, params ImmutableArray<int> inputs) =>
        new(id, Form.Apply, name, "int", inputs, [], []);
    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception("Partition: " + detail);
    }
    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    private static int Add(List<Activity> body, int value, int count, ImmutableArray<int> guards)
    {
        for (int i = 0; i < count; ++i)
        {
            int one = body.Count + 1;
            body.Add(new(one, Form.Constant, "Const", "int", [], guards, [], Literal: 1));
            body.Add(Op(one + 1, "Add", value, one) with { Guards = guards });
            value = one + 1;
        }
        return value;
    }

    // The split form passes a failing second actual to every part. A helper
    // must demand its first argument only, even when the same body is reused.
    internal static EntryPackage Build(PartitionCase test, bool split, out int calls)
    {
        List<Activity> body = [Arg(1), new(2, Form.Constant, "Const", "int", [], [], [], Literal: 0),
            Op(3, "Greater", 1, 2) with { Type = "bool" }, Op(4, "Flag", 3)];
        int value = 1;
        calls = 0;
        var parts = new Dictionary<int, NamedPlan>();
        if (!split) value = Add(body, value, test.Increments, [4]);
        else
        {
            body.Add(Op(5, "Div", 1, 2));
            for (int left = test.Increments; left > 0;)
            {
                int count = Math.Min(left, (Plan.MaxActivities - 2) / 2);
                if (!parts.TryGetValue(count, out var part))
                {
                    List<Activity> steps = [Arg(1), Arg(2)];
                    int result = Add(steps, 1, count, []);
                    part = new("Counter.Add" + count, Plan.Create([.. steps], result));
                    parts.Add(count, part);
                }
                body.Add(Op(body.Count + 1, "call." + part.Name, value, 5) with { Guards = [4] });
                value = body.Count;
                left -= count;
                calls++;
            }
        }
        body.Add(new(body.Count + 1, Form.Select, "Select", "int", [4, value, 1], [], []));
        if (test.FinalAdd) body.Add(Op(body.Count + 1, "Add", body.Count, 1));
        if (!split) Check(body.Count == test.Size, "unexpected unsplit size");
        var plan = Plan.Create([.. body], body.Count);
        return new([new(Root, plan), .. parts.Values], [Root]);
    }

    private static EntryRunner Runner(EntryPackage package, int calls, int effort = 0) =>
        new(package.Link([Root], [])[Root], (_, _) => throw new Exception("Unexpected host"), null, effort, calls);

    private static void Edit(EntryPackage original, PartitionCase test, int calls)
    {
        var part = original.Definitions.First(d => d.Plan.Steps.Length == Plan.MaxActivities);
        var steps = original.Definitions.Where(d => d != part).ToImmutableArray();
        Reject<InvalidDataException>(() => new EntryPackage(steps, [Root], original));
        Reject<InvalidDataException>(() => new EntryPackage(steps.Add(
            new(part.Name, Plan.Create([Arg(1)], 1))), [Root], original));

        // Changing only a success prerequisite in a private body must reach
        // the caller, without changing an already linked invocation.
        var old = Runner(original, calls);
        var slots = part.Plan.Steps.Select(s => s.Activity).ToArray();
        slots[^1] = slots[^1] with { After = [2] };
        var strict = new NamedPlan(part.Name, Plan.Create([.. slots], slots.Length));
        var edited = new EntryPackage(steps.Add(strict), [Root], original);
        foreach (var package in new[] { edited, EntryPackage.Read(edited.Write()) })
        {
            Check(package.Analyze(Root).Slots.Contains(5), "lost prerequisite demand");
            var runner = Runner(package, calls);
            Check(runner.Run([0]) is 0 && runner.RunChecked([-1]) is -1, "forced inactive prerequisite");
            Reject<DivideByZeroException>(() => runner.Run([1]));
            Reject<DivideByZeroException>(() => runner.RunChecked([1]));
        }
        Check(!original.Analyze(Root).Slots.Contains(5), "original demand changed");
        test.Verify(n => old.Run([n]));
    }

    private static void Oversized(EntryPackage flat)
    {
        // A dormant occurrence beyond the old boundary is still verified.
        var wire = JsonNode.Parse(PlanDocument.Write(flat.Definitions))!;
        var steps = wire["exports"]![0]!["plan"]!["steps"]!.AsArray();
        var extra = steps[^1]!.DeepClone();
        extra["activity"]!["id"] = steps.Count + 1;
        steps.Add(extra);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(wire);
        Check(PlanDocument.Read(bytes).Single().Plan.Steps.Length == 257, "wide document");
        Check(PlanDocument.ReadGeneric(bytes).Single().Plan.Steps.Length == 257, "wide generic document");
        extra["activity"]!["inputs"]![0] = steps.Count;
        bytes = JsonSerializer.SerializeToUtf8Bytes(wire);
        Reject<InvalidDataException>(() => PlanDocument.Read(bytes));
        Reject<InvalidDataException>(() => PlanDocument.ReadGeneric(bytes));
    }

    public static void Run()
    {
        foreach (var test in PartitionCase.Cases)
        {
            if (test.Size <= Plan.MaxActivities)
            {
                var package = EntryPackage.Read(Build(test, false, out _).Write());
                if (test.Size == Plan.MaxActivities) Oversized(package);
                var flat = Runner(package, 0);
                test.Verify(n => flat.Run([n]));
                test.Verify(n => flat.RunChecked([n]));
            }
            else
            {
                var wide = Build(test, false, out _);
                var model = new CheckedModel(wide);
                Check(ModelText.Read(ModelText.Write(model)).Package.Write().SequenceEqual(wide.Write()), "wide text");
                Check(CompactModel.Read(CompactModel.Write(model)).Package.Write().SequenceEqual(wide.Write()), "wide compact");
                var standalone = System.Text.Encoding.UTF8.GetBytes(PlanDocument.Write(wide.Definitions));
                Check(PlanDocument.Read(standalone).Single().Plan.Steps.Length == test.Size, "wide standalone");
                Reject<InvalidDataException>(() => new ScalarPlan(wide.Definitions.Single().Plan));
                Reject<InvalidDataException>(() => MapPlan.Create(wide.Definitions.Single().Plan));
                var bytes = wide.Write();
                var loaded = EntryPackage.Read(bytes);
                Check(loaded.Write().SequenceEqual(bytes), "wide entry changed on reload");
                var flat = Runner(loaded, 0);
                test.Verify(n => flat.Run([n]));
                test.Verify(n => flat.RunChecked([n]));
                var wire = JsonNode.Parse(bytes)!;
                var steps = wire["bodies"]![0]!["exports"]![0]!["plan"]!["steps"]!.AsArray();
                steps[^1]!["activity"]!["inputs"]![0] = steps.Count;
                Reject<InvalidDataException>(() => EntryPackage.Read(JsonSerializer.SerializeToUtf8Bytes(wire)));
            }

            var encoded = new TransformPlan(Build(test, true, out int calls)).Write();
            var restored = TransformPlan.Read(encoded);
            var summary = restored.Package.Analyze(Root);
            Check(encoded.SequenceEqual(restored.Write()) && !summary.Slots.Contains(5) &&
                summary.Dependencies.All(d => d.RequiredArguments is [0]), "changed helper demand");
            foreach (int effort in new[] { 0, 65536 })
            {
                var runner = Runner(restored.Package, calls, effort);
                Reject<OperationCanceledException>(() => runner.Run([1], new(true)));
                Reject<OperationCanceledException>(() => runner.RunChecked([1], new(true)));
                test.Verify(n => runner.Run([n]));
                test.Verify(n => runner.RunChecked([n]));
            }
            var limited = Runner(restored.Package, calls - 1);
            Reject<EntryCallLimitException>(() => limited.Run([1]));
            Reject<EntryCallLimitException>(() => limited.RunChecked([1]));
            var skipped = Runner(restored.Package, 0);
            Check(skipped.Run([0]) is 0 && skipped.RunChecked([0]) is 0, "charged a skipped part");
            if (test.Size == 1025) Edit(restored.Package, test, calls);
        }
        Console.WriteLine("PASS independent partitions at 255, 256, 257, 258, 1025 and 4097 slots, edits, quotas and faults");
    }
}
