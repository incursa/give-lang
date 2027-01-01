// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Monad.Compiler;
using Monad.Computation;
using static Monad.Compiler.TextKind;

namespace Monad;

/// <summary>Cross-check the typed graph, generic plan and versioned wire document.</summary>
public static class PlanBoundaryTests
{
    public static void Test()
    {
        var exports = Compile();
        var grouped = ExpectedEntry();
        Equivalent(grouped, LibraryPlanning.Create(exports[0]));
        var serial = LibraryPlanning.Create(exports[1]);
        Check(grouped.Roots.SequenceEqual([16, 12, 14, 17]), "guarded group tails or audit missing");
        Check(grouped.Steps[4].Predecessors.SequenceEqual([3, 4]), "two independent claims must join");
        Check(grouped.Steps[11].Predecessors.SequenceEqual([7]) &&
            grouped.Steps[13].Predecessors.SequenceEqual([9]), "repeated guarded helper claims");
        Check(grouped.Steps[16].Previous == 6, "audit ordering");
        Check(serial.Roots.SequenceEqual([4, 2]) && serial.Steps[2].Activity.After.SequenceEqual([2]) &&
            serial.Steps[3].Activity.After.SequenceEqual([2, 3]), "serial prerequisites");
        var document = RoundTrip([new("Serial", serial), new("Entry", grouped)]);
        Check(document.Contains("monad.computation.v2", StringComparison.Ordinal), "mixed document version");
        Check(RoundTrip([new("Serial", serial)]).Contains("monad.computation.v1", StringComparison.Ordinal),
            "ungrouped document version");
        int forged = Forged(document);
        int malformed = Wire();
        var (valid, rejected) = Differential(exports[0], grouped);
        Console.WriteLine($"PASS plan boundaries: {valid} matching graphs, {rejected} matching rejections, " +
            $"{forged} forged plans and {malformed} malformed inputs rejected");
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Plan boundary: " + message);
    }

    private static ImmutableArray<LibraryFunction> Compile()
    {
        // Both uses of Choose are inlined. Each group still has a tail even
        // though no invocation takes both branches. Audit is unused but ordered.
        var tree = SyntaxTree.ParseText("""
            int Entry(int flag, int x) {
                var a=Left(x); var b=Right(x); var joined=Both(x);
                var prior=Audit(x);
                var y=Choose(flag,joined); var z=Choose(flag,y);
                var final=Audit(z);
                return z;
            }
            int Choose(int flag,int x) {
                if (flag) {var l=Left(x); var r=Fetch(l); return r;}
                else {var b=Right(x); var t=Scale(b); return t;}
            }
            serial int Serial(int x) {
                var u=Audit(x); var v=Scale(x);
                return v;
            }
            """);
        var analysis = DataCompiler.AnalyzeLibrary(tree, ["Entry", "Serial"],
        [
            new("Scale", Int, Int, ClrEffect.Pure),
            new("Fetch", Int, Int, ClrEffect.Read),
            new("Audit", Int, Int, ClrEffect.Ordered) { Resource = "log" },
            new("Both", Int, Int, ClrEffect.Ordered) { Resource = "pair", Groups = ["R", "L"] },
            new("Left", Int, Int, ClrEffect.Ordered) { Resource = "pair", Groups = ["L"] },
            new("Right", Int, Int, ClrEffect.Ordered) { Resource = "pair", Groups = ["R"] }
        ]);
        Check(analysis.Diagnostics.IsEmpty, string.Join(", ", analysis.Diagnostics));
        return analysis.Functions;
    }

