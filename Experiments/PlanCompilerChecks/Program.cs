// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Monad.Compiler;
using Monad.Computation;

namespace PlanCompilerChecks;

internal static class Program
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter<Form>(JsonNamingPolicy.CamelCase),
            new JsonStringEnumConverter<Effect>(JsonNamingPolicy.CamelCase) }
    };

    private static void Main(string[] args)
    {
        if (args is not ([] or ["--stdin"])) throw new ArgumentException("Usage: PlanCompilerChecks [--stdin]");
        string path = Path.Combine(AppContext.BaseDirectory, "Rules", "Checks.msproj.json");
        var project = LibraryProject.Load(path);
        Require(project.Diagnostics.IsEmpty, string.Join(", ", project.Diagnostics));
        var functions = Bind(project, project.Tree);
        var plans = functions.ToDictionary(f => f.Name, LibraryPlanning.Create, StringComparer.Ordinal);

        Route(plans["Route"]);
        Serial(plans["Verify"]);
        OtherRoots(plans);
        var route = functions.Single(f => f.Name == "Route");
        Origins(project, route, plans["Route"]);
        ResourceMetadata(project);
        Rejection(route);

        byte[] snapshot = Serialize(functions);
        var fresh = LibraryProject.Load(path);
        Require(snapshot.SequenceEqual(Serialize(Bind(fresh, fresh.Tree))), "Repeated compilation changed the plan.");
        var moved = project.Tree.WithChanges([new(new(0, 0), "// moved 🌱\r\n")]);
        var shifted = Bind(project, moved);
        Require(shifted[0].Graph.Nodes[0].Span != functions[0].Graph.Nodes[0].Span &&
            snapshot.SequenceEqual(Serialize(shifted)), "Source coordinates leaked into the plan.");

        if (args.Length != 0)
        {
            var cli = JsonNode.Parse(Console.In.ReadToEnd());
            Require(JsonNode.DeepEquals(JsonNode.Parse(snapshot), cli), "CLI and compiler API plans differ.");
            Console.WriteLine("PASS CLI plan matches compiler API");
        }
        Console.WriteLine($"PASS {plans.Count} exports, {plans.Values.Sum(p => p.Steps.Length)} steps, ordered roots, serial gates, guards and source linkage");
    }

    private static void Require(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException(message);
    }

    private static ImmutableArray<LibraryFunction> Bind(LibraryProject project, SyntaxTree tree)
    {
        var analysis = DataCompiler.AnalyzeLibrary(tree, project.Exports, project.ClrImports);
        Require(analysis.Diagnostics.IsEmpty, string.Join(", ", analysis.Diagnostics));
        Require(analysis.Functions.Select(f => f.Name).SequenceEqual(project.Exports), "Lost manifest order.");
        return analysis.Functions;
    }

    private static byte[] Serialize(ImmutableArray<LibraryFunction> functions) =>
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = "monad.computation.v1",
            exports = functions.Select(f => new { f.Name, plan = LibraryPlanning.Create(f) })
        }, Json);

    // These expectations come from the fixture. In particular, do not derive
    // predecessors and roots with Plan.Create, which would test it against itself.
    private static void Expect(Plan plan, int id, string name, string type, int[] inputs,
        Form form = Form.Apply, Effect effect = Effect.Pure, string? resource = null, int? previous = null,
        int[]? guards = null, int[]? after = null, int? literal = null)
    {
        var step = plan.Steps[id - 1];
        var a = step.Activity;
        Require(a.Id == id && a.Form == form && a.Name == name && a.Type == type &&
            a.Inputs.SequenceEqual(inputs) && a.Guards.SequenceEqual(guards ?? []) &&
            a.After.SequenceEqual(after ?? []) && a.Effect == effect && a.Resource == resource &&
            a.Literal == literal && step.Previous == previous,
            $"Unexpected step {id}, expected {name}. Got {JsonSerializer.Serialize(step, Json)}");
    }

    private static void Route(Plan plan)
    {
        Require(plan.Result == 16 && plan.Roots.SequenceEqual([16, 5, 17]) && plan.Steps.Length == 17,
            "Expected joined result and independent journal and terminal tails.");
        Expect(plan, 1, "Parameter", "int", [], Form.Argument, literal: 0);
        Expect(plan, 2, "Parameter", "int", [], Form.Argument, literal: 1);
        Expect(plan, 3, "Parameter", "text", [], Form.Argument, literal: 2);
        Expect(plan, 4, "host.Write", "int", [3], effect: Effect.Ordered, resource: "terminal");
        Expect(plan, 5, "host.Audit", "int", [3], effect: Effect.Ordered, resource: "journal");
        Choose(6, [1, 2], 4);
        Choose(11, [2, 1], 8);
        Expect(plan, 16, "Concat", "text", [10, 15]);
        Expect(plan, 17, "host.Write", "int", [16], effect: Effect.Ordered, resource: "terminal", previous: 13);

        void Choose(int test, int[] operands, int predecessor)
        {
            Expect(plan, test, "Less", "int", operands);
            Expect(plan, test + 1, "host.Capture", "text", [3], effect: Effect.Ordered,
                resource: "terminal", previous: predecessor, guards: [test]);
            // The write has the opposite guard but must still follow the capture.
            Expect(plan, test + 2, "host.Write", "int", [3], effect: Effect.Ordered,
                resource: "terminal", previous: test + 1, guards: [-test]);
            Expect(plan, test + 3, "host.Lookup", "text", [3], effect: Effect.Read, guards: [-test]);
            Expect(plan, test + 4, "Select", "text", [test, test + 1, test + 3], Form.Select);
        }
    }

    private static void Serial(Plan plan)
    {
        Require(plan.Result == 8 && plan.Roots.SequenceEqual([8, 3, 7]) && plan.Steps.Length == 8,
            "Ignored helper lost its serial completion or ordered roots.");
        Expect(plan, 1, "Parameter", "text", [], Form.Argument, literal: 0);
        Expect(plan, 2, "host.Write", "int", [1], effect: Effect.Ordered, resource: "terminal");
        Expect(plan, 3, "host.Capture", "text", [1], effect: Effect.Ordered,
            resource: "terminal", previous: 2, after: [2]);
        Expect(plan, 4, "host.Lookup", "text", [1], effect: Effect.Read, after: [2]);
        Expect(plan, 5, "host.Decorate", "text", [4], after: [2]);
        Expect(plan, 6, "Concat", "text", [3, 5], after: [2]);
        Expect(plan, 7, "host.Audit", "int", [1], effect: Effect.Ordered,
            resource: "journal", after: [3, 4, 5, 6]);
        Expect(plan, 8, "Copy", "text", [1], after: [2, 3, 4, 5, 6, 7]);
    }

    private static void OtherRoots(Dictionary<string, Plan> plans)
    {
        var pause = plans["Pause"];
        Require(pause.Result == 5 && pause.Roots.SequenceEqual([5, 3]) && pause.Steps.Length == 5,
            "Constant return must retain ordered input and leave an unused read optional.");
        Expect(pause, 1, "Parameter", "text", [], Form.Argument, literal: 0);
        Expect(pause, 2, "host.Write", "int", [1], effect: Effect.Ordered, resource: "terminal");
        Expect(pause, 3, "host.Capture", "text", [1], effect: Effect.Ordered, resource: "terminal", previous: 2);
        Expect(pause, 4, "host.Lookup", "text", [1], effect: Effect.Read);
        Expect(pause, 5, "Const", "int", [], Form.Constant, literal: 1);

        var finish = plans["Finish"];
        Require(finish.Result == 2 && finish.Roots.SequenceEqual([2]) && finish.Steps.Length == 2,
            "The result and terminal tail must share one root.");
        Expect(finish, 1, "Parameter", "text", [], Form.Argument, literal: 0);
        Expect(finish, 2, "host.Write", "int", [1], effect: Effect.Ordered, resource: "terminal");
        var minimum = plans["Minimum"];
        Require(minimum.Result == 1 && minimum.Roots.SequenceEqual([1]) && minimum.Steps.Length == 1,
            "Zero-argument function acquired an implicit input.");
        Expect(minimum, 1, "Const", "int", [], Form.Constant, literal: int.MinValue);
    }

    private static void Origins(LibraryProject project, LibraryFunction function, Plan plan)
    {
        // The same helper body appears twice. Its source location alone cannot
        // distinguish these two occurrences, even by the outer caller's line.
        foreach (var (id, column, outer) in new[]
        {
            (7, 26, "Choose(requested, stocked, key)"), (12, 70, "Choose(stocked, requested, key)")
        })
        {
            var activity = plan.Steps[id - 1].Activity;
            var node = function.Graph.Nodes[activity.Id - 1];
            Require(node.Id == activity.Id && node.CallSites.Length == 2, "Invalid caller chain.");
            At(node.Span, "Helpers.msf", 11, 18, "Capture(key)");
            At(node.CallSites[0], "Exports.msf", 4, column, outer);
            At(node.CallSites[1], "Helpers.msf", 3, 16, "Ask(key)");
            At(function.Graph.Nodes[activity.Guards.Single() - 1].Span, "Helpers.msf", 2, 9, "count < limit");
        }

        void At(TextSpan span, string file, int line, int column, string expression)
        {
            var location = project.Locate(span);
            string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Rules", file));
            Require(location.File == file && location.Line == line && location.Column == column &&
                source.Substring(location.Start, location.Length) == expression, $"Wrong origin for {expression}: {location}");
        }
    }

    private static void ResourceMetadata(LibraryProject project)
    {
        // Keep the source fixed. Move Capture to a case-distinct resource.
        var imports = project.ClrImports.Select(i => i.Name == "Capture" ? i with { Resource = "Terminal" } : i);
        var rebound = DataCompiler.AnalyzeLibrary(project.Tree, ["Route"], [.. imports]);
        Require(rebound.Diagnostics.IsEmpty, string.Join(", ", rebound.Diagnostics));
        var split = LibraryPlanning.Create(rebound.Functions.Single());
        Require(split.Roots.SequenceEqual([16, 5, 12, 17]), "Missing separate Terminal tail.");
        Expect(split, 7, "host.Capture", "text", [3], effect: Effect.Ordered, resource: "Terminal", guards: [6]);
        Expect(split, 8, "host.Write", "int", [3], effect: Effect.Ordered,
            resource: "terminal", previous: 4, guards: [-6]);
        Expect(split, 12, "host.Capture", "text", [3], effect: Effect.Ordered,
            resource: "Terminal", previous: 7, guards: [11]);
        Expect(split, 13, "host.Write", "int", [3], effect: Effect.Ordered,
            resource: "terminal", previous: 8, guards: [-11]);
    }

    private static void Rejection(LibraryFunction route)
    {
        // The abstract plan knows no signatures for Less. The library adapter
        // must reject this text operand even though it is an earlier slot.
        var nodes = route.Graph.Nodes;
        var wrong = nodes.SetItem(5, nodes[5] with { Inputs = [1, 3] });
        try { LibraryPlanning.Create(route with { Graph = route.Graph with { Nodes = wrong } }); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("An ill-typed comparison reached the plan.");
    }
}
