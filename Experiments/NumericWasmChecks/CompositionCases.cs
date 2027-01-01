// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.Library;

internal static partial class TypedChecks
{
    private static void CompositionCases(Action<string, EntryPackage, object[][]> check)
    {
        static Activity Arg(int id = 1, string type = "int") =>
            new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);
        static Activity Num(int id, int n) => new(id, Form.Constant, "Const", "int", [], [], [], Literal: n);
        static Activity Op(int id, string name, string type, params int[] inputs) =>
            new(id, Form.Apply, name, type, [.. inputs], [], []);
        static Plan Body(params Activity[] steps) => Plan.Create([.. steps], steps.Length);
        static ScalarPart Part(string name, params Activity[] steps) => new(name, new(Body(steps)));
        static EntryPackage Link(ScalarComposition library, params Activity[] steps) =>
            new([new(BrowserEntry, Body(steps))], [BrowserEntry], library: library);

        // Share the source-level name with the retained caller. The named
        // package and the linked stages have independent namespaces.
        var inc = Part(BrowserEntry, Arg(), Num(2, 1), Op(3, "Add", "int", 1, 2));
        var div = Part("Divide", Arg(), Num(2, 120), Op(3, "Div", "int", 2, 1));
        var ignore = Part("Ignore", Arg(), Num(2, 17));
        var library = ScalarComposition.Create([inc, div, ignore],
            [new("Repeated", [.. Enumerable.Repeat(BrowserEntry, ScalarComposition.MaxCalls)]),
             new("Strict", [div.Name, ignore.Name]), new("Ignore", [ignore.Name])]);
        var repeated = Link(library, Arg(), Op(2, "scalar.Repeated", "int", 1));
        check("linked-repeated", repeated, [[0], [-64], [int.MaxValue - 64], [int.MaxValue - 63], [1]]);
        Refuse(() => BrowserWasm.Emit(repeated, BrowserEntry));
        check("linked-strict", Link(library, Arg(), Op(2, "scalar.Strict", "int", 1)), [[1], [0], [-3]]);
        check("linked-recover", Link(library, Arg(), Op(2, "scalar.Strict", "int", 1),
            Num(3, 99), Op(4, "Recover", "int", 2, 3)), [[1], [0], [-3]]);
        check("linked-input", Link(library, Arg(), Num(2, 5), Op(3, "Div", "int", 2, 1),
            Op(4, "scalar.Ignore", "int", 3), Op(5, "FailureCode", "int", 4)), [[1], [0]]);
        check("linked-unused", Link(library, Arg(), Op(2, "scalar.Strict", "int", 1), Num(3, 64)),
            [[0], [1]]);

        var text = Part("Source", new Activity(1, Form.Constant, "Text", "text", [], [], []) { Text = " 🎸\r\nx\n🎸 " });
        var split = Part("Split", Arg(1, "text"), Op(2, "SplitLines", "lines", 1),
            Op(3, "TrimLines", "lines", 2), Op(4, "Distinct", "lines", 3));
        var join = Part("Join", Arg(1, "lines"), Op(2, "JoinLines", "text", 1), Op(3, "Utf8", "bytes", 2));
        var strings = ScalarComposition.Create([text, split, join],
            [new("Static", ["Source", "Split", "Join"]), new("Dynamic", ["Split", "Join"])]);
        check("linked-constant", Link(strings, Arg(), Op(2, "scalar.Static", "bytes")), [[0], [1]]);
        check("linked-text", Link(strings, Arg(1, "text"), Op(2, "scalar.Dynamic", "bytes", 1)),
            [[" a \r\nb\nc\na\n"], [""], ["🎸\n🎸\n\0"], [new string('\n', 65536)], ["ok"]]);

        // Both parts call Step. The first adds the ordinal and the second
        // counts visits. Each step must resolve relative to its own part.
        static ScalarPart Fold(string name, Plan step) => new(name, new ScalarPlan(
            Body(Arg(), Num(2, 0), Op(3, "Fold.Step", "int", 1, 2)), [new("Step", step)]));
        var sum = Fold("Sum", Body(Arg(), Arg(2), Op(3, "Add", "int", 1, 2)));
        var twice = Fold("Twice", Body(Arg(), Arg(2), Num(3, 2), Op(4, "Add", "int", 1, 3)));
        var folds = ScalarComposition.Create([sum, twice], [new("Visit", ["Sum", "Twice"])]);
        check("linked-folds", Link(folds, Arg(), Op(2, "scalar.Visit", "int", 1)),
            [[-1], [0], [1], [2], [5], [32], [400], [65537], [3]]);