    // Independently author the two expanded calls so a consistent adapter error
    // (for example swapping read and pure, or dropping a guard) is observable.
    private static Plan ExpectedEntry()
    {
        var ops = ImmutableArray.CreateBuilder<Activity>();
        void Add(Form form, string name, int[] inputs, int[] guards, Effect effect = Effect.Pure,
            string? resource = null, ImmutableArray<string> groups = default, int? literal = null) =>
            ops.Add(new Activity(ops.Count + 1, form, name, "int", [.. inputs], [.. guards], [],
                effect, resource, literal) { Groups = groups });

        Add(Form.Argument, "Parameter", [], [], literal: 0);
        Add(Form.Argument, "Parameter", [], [], literal: 1);
        Add(Form.Apply, "host.Left", [2], [], Effect.Ordered, "pair", ["L"]);
        Add(Form.Apply, "host.Right", [2], [], Effect.Ordered, "pair", ["R"]);
        Add(Form.Apply, "host.Both", [2], [], Effect.Ordered, "pair", ["R", "L"]);
        Add(Form.Apply, "host.Audit", [2], [], Effect.Ordered, "log");
        foreach (int input in new[] { 5, 11 })
        {
            int first = ops.Count + 1;
            Add(Form.Apply, "host.Left", [input], [1], Effect.Ordered, "pair", ["L"]);
            Add(Form.Apply, "host.Fetch", [first], [1], Effect.Read);
            Add(Form.Apply, "host.Right", [input], [-1], Effect.Ordered, "pair", ["R"]);
            Add(Form.Apply, "host.Scale", [first + 2], [-1]);
            Add(Form.Select, "Select", [1, first + 1, first + 3], []);
        }
        Add(Form.Apply, "host.Audit", [16], [], Effect.Ordered, "log");
        return Plan.Create(ops.ToImmutable(), 16);
    }

    // The fixture uses only integers. Keeping arities and signatures fixed puts
    // the entire mutation space within the shared structural validation rules.
    private static (int Valid, int Rejected) Differential(LibraryFunction original, Plan plan)
    {
        bool stress = Environment.GetEnvironmentVariable("MONADSHARP_STRESS") == "1";
        var graph = original.Graph;
        var activities = plan.Steps.Select(s => s.Activity).ToImmutableArray();
        int valid = 0, rejected = 0;
        foreach (var a in activities)
        {
            void Mutate(Activity changed)
            {
                var node = graph.Nodes[a.Id - 1] with
                {
                    Guards = changed.Guards, After = changed.After, Inputs = changed.Inputs
                };
                var fn = original with { Graph = graph with { Nodes = graph.Nodes.SetItem(a.Id - 1, node) } };
                bool typed = true;
                try { DataVerifier.VerifyLibrary(fn); }
                catch (InvalidDataException) { typed = false; }
                Plan? direct = null;
                try { direct = Plan.Create(activities.SetItem(a.Id - 1, changed), plan.Result); }
                catch (InvalidDataException) { }
                if (typed != (direct != null))
                    throw new InvalidOperationException($"Validation mismatch at {a.Id}: {JsonSerializer.Serialize(node)}");
                if (!typed) { rejected++; return; }
                var lowered = LibraryPlanning.Create(fn);
                Equivalent(direct!, lowered);
                if (valid++ % (stress ? 31 : 101) == 0) RoundTrip([new("Entry", lowered)]);
            }

            for (int id = 0; id <= a.Id; id++)
            {
                for (int i = 0; i < a.Inputs.Length; i++)
                    Mutate(a with { Inputs = a.Inputs.SetItem(i, id) });
                Mutate(a with { After = [id] });
                Mutate(a with { After = [id, id] });
            }
            for (int g = -a.Id; g <= a.Id; g++)
            {
                Mutate(a with { Guards = [g] });
                if (stress)
                    for (int h = -a.Id; h <= a.Id; h++) Mutate(a with { Guards = [g, h] });
            }
            Mutate(a with { Guards = [int.MinValue] });
            Mutate(a with { Guards = [int.MaxValue] });
        }
        Check(valid > 0 && rejected > 0, "differential coverage");
        return (valid, rejected);
    }

    private static void Equivalent(Plan a, Plan b)
    {
        Check(a.Result == b.Result && a.Roots.SequenceEqual(b.Roots) && a.Steps.Length == b.Steps.Length, "roots");
        foreach (var (left, right) in a.Steps.Zip(b.Steps))
        {
            var x = left.Activity;
            var y = right.Activity;
            Check(left.Previous == right.Previous && left.Predecessors.IsDefault == right.Predecessors.IsDefault &&
                left.Predecessors.AsSpan().SequenceEqual(right.Predecessors.AsSpan()) &&
                x.Id == y.Id && x.Form == y.Form && x.Name == y.Name && x.Type == y.Type &&
                x.Effect == y.Effect && x.Resource == y.Resource && x.Literal == y.Literal &&
                x.Groups.IsDefault == y.Groups.IsDefault && x.Groups.AsSpan().SequenceEqual(y.Groups.AsSpan()) &&
                x.Inputs.SequenceEqual(y.Inputs) && x.After.SequenceEqual(y.After) &&
                x.Guards.SequenceEqual(y.Guards), $"changed slot {x.Id}");
        }
    }

