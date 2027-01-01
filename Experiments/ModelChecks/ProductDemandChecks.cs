// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;
using Monad.MapExecution;

// Build the producer, shipping wrapper and consumer independently. A record
// can be ready even when none of its fields can be evaluated successfully.
internal static class ProductDemandChecks
{
    private const string Root = "Shipping.Dispatch";
    private const string Make = "Ledger.Make";
    private const string Inspect = "Shipping.Inspect";
    private enum Use { Wrapper, Ready, First, Last, Whole }

    private static Activity Arg(int id, string type = "int") =>
        new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);
    private static Activity Op(int id, string name, string type, params ImmutableArray<int> inputs) =>
        new(id, Form.Apply, name, type, inputs, [], []);
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception("Product demand: " + reason);
    }
    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Expected model refusal.");
    }

    private static string Line(int width) => "record.Line" +
        string.Concat(Enumerable.Range(0, width).Select(i => $".f{i}.int")) + "@unit.Ledger";

    private static NamedPlan Consumer(int width, Use use)
    {
        string line = Line(width);
        string wrapper = "record.Box.id.int.line." + RecordLayout.NestedField(line, "@unit.Shipping") + "@unit.Shipping";
        var read = use switch
        {
            Use.Wrapper => Op(4, "RecordReady", "int", 1),
            Use.Ready => Op(4, "RecordReady", "int", 3),
            Use.First => Op(4, "Field.0", "int", 3),
            Use.Last => Op(4, $"Field.{width - 1}", "int", 3),
            _ => Op(4, "RecordReady", "int", 3) with { After = [3] }
        };
        return new(Inspect, Plan.Create([
            Arg(1, wrapper), Op(2, "Field.1", line, 1), Op(3, "Copy", line, 2), read
        ], 4));
    }

    private static EntryPackage Build(int width, Use use, EntryPackage? previous = null)
    {
        var consumer = Consumer(width, use);
        if (previous != null)
            return new([.. previous.Definitions.Select(d => d.Name == Inspect ? consumer : d)], [Root], previous);

        string line = Line(width);
        string wrapper = consumer.Plan.Steps[0].Activity.Type;
        var make = new NamedPlan(Make, Plan.Create([
            Arg(1), Arg(2), Arg(3), Op(4, "Require", "int", 1, 1),
            Op(5, "Record", line, [.. Enumerable.Repeat(2, width - 1), 3]) with { After = [4] }
        ], 5));
        var root = new NamedPlan(Root, Plan.Create([
            Arg(1), Arg(2), Arg(3),
            Op(4, "host.Price", "int") with { Effect = Effect.Read, Guards = [1] },
            Op(5, "call." + Make, line, 2, 3, 4) with { Guards = [1] },
            Op(6, "Record", wrapper, 3, 5) with { Guards = [1] },
            Op(7, "call." + Inspect, "int", 6) with { Guards = [1] },
            new(8, Form.Constant, "Const", "int", [], [-1], [], Literal: -1),
            new(9, Form.Select, "Select", "int", [1, 7, 8], [], []),
            Op(10, "host.Audit", "int") with { Effect = Effect.Ordered, Resource = "log" },
            Op(11, "host.Publish", "int", 9) with { Effect = Effect.Ordered, Resource = "log", After = [9] }
        ], 9));
        return new([root, make, consumer], [Root]);
    }

    internal static void Run()
    {
        foreach (int width in new[] { 2, 63, 64, 65, 128 })
        {
            var original = Build(width, Use.Ready);
            var review = EntryEffectContract.Read(EntryEffects.Infer(original, Root).Write());
            foreach (var use in Enum.GetValues<Use>())
            {
                var model = Build(width, use, original);
                var wire = model.Write();
                var restored = EntryPackage.Read(wire);
                Check(restored.Write().SequenceEqual(wire), "unstable package");
                foreach (var package in new[] { model, restored })
                {
                    var summary = package.Analyze(Root);
                    bool price = use is Use.Whole or Use.Last;
                    int[] expected = use switch
                    {
                        Use.Wrapper => [0],
                        Use.First or Use.Whole => [0, 1, 2],
                        _ => [0, 1]
                    };
                    Check(summary.RequiredArguments.SequenceEqual(expected), $"{use} at width {width}");
                    Check(summary.Plan.Roots is [9, 11] && summary.Slots.Contains(4) == price &&
                        summary.Slots.Contains(5) == (use != Use.Wrapper), "constructor or completion demand");
                    var effects = EntryEffects.Infer(package, Root);
                    var read = effects.Operations.Single(op => op.Requirement.Name == "host.Price");
                    Check(read.Sites is [{ Body: Root, Slot: 4, Guards: [1] }] && read.Possible == price,
                        "lost dormant declaration, guard or occurrence");
                    if (price) Reject(() => review.Check(effects));
                    else review.Check(effects);
                    Execute(package, use);
                }
            }
            Check(original.Analyze(Root).RequiredArguments is [0, 1], "changed earlier snapshot");
        }
        WideProjection();
        // The producer's 256 result nodes exceed the specialization work
        // budget. The conservative summary must never force a read at run time.
        var fallback = EntryPackage.Read(Build(255, Use.Ready).Write());
        Check(fallback.Analyze(Root).Slots.Contains(4), "missing conservative read");
        Execute(fallback, Use.Ready);
        Console.WriteLine("PASS nested construction, projected and whole demand, host sites, edits and wide records");
    }

    private static void Execute(EntryPackage package, Use use)
    {
        HostBinding audit = new(new("host.Audit", [], "int", Effect.Ordered, "log"), "journal");
        HostBinding publish = new(new("host.Publish", ["int"], "int", Effect.Ordered, "log"), "journal");
        HostBinding price = new(new("host.Price", [], "int", Effect.Read));
        Reject(() => package.Link([Root], [audit, publish]));
        var link = package.Link([Root], [audit, publish, price])[Root];
        var actions = new List<string>();
        object Dispatch(HostBinding binding, object[] inputs)
        {
            actions.Add(binding.Contract.Name);
            if (binding == price) throw new IOException("unavailable price");
            return 0;
        }
        var runner = new EntryRunner(link, Dispatch);
        foreach (bool guided in new[] { false, true })
        {
            void Scenario(int enabled, int valid, object expected)
            {
                actions.Clear();
                object actual;
                try { actual = guided ? runner.Run([enabled, valid, 42]) : runner.RunChecked([enabled, valid, 42]); }
                catch (Exception error) when (error is IOException or ContractException) { actual = error.GetType(); }
                Check(expected.Equals(actual), $"{use}({enabled},{valid}) expected {expected}, got {actual}");
                Check(actions.Count(a => a == "host.Price") == (expected.Equals(typeof(IOException)) ? 1 : 0),
                    "wrong read count");
                Check(actions.Where(a => a != "host.Price").SequenceEqual(expected is int
                    ? ["host.Audit", "host.Publish"] : new[] { "host.Audit" }), "wrong publication");
            }
            Scenario(0, 0, -1);
            Scenario(1, 0, use == Use.Wrapper ? 1 : typeof(ContractException));
            Scenario(1, 1, use switch
            {
                Use.First => 42, Use.Last or Use.Whole => typeof(IOException), _ => 1
            });
        }
    }

    private static void WideProjection()
    {
        const int width = 1024;
        var body = Plan.Create([
            Arg(1), Arg(2), Op(3, "Record", Line(width), [.. Enumerable.Repeat(1, width - 1), 2]),
            Op(4, $"Field.{width - 1}", "int", 3)
        ], 4);
        var model = EntryPackage.Read(new EntryPackage([new(Root, body)], [Root]).Write());
        Check(model.Analyze(Root).RequiredArguments is [1], "last leaf wrapped or widened");
        var runner = new EntryRunner(model.Link([Root], [])[Root], (_, _) => throw new Exception());
        Check(runner.Run([7, 8]) is 8 && runner.RunChecked([7, 8]) is 8, "wrong last leaf");
    }
}
