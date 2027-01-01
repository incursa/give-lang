// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text;
using System.Text.Json.Nodes;
using Monad.Computation;

internal static partial class ContinuationChecks
{
    private const string Product = "locals.int.int";
    private const string Root = "Readings.Total";
    private const string Part = "Readings.Total.Continuation.P0";

    private static Activity Parameter(int id, string type = "int") =>
        new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);

    private static Activity Literal(int id, int value) =>
        new(id, Form.Constant, "Const", "int", [], [], [], Literal: value);

    private static Activity Apply(int id, string op, string type, params int[] inputs) =>
        new(id, Form.Apply, op, type, [.. inputs], [], []);

    // An independently authored equivalent of Total. A block step accepts
    // private state. The ordinary continuation receives the two final scalars.
    private static EntryPackage Example(int additions)
    {
        var step = Plan.Create([
            Parameter(1, Product), Parameter(2),
            Apply(3, "BlockField.0", "int", 1), Apply(4, "BlockField.1", "int", 1),
            Literal(5, 1), Apply(6, "Add", "int", 3, 5), Apply(7, "Add", "int", 4, 2),
            Apply(8, "BlockState", Product, 6, 7), Literal(9, 0), Apply(10, "Truth", "bool", 9),
            Apply(11, "BlockResult", "iteration." + Product, 10, 8)
        ], 11);
        var head = Plan.Create([
            Parameter(1), Literal(2, 0), Literal(3, 1), Apply(4, "BlockState", Product, 2, 3),
            Apply(5, "Iterate.Readings.Step", Product, 1, 4),
            Apply(6, "BlockField.0", "int", 5), Apply(7, "BlockField.1", "int", 5),
            Apply(8, "call." + Part, "int", 6, 7)
        ], 8);
        // Keep every checked addition, including the one after the cut.
        List<Activity> operations = [Parameter(1), Parameter(2), Apply(3, "Add", "int", 1, 2)];
        for (int i = 0; i < additions; i++)
        {
            int previous = operations.Count;
            operations.Add(Literal(previous + 1, 1));
            operations.Add(Apply(previous + 2, "Add", "int", previous, previous + 1));
        }
        var tail = Plan.Create([.. operations], operations.Count);
        return new([new(Root, head), new("Readings.Step", step), new(Part, tail)], [Root]);
    }

    private static void InvalidPort(EntryPackage previous, ImmutableArray<NamedPlan> definitions,
        string name, int position)
    {
        var registry = new EntryRegistry(previous.Definitions);
        var original = registry.Analyze(Root);
        void Refuse(Action action)
        {
            var error = Reject<InvalidDataException>(action);
            Require(error.Message.Contains($"'Parameter' at {name} slot {position}.", StringComparison.Ordinal),
                $"Unexpected rejection: {error.Message}");
        }
        Refuse(() => new EntryRegistry(definitions));
        Refuse(() => registry.Update(definitions));
        Require(ReferenceEquals(original, registry.Analyze(Root)), "Failed update changed the registry.");

        var wire = JsonNode.Parse(previous.Write())!;
        var bodies = wire["bodies"]!.AsArray();
        bodies.Clear();
        foreach (var definition in definitions)
            bodies.Add(JsonNode.Parse(PlanDocument.Write([definition])));
        Refuse(() => EntryPackage.Read(Encoding.UTF8.GetBytes(wire.ToJsonString())));
    }

    private static void ModelChecks(Action<string, Action> test)
    {
        foreach (int count in new[] { 125, 126 })
            test($"project state before {count} additions", () =>
                Execute(Reopen(Example(count), Root), n => Total(n, count)));

        var package = Example(125);
        var step = package.Definitions.Single(d => d.Name == "Readings.Step");
        // Model both sides of the iteration. Each bad call agrees with its
        // callee on arity and type. The state itself cannot cross the call.
        test("reject seed passed to a continuation", () =>
        {
            var caller = Plan.Create([
                Parameter(1), Literal(2, 0), Literal(3, 1), Apply(4, "BlockState", Product, 2, 3),
                Apply(5, "call." + Part, "int", 1, 4)
            ], 5);
            var target = Plan.Create([
                Parameter(1), Parameter(2, Product), Apply(3, "Iterate.Readings.Step", Product, 1, 2),
                Apply(4, "BlockField.0", "int", 3), Apply(5, "BlockField.1", "int", 3),
                Apply(6, "Add", "int", 4, 5)
            ], 6);
            InvalidPort(package, [new(Root, caller), step, new(Part, target)], Part, 2);
        });
        test("reject iteration result passed to a continuation", () =>
        {
            var caller = Plan.Create([
                Parameter(1), Literal(2, 0), Literal(3, 1), Apply(4, "BlockState", Product, 2, 3),
                Apply(5, "Iterate.Readings.Step", Product, 1, 4), Apply(6, "call." + Part, "int", 5)
            ], 6);
            var target = Plan.Create([
                Parameter(1, Product), Apply(2, "BlockField.0", "int", 1), Apply(3, "BlockField.1", "int", 1),
                Apply(4, "Add", "int", 2, 3)
            ], 4);
            InvalidPort(package, [new(Root, caller), step, new(Part, target)], Part, 1);
        });

        // Even a dormant helper must be checked on initial construction, an
        // incremental update and a wire read. Use a valid argument index and
        // an independent scalar result so only the private port is invalid.
        foreach (int position in new[] { 1, 2, 5 })
        {
            test($"reject private parameter {position}", () =>
            {
                var parameters = Enumerable.Range(1, position).Select(i => Parameter(i, i == position ? Product : "int"));
                var bad = new NamedPlan("Other.Continuation.P0",
                    Plan.Create([.. parameters, Literal(position + 1, 1)], position + 1));
                InvalidPort(package, package.Definitions.Add(bad), bad.Name, position);
            });
        }

        test("reject private state returned by a helper", () =>
        {
            var bad = new NamedPlan("Other.State", Plan.Create([
                Parameter(1), Parameter(2), Apply(3, "BlockState", Product, 1, 2)
            ], 3));
            var error = Reject<InvalidDataException>(() => new EntryRegistry([bad]));
            Require(error.Message.Contains("'BlockState' at Other.State slot 3.", StringComparison.Ordinal), error.Message);
        });
    }
}