    private static string RoundTrip(ImmutableArray<NamedPlan> exports)
    {
        string wire = PlanDocument.Write(exports);
        var read = PlanDocument.Read(Encoding.UTF8.GetBytes(wire));
        Check(exports.Length == read.Length && PlanDocument.Write(read) == wire, "unstable canonical encoding");
        for (int i = 0; i < exports.Length; i++)
        {
            Check(exports[i].Name == read[i].Name, "changed export");
            Equivalent(exports[i].Plan, read[i].Plan);
        }
        return wire;
    }

    private static void Reject(byte[] bytes, string label)
    {
        try { PlanDocument.Read(bytes); }
        catch (Exception e) when (e is InvalidDataException or JsonException) { return; }
        throw new InvalidOperationException("Accepted invalid plan document: " + label);
    }

    private static int Forged(string wire)
    {
        int rejected = 0;
        var root = JsonNode.Parse(wire)!;
        var plan = root["exports"]![1]!["plan"]!;
        var steps = plan["steps"]!;
        void Change(JsonNode owner, string key, JsonNode? replacement)
        {
            var before = owner[key];
            bool present = owner.AsObject().ContainsKey(key);
            owner[key] = replacement;
            Reject(JsonSerializer.SerializeToUtf8Bytes(root), key + " = " + replacement);
            rejected++;
            if (present) owner[key] = before;
            else owner.AsObject().Remove(key);
        }

        Change(root, "schema", "monad.computation.v1");
        Change(plan, "result", 7);
        foreach (int[] roots in new int[][] { [], [16], [16, 12, 14], [12, 14, 16, 17], [16, 14, 12, 17],
            [16, 12, 14, 17, 17], [16, 5, 12, 14, 17], [16, 12, 14, 18] })
            Change(plan, "roots", JsonSerializer.SerializeToNode(roots));
        for (int id = 0; id <= 17; id++)
        {
            if (id != 6) Change(steps[16]!, "previous", id);
            Change(steps[4]!, "predecessors", new JsonArray(id));
        }
        Change(steps[16]!, "previous", null);
        Change(steps[16]!, "predecessors", new JsonArray());
        Change(steps[4]!, "previous", 4);
        Change(steps[4]!, "predecessors", new JsonArray(4, 3));
        Change(steps[4]!, "predecessors", new JsonArray(3, 3, 4));
        Change(steps[4]!["activity"]!, "groups", new JsonArray("R", "R"));
        Change(steps[4]!["activity"]!, "groups", new JsonArray("R", "other"));
        Change(steps[4]!["activity"]!, "resource", "other");
        Change(steps[7]!["activity"]!, "guards", new JsonArray(-1));
        Change(steps[10]!["activity"]!, "inputs", new JsonArray(1, 10, 8));
        Change(steps[10]!["activity"]!, "after", new JsonArray(1, 1));
        steps[2]!.AsObject().Remove("predecessors");
        Reject(JsonSerializer.SerializeToUtf8Bytes(root), "omitted empty grouped predecessors");
        return rejected + 1;
    }

