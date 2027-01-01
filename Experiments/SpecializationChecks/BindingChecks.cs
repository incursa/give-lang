// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using Fields = System.Collections.Generic.Dictionary<string, object>;

internal static class BindingChecks
{
    public static void Run()
    {
        Dependencies();
        Selection();
        Ordering();
        Recovery();
        Boundaries();
        EditorPair();
        Providers();
        Console.WriteLine("PASS checked bindings, changing dependencies, ordering, recovery and independent reads");
    }

    private static ScalarPlan Compile(string code)
    {
        var model = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(
            "namespace Test;\n" + code, "Test.gv")));
        return model.Scalar ?? throw new Exception(string.Join(", ", model.Diagnostics));
    }

    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception("Scalar binding: " + reason);
    }

    private static void Reject<T>(Action run) where T : Exception
    {
        try { run(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}");
    }

    private static object Outcome(Func<object> run)
    {
        try { return run(); }
        catch (Exception e) when (ScalarRunner.Classify(e) is { } kind) { return kind; }
    }

    private static void Compare(ScalarPlan plan, ScalarBinding binding, Fields fixedFields, Fields request, object expected)
    {
        var all = new Fields(fixedFields);
        foreach (var pair in request) all.Add(pair.Key, pair.Value);
        var input = new PublishedRecord(plan.InputLayout!.Name, all);
        var ordinary = Outcome(() => ScalarRunner.RunChecked(plan, input));
        var actual = Outcome(() => binding.RunChecked(request));
        Check(ordinary.Equals(expected) && actual.Equals(expected), $"expected {expected}, got {ordinary} and {actual}");
    }

    private static ScalarWork Work(ScalarBinding binding, string op) =>
        binding.Inspect().Single(row => row.Operation == op);

    private static void Dependencies()
    {
        var plan = Compile("""
            public record Tile { long width; long height; long extra; }
            public long main(Tile t) { return t.width * t.height + t.extra; }
            """);
        Fields dimensions = new() { ["width"] = 6L, ["height"] = 7L };
        var fixedSize = new ScalarBinding(plan, dimensions);
        var before = Work(fixedSize, "Mul");
        Check(before is { Eligible: true, Executions: 0, Reuses: 0 } &&
            before.ValueFields.SequenceEqual(["width", "height"]), "initial area");
        Compare(plan, fixedSize, dimensions, new() { ["extra"] = long.MaxValue }, ScalarFailure.Overflow);
        Compare(plan, fixedSize, dimensions, new() { ["extra"] = 1L }, 43L);
        Compare(plan, fixedSize, dimensions, new() { ["extra"] = -1L }, 41L);
        Check(Work(fixedSize, "Mul") is { Executions: 1, Reuses: 2 } && before.Executions == 0 &&
            Work(fixedSize, "Add") is { Eligible: false, Executions: 3, Reuses: 0 }, "late fault or inspection");

        // A trace is itself the next call on this binding. Reading the
        // history cannot run a new cold plan or dispatch a second call.
        Fields request = new() { ["extra"] = 2L };
        var warm = fixedSize.TraceChecked(request);
        var plain = ScalarRunner.TraceChecked(plan, new PublishedRecord("Tile",
            new Fields(dimensions) { ["extra"] = 2L }));
        // Record event equality includes an ImmutableArray of fields with
        // identity semantics. Compare the complete serialized histories.
        Check(!warm.Truncated && warm.Failure == null &&
            JsonSerializer.Serialize(warm) == JsonSerializer.Serialize(plain) &&
            Work(fixedSize, "Mul") is { Executions: 1, Reuses: 3 } &&
            Work(fixedSize, "Add") is { Executions: 4, Reuses: 0 }, "one warm traced call");
        Reject<InvalidDataException>(() => fixedSize.TraceChecked(dimensions));
        Check(Work(fixedSize, "Add").Executions == 4, "invalid trace changed counters");

        // The same slot is dynamic when height is no longer bound. Even
        // repeated equal inputs cannot make it a per-argument cache.
        Fields width = new() { ["width"] = 6L };
        var fixedWidth = new ScalarBinding(plan, width);
        foreach (long height in new long[] { 7, 7, 8, -1, 0, long.MaxValue })
            Compare(plan, fixedWidth, width, new() { ["height"] = height, ["extra"] = 1L },
                height == long.MaxValue ? ScalarFailure.Overflow : 6 * height + 1);
        Check(Work(fixedWidth, "Mul") is { Eligible: false, Executions: 6, Reuses: 0 }, "changed dependency");
    }

    private static void Selection()
    {
        var plan = Compile("""
            public record Meter { int reading; int scale; bool bypass; }
            public int main(Meter m) {
                var scaled = m.reading * m.scale;
                return (if (m.bypass) { m.reading } else { scaled }) + 1;
            }
            """);
        Fields meter = new() { ["reading"] = 5, ["scale"] = 3 };
        var binding = new ScalarBinding(plan, meter);
        foreach (bool bypass in new[] { true, false, true, false })
            Compare(plan, binding, meter, new() { ["bypass"] = bypass }, bypass ? 6 : 16);
        Check(Work(binding, "Mul") is { Executions: 1, Reuses: 1 } &&
            Work(binding, "Add") is { Eligible: false, Executions: 4 }, "selection changes the value");
    }

    private static void Ordering()
    {
        var plan = Compile("""
            public record Item { int value; int test; }
            public serial int main(Item x) {
                var prior = 1 / x.test;
                return x.value + 1;
            }
            """);
        Fields fixedFields = new() { ["value"] = 8 };
        var binding = new ScalarBinding(plan, fixedFields);
        Compare(plan, binding, fixedFields, new() { ["test"] = 1 }, 9);
        Compare(plan, binding, fixedFields, new() { ["test"] = 0 }, ScalarFailure.DivisionByZero);
        Compare(plan, binding, fixedFields, new() { ["test"] = 2 }, 9);
        Check(plan.Body.Steps.Any(s => !s.Activity.After.IsEmpty) &&
            Work(binding, "Div").Executions == 3 && Work(binding, "Add") is { Executions: 1, Reuses: 1 },
            "serial predecessor");
        fixedFields["value"] = int.MaxValue;
        var competing = new ScalarBinding(plan, fixedFields);
        Compare(plan, competing, fixedFields, new() { ["test"] = 0 }, ScalarFailure.DivisionByZero);
        Compare(plan, competing, fixedFields, new() { ["test"] = 1 }, ScalarFailure.Overflow);
        Check(Work(competing, "Add") is { Executions: 1, Reuses: 0 }, "first fault");

        var guarded = Compile("""
            public record Job { int amount; bool allowed; }
            public int main(Job j) requires (j.allowed) { return j.amount * 2; }
            """);
        Fields amount = new() { ["amount"] = 8 };
        var validated = new ScalarBinding(guarded, amount);
        Compare(guarded, validated, amount, new() { ["allowed"] = true }, 16);
        Compare(guarded, validated, amount, new() { ["allowed"] = false }, ScalarFailure.Contract);
        Compare(guarded, validated, amount, new() { ["allowed"] = true }, 16);
        Check(Work(validated, "Mul") is { Executions: 1, Reuses: 1 }, "entry contract");
    }

    private static void Recovery()
    {
        var fallback = Compile("""
            public record Ratio { int divisor; int offset; }
            public int main(Ratio r) { return Recover(42 / r.divisor, r.offset) + 1; }
            """);
        Fields zero = new() { ["divisor"] = 0 };
        var broken = new ScalarBinding(fallback, zero);
        foreach (int offset in new[] { 1, 7, -8 })
            Compare(fallback, broken, zero, new() { ["offset"] = offset }, offset + 1);
        Check(Work(broken, "Div") is { Eligible: true, Executions: 3, Reuses: 0 } &&
            !Work(broken, "Add").Eligible, "fault was cached");

        // The attempted value is constant, but an After edge can change
        // success into failure. Recovery turns that control edge into data.
        var plan = new ScalarPlan(Plan.Create([
            new(1, Form.Argument, "Parameter", "record.Input.test.int", [], [], [], Literal: 0),
            new(2, Form.Apply, "Field.0", "int", [1], [], []),
            new(3, Form.Constant, "Const", "int", [], [], [], Literal: 1),
            new(4, Form.Apply, "Div", "int", [3, 2], [], []),
            new(5, Form.Constant, "Const", "int", [], [], [4], Literal: 10),
            new(6, Form.Apply, "Recover", "int", [5, 3], [], []),
            new(7, Form.Apply, "Add", "int", [6, 3], [], [])
        ], 7));
        var binding = new ScalarBinding(plan, new Fields());
        foreach (int test in new[] { 2, 0, 3, 0 })
            Compare(plan, binding, new(), new() { ["test"] = test }, test == 0 ? 2 : 11);
        Check(Work(binding, "Add") is { Eligible: false, Executions: 4, Reuses: 0 },
            "recovered prerequisite is a data dependency");
    }

    private static void Boundaries()
    {
        var plan = Compile("""
            public record Pair { int x; int y; }
            public bool main(Pair p) { return p.x < p.y; }
            """);
        Reject<InvalidDataException>(() => new ScalarBinding(plan, new Fields { ["X"] = 1 }));
        Reject<InvalidDataException>(() => new ScalarBinding(plan, new Fields { ["x"] = 1L }));
        var binding = new ScalarBinding(plan, new Fields { ["x"] = 1, ["y"] = 2 });
        Reject<InvalidDataException>(() => binding.RunChecked(new Fields { ["x"] = 1 }));
        Check(Work(binding, "Less").Executions == 0, "invalid request began evaluation");
        for (int i = 0; i < 2; i++) Check(binding.RunChecked(new Fields()) is true, "Boolean result");
        Check(Work(binding, "Less") is { Executions: 1, Reuses: 1 }, "Boolean reuse");
        var open = new ScalarBinding(plan, new Fields());
        Reject<InvalidDataException>(() => open.RunChecked(new Fields { ["x"] = 0 }));
        Reject<InvalidDataException>(() => open.RunChecked(new Fields { ["x"] = 0, ["y"] = false }));
        Compare(plan, open, new(), new() { ["x"] = 4, ["y"] = 2 }, false);
        var bytes = Compile("public record Data { bytes input; } public int main(Data d){return ByteCount(d.input);}");
        Reject<NotSupportedException>(() => new ScalarBinding(bytes, new Fields()));
        var loop = Compile("""
            public record BatchSize { int n; }
            public int main(BatchSize c) {
                var sum = 0;
                for (var i = 0; i < c.n; i++) { sum = sum + i; }
                return sum;
            }
            """);
        Reject<NotSupportedException>(() => new ScalarBinding(loop, new Fields()));
    }

    private static void EditorPair()
    {
        var helper = new SourceText("namespace Measure; public int Twice(int n){ return n + n; }", "Scale.gv");
        var pin = GiveModule.Create(helper);
        var caller = new SourceText("""
            namespace Desk;
            import Measure;
            public record Job { int x; }
            public int main(Job job){ return Twice(job.x); }
            """, "Desk.gv");
        var editable = GivePackage.BindLibraryPair([caller, helper], []);
        Check(editable.HasEntries && editable.Model.Exports.SequenceEqual(["Measure.Twice"]),
            "keep service entries for editable library");
        var linked = GivePackage.BindLibraryPair([caller], [pin], editable);
        Check(!linked.HasEntries && linked.VisibleFrom(caller.Path).Any(d =>
            d.Declaration is FunctionSyntax f && f.Name.Text == "Twice"), "resolve pinned helper without a service");
        Reject<InvalidDataException>(() => _ = linked.Model);
        Reject<InvalidDataException>(() => new GivePackage([caller], modules: [pin]));
        Reject<InvalidDataException>(() => GivePackage.BindLibraryPair([caller], []));
        var wrong = new SourceText(caller.Text.Replace("Twice(job.x)", "Missing(job.x)"), caller.Path);
        Reject<InvalidDataException>(() => GivePackage.BindLibraryPair([wrong], [pin], linked));
        var buffer = new SourceText(caller.Text.Replace("int x", "bytes x")
            .Replace("Twice(job.x)", "Twice(ByteCount(job.x))"), caller.Path);
        Reject<InvalidDataException>(() => GivePackage.BindLibraryPair([buffer], [pin], linked));
        var scalar = new SourceText("namespace Desk; import Measure; public int main(int n){return Twice(n);}", caller.Path);
        var ordinary = GivePackage.BindLibraryPair([scalar], [pin], linked);
        Check(ordinary.Model.Write().SequenceEqual(new GivePackage([scalar], modules: [pin]).Model.Write()),
            "ordinary package identical after rebinding");
    }

    private static void Providers()
    {
        const string source = """
            namespace Market;
            read int Price(int key);
            public int Total(int key) { return Price(key) + Price(key); }
            """;
        var model = new GivePackage([new SourceText(source, "Market.gv")]).Model;
        var grant = new HostBinding(new("host.Market.Price", ["int"], "int", Effect.Read));
        const string root = "Market.Total";
        int calls = 0;
        var run = new EntryRunner(model.Link([root], [grant])[root], (_, _) => ++calls);
        Check(run.RunChecked([8]).Equals(3) && run.RunChecked([8]).Equals(7) && calls == 4,
            "distinct provider occurrences");
    }
}