        const string node = "record.Node.code.int.span.(Span.first.int.last.int).width.int";
        string pin = new('b', 64);
        var build = Part("Node", Arg(), Num(2, 10), Num(3, 5), Op(4, "Div", "int", 2, 1),
            Op(5, "PublishRecord", node, 2, 1, 4, 3)) with { OutputModule = pin };
        var read = Part("Project", Arg(1, node), Op(2, "Field.2", "int", 1), Op(3, "Field.3", "int", 1),
            Op(4, "Add", "int", 2, 3)) with { InputModule = pin };
        var records = ScalarComposition.Create([build, read],
            [new("Build", ["Node"]), new("Read", ["Project"]), new("Value", ["Node", "Project"])]);
        object[][] inputs = [[-1], [0], [1], [2], [11]];
        check("linked-leaves", Link(records, Arg(), Op(2, "scalar.Value", "int", 1)), inputs);
        check("linked-published", Link(records, Arg(), Op(2, "scalar.Build", node + "@" + pin, 1),
            Op(3, "scalar.Read", "int", 2)), inputs);
        check("linked-child", Link(records, Arg(), Op(2, "scalar.Build", node + "@" + pin, 1),
            Op(3, "Field.1", "record.Span.first.int.last.int@" + pin, 2), Op(4, "Field.0", "int", 3)), inputs);
        check("linked-after-child", Link(records, Arg(), Op(2, "scalar.Build", node + "@" + pin, 1),
            Op(3, "Field.3", "int", 2)), inputs);

        const string state = "state.int.int";
        var pack = Part("Packed", Arg(), Num(2, 18), Op(3, "Div", "int", 2, 1),
            Op(4, "Pack", state, 1, 3), Op(5, "Pack", state, 2, 2), Op(6, "RecoverRecord", state, 4, 5),
            Op(7, "Field.1", "int", 6), Op(8, "RecordError", "int", 4), Op(9, "Add", "int", 7, 8));
        var recovered = ScalarComposition.Create([pack], [new("Attempt", ["Packed"])]);
        check("linked-pack", Link(recovered, Arg(), Op(2, "scalar.Attempt", "int", 1)), inputs);

        var value = Part("Maybe", Arg(), Num(2, 0), Num(3, 1), Op(4, "Div", "int", 3, 2),
            Op(5, "OptionalValue", "int", 1, 4), Op(6, "FailureCode", "int", 5),
            Op(7, "ValueOrDefault", "int", 5), Op(8, "Add", "int", 6, 7));
        var optional = ScalarComposition.Create([value], [new("Take", ["Maybe"])]);
        check("linked-optional", Link(optional, Arg(), Op(2, "scalar.Take", "int", 1)), [[0], [1], [0]]);

        // A terminal option or result belongs to scalar publication.
        // The retained registry refuses it as an intermediate call port,
        // including when only an ordering edge would demand the call.
        foreach (var (name, type) in new[]
        {
            ("PublishResult", "result.int"), ("PublishOption", "option.int"),
            ("PublishRecordResult", "result.record.Pair.x.int.y.int")
        })
        {
            var part = Part("Tag", Arg(), Num(2, 0), Num(3, 1), Op(4, "Div", "int", 3, 2),
                Op(5, name, type, name == "PublishRecordResult" ? [1, 3, 4] : [1, 4]));
            var tags = ScalarComposition.Create([part], [new("Value", ["Tag"])]);
            try
            {
                _ = Link(tags, Arg(), Op(2, "scalar.Value", type, 1), Op(3, "Copy", "int", 1) with { After = [2] });
                throw new Exception($"Linked the terminal {type} publication.");
            }
            catch (InvalidDataException e) when (e.Message.Contains("Invalid operation 'scalar.Value'")) { }
        }

        // A stage may suspend inside a repeated part. Retrying it must
        // preserve both the current argument and the next stage number.
        var deep = new List<Activity> { Arg(), Num(2, 1) };
        for (int i = 0; i < 170; i++)
            deep.Add(Op(deep.Count + 1, "Add", "int", deep.Count, 2));
        var chain = ScalarComposition.Create([inc, Part("Deep", [.. deep])],
            [new("Chain", [inc.Name, "Deep", inc.Name, "Deep"])]);
        check("linked-resume", Link(chain, Arg(), Op(2, "scalar.Chain", "int", 1)),
            [[0], [-342], [int.MaxValue - 342], [int.MaxValue - 341], [1]]);

        try
        {
            _ = ScalarComposition.Create([build, read with { InputModule = new string('c', 64) }],
                [new("Value", ["Node", "Project"])]);
            throw new Exception("Linked records from different modules.");
        }
        catch (InvalidDataException e) when (e.Message.Contains("module identity", StringComparison.Ordinal)) { }
        try
        {
            _ = BrowserWasm.EmitStandalone(Link(library, Arg(), Op(2, "scalar.Absent", "int", 1)), BrowserEntry);
            throw new Exception("Published an unknown scalar path.");
        }
        catch (InvalidDataException e) when (e.Message.Contains("Unknown composition entry", StringComparison.Ordinal)) { }
    }
}
