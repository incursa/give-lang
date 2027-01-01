// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Computation;

// These fixtures also build against the archive immediately before columns.
// Order follows each family's historical label numbers, plus its wide variant.
internal static class LegacyDocuments
{
    private static Activity Arg(int id, string type) =>
        new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);
    private static Activity Op(int id, string name, string type, params int[] args) =>
        new(id, Form.Apply, name, type, [.. args], [], []);
    private static Activity Zero(int id) => new(id, Form.Constant, "Const", "int", [], [], [], Literal: 0);
    private static Plan Body(params Activity[] steps) => Plan.Create([.. steps], steps.Length);
    private static EntryPackage Entry(Plan body, ScalarComposition? library = null) =>
        new([new("Test.Run", body)], ["Test.Run"], library: library);

    internal static IEnumerable<(string Label, string Wire)> All()
    {
        var simple = Body(Zero(1));
        var grouped = Body(Op(1, "host.Step", "int") with { Effect = Effect.Ordered, Resource = "state", Groups = ["x"] });
        var text = Body(new Activity(1, Form.Constant, "Text", "text", [], [], []) { Text = "λ" });
        var bytes = Body(new Activity(1, Form.Constant, "Bytes", "bytes", [], [], []) { Bytes = new([0, 1]) });
        var lines = Body(new Activity(1, Form.Constant, "Lines", "lines", [], [], []) { Bytes = LineConstants.Encode([""]) });
        int version = 0;
        foreach (var p in new[] { simple, grouped, text, bytes, lines })
            yield return ($"monad.computation.v{++version}", PlanDocument.Write([new("Test", p)]));

        var recovery = Body(Zero(1), Op(2, "FailureCode", "int", 1));
        var format = Body(Arg(1, "long"), Op(2, "FormatLong", "text", 1));
        var primitive = Body(Arg(1, "uint"));
        var chars = Body(Arg(1, "text"), Op(2, "Same", "bool", 1, 1));
        var iteration = Body(Zero(1), Op(2, "Iterate.Step", "int", 1, 1));
        Plan Step(string terminal) => Body(Arg(1, "int"), Arg(2, "int"), Op(3, "Truth", "bool", 2),
            Op(4, terminal, "iteration.int", 3, 1));
        string wide = "record.Wide" + string.Concat(Enumerable.Range(0, 65).Select(i => $".x{i}.int"));
        int[] repeated = [.. Enumerable.Repeat(1, 65)];
        ScalarPlan[] scalars = [
            new(simple),
            new(Body(Zero(1), Op(2, "Fold.Step", "int", 1, 1)), [new("Step", Body(Arg(1, "int"), Arg(2, "int")))]),
            new(recovery),
            new(Body(Zero(1), Op(2, "PublishOption", "option.int", 1, 1))),
            new(Body(Zero(1), Op(2, "PublishRecord", "record.Item.n.int", 1))),
            new(Body(Arg(1, "record.Item.n.int"), Op(2, "Field.0", "int", 1))),
            new(Body(Arg(1, "bool"))),
            new(Body(Zero(1), Op(2, "PublishRecord", "record.Box.item.(Item.n.int)", 1))),
            new(text), new(format),
            new(iteration, [new("Step", Step("IterationResult"))]),
            new(iteration, [new("Step", Step("BlockResult"))]),
            new(primitive), new(chars), new(bytes), new(lines),
            new(Body(Zero(1), Op(2, "PublishRecord", wide, repeated)))
        ];
        for (int i = 0; i < scalars.Length; i++)
            yield return (i == 16 ? "give.scalar.wide.v1" : $"give.scalar.v{i+1}", scalars[i].Write());

        ScalarComposition Compose(int number, string? origin = null) =>
            ScalarComposition.Create([new("Part", scalars[number - 1], origin)], [new("Test.F", ["Part"])]);
        var libraries = new[] { Compose(1), Compose(6, new string('a', 64)), Compose(9), Compose(10), Compose(11),
            Compose(12), Compose(13), Compose(14), Compose(15), Compose(16), Compose(17) };
        for (int i = 0; i < libraries.Length; i++)
            yield return (i == 10 ? "give.composition.wide.v1" : $"give.composition.v{i+1}", libraries[i].Write());

        const string item = "record.Item.n.int@unit.Test";
        EntryPackage Loop(string terminal) => new([new("Test.Run", Body(Zero(1), Op(2, "Iterate.Test.Step", "int", 1, 1))),
            new("Test.Step", Step(terminal))], ["Test.Run"]);
        EntryPackage[] entries = [
            Entry(simple), Entry(simple, libraries[0]),
            Entry(Plan.Create([Zero(1), Op(2, "Record", item, 1)], 1)), Entry(text), Entry(format),
            Entry(Body(Arg(1, "bytes"), Zero(2), Op(3, "Slice", "view", 1, 2, 2), Op(4, "Retain", "bytes", 3))),
            Loop("IterationResult"), Loop("BlockResult"),
            new([new("Test.Run", Body(Zero(1), Op(2, "Record", item, 1)))], ["Test.Run"], null, null,
                [new("Test.Run", [], item)]),
            Entry(primitive), Entry(chars), Entry(recovery), Entry(bytes), Entry(lines),
            Entry(Plan.Create([Zero(1), Op(2, "Record", wide + "@unit.Test", repeated)], 1))
        ];
        for (int i = 0; i < entries.Length; i++)
            yield return (i == 14 ? "give.entries.wide.v1" : $"give.entries.v{i+1}", Encoding.UTF8.GetString(entries[i].Write()));
    }
}