    private static int Wire()
    {
        int rejected = 0;
        var apply = new Activity(1, Form.Apply, "X", "int", [], [], []);
        var unit = new NamedPlan("F", Plan.Create([apply], 1));
        const string minimal = """
            {"schema":"monad.computation.v1","exports":[{"name":"F","plan":{"result":1,"roots":[1],
            "steps":[{"activity":{"id":1,"form":"apply","type":"int","name":"X","inputs":[],"guards":[],"after":[]},"previous":null}]}}]}
            """;
        Equivalent(unit.Plan, PlanDocument.Read(Encoding.UTF8.GetBytes(minimal)).Single().Plan);
        void Bad(string find, string replace)
        {
            string altered = minimal.Replace(find, replace, StringComparison.Ordinal);
            Check(altered != minimal, "test mutation missed " + find);
            Reject(Encoding.UTF8.GetBytes(altered), replace);
            rejected++;
        }

        // A permissive enum parser can OR "constant, select" to produce Apply.
        foreach (var label in new[] { "constant, select", "Apply", "APPLY", " apply ", "apply,", "3", "" })
            Bad("\"apply\"", $"\"{label}\"");
        foreach (var label in new[] { "pure, read", "pure, pure", "Pure", "READ", " read ", "0", "" })
            Bad("\"id\":1", $"\"id\":1,\"effect\":\"{label}\"");
        foreach (var token in new[] { "null", "3", "false", "{}", "[]" })
            Bad("\"apply\"", token);
        foreach (var token in new[] { "0", "-1", "1.0", "1e0", "2147483648", "null", "\"1\"" })
            Bad("\"id\":1", "\"id\":" + token);
        Bad("\"id\":1", "\"id\":2,\"id\":1");
        Bad("\"id\":1", "\"\\u0069d\":2,\"id\":1");
        Bad("\"id\":1", "\"unknown\":1,\"id\":1");
        Bad("\"id\":1", "\"effect\":0,\"id\":1");
        Bad("\"id\":1", "\"groups\":null,\"id\":1");
        Bad("\"inputs\":[]", "\"inputs\":null");
        Bad("\"after\":[]", "\"after\":[-2147483648]");
        Bad("\"guards\":[]", "\"guards\":[-2147483648]");
        Bad("\"previous\":null", "\"previous\":null,\"predecessors\":null");
        Bad(",\"previous\":null", "");
        Bad("\"X\"", "\"\\ud800\"");
        Bad("\"X\"", "\"\\udc00\"");
        Bad("monad.computation.v1", "monad.computation.v2");
        Bad("monad.computation.v1", "monad.computation.v3");
        Bad("\"roots\":[1]", "\"roots\":[1],");
        Bad("\"steps\":", "/*hidden*/\"steps\":");
        Bad("\"exports\":[", "\"exports\":[null,");
        Bad("\"steps\":[", "\"steps\":[null,");
        Bad("\"name\":\"F\"", "\"name\":null");
        var bytes = Encoding.UTF8.GetBytes(minimal);
        // A valid start or even the last completed step is not a full document.
        for (int length = 0; length < bytes.Length; length++)
        {
            Reject(bytes[..length], "truncated document");
            rejected++;
        }
        bytes[Array.IndexOf(bytes, (byte)'X')] = 0xff;
        Reject(bytes, "invalid UTF-8");
        rejected++;

        void BadWrite(ImmutableArray<NamedPlan> exports)
        {
            try { PlanDocument.Write(exports); }
            catch (InvalidDataException) { rejected++; return; }
            throw new InvalidOperationException("Invalid plan accepted by writer.");
        }
        BadWrite([]);
        BadWrite([unit, unit]);
        BadWrite([unit with { Name = "\ud800" }]);
        // A producer can execute a plan without writing it. Activity identifiers
        // must be rejected at construction, before a writer can replace them.
        void BadIdentifier(ImmutableArray<Activity> activities, int offset)
        {
            try { Plan.Create(activities, activities.Length); }
            catch (InvalidDataException error) when (error.InnerException is EncoderFallbackException invalid &&
                invalid.Index == offset)
            {
                rejected++;
                return;
            }
            throw new InvalidOperationException("Invalid identifier accepted by plan constructor.");
        }
        BadIdentifier([apply with { Name = "\udc00" }], 0);
        BadIdentifier([apply with { Type = "a\ud800x" }], 1);
        Activity Ordered(int id, string key) => apply with { Id = id, Effect = Effect.Ordered, Resource = key };
        // Replacing an unmatched surrogate would silently merge two resources.
        BadIdentifier([Ordered(1, "\ud800"), Ordered(2, "\ufffd")], 0);
        BadIdentifier([Ordered(1, "\ufffd"), Ordered(2, "\ud83c\udf31\udc00")], 2);
        RoundTrip([new("F🌱", Plan.Create([Ordered(1, "🌱"), Ordered(2, "\ufffd")], 2))]);
        var many = Enumerable.Range(1, 64).Select(id => unit with { Name = $"F{id}" }).ToImmutableArray();
        RoundTrip(many);
        BadWrite(many.Add(unit));
        return rejected;
    }
}
