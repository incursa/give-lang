// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text;
using Monad.Compiler;
using Monad.Computation;

namespace StreamPlanChecks;

internal static class Program
{
    private static void Main()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Rules", "Encode.msproj.json");
        var project = LibraryProject.Load(path);
        Check(project.Diagnostics.IsEmpty, string.Join(", ", project.Diagnostics));
        var body = Compile(project, project.Tree);
        Check(body.Roots.SequenceEqual([9, 3]), "Unexpected compiler roots.");
        CheckRoles(body, true, 2, 3);
        var wire = PlanDocument.Write([new("Encode", body)]);
        CheckRoles(PlanDocument.Read(Encoding.UTF8.GetBytes(wire)).Single().Plan, true, 2, 3);

        var inverted = project.Tree.SourceText.Text.Replace("return 0; } else { return 1;", "return 1; } else { return 0;");
        CheckRoles(Compile(project, SyntaxTree.ParseText(inverted)), false, 2, 3);
        var serial = Compile(project, SyntaxTree.ParseText("serial " + project.Tree.SourceText.Text));
        Reject(serial, "serial compiler body");

        // Independent construction with different host names, no source and
        // unguarded literals ahead of both operations. Do not infer slot order.
        var direct = Direct();
        Parity.Verify(project, direct);
        CheckRoles(direct, false, 4, 5);
        CheckRoles(Plan.Create([.. direct.Steps.Select(s => s.Activity.Id switch
        {
            2 => s.Activity with { Literal = 0 },
            3 => s.Activity with { Literal = 1 },
            _ => s.Activity
        })], 9), true, 4, 5);
        int mutations = Mutations(body) + Mutations(direct);
        Console.WriteLine($"PASS compiled Encode, plan round trip, both tag polarities, source-free plans, serial rejection and {mutations} rejected valid-plan mutations.");
    }

    private static Plan Compile(LibraryProject project, SyntaxTree tree)
    {
        var bound = DataCompiler.AnalyzeLibrary(tree, project.Exports, project.ClrImports);
        Check(bound.Diagnostics.IsEmpty, string.Join(", ", bound.Diagnostics));
        return LibraryPlanning.Create(bound.Functions.Single());
    }

    private static Plan Direct() => Plan.Create([
        new(1, Form.Argument, "source", "bytes", [], [], [], Literal: 0),
        new(2, Form.Constant, "yes", "int", [], [], [], Literal: 1),
        new(3, Form.Constant, "no", "int", [], [], [], Literal: 0),
        new(4, Form.Apply, "host.Key", "bytes", [1], [], []),
        new(5, Form.Apply, "host.Mark", "int", [4], [], [], Effect.Ordered, "state"),
        new(6, Form.Select, "choose", "int", [5, 2, 3], [], []),
        new(7, Form.Apply, "host.Filter", "bytes", [1], [6], []),
        new(8, Form.Select, "choose", "bytes", [6, 7, 4], [], []),
        new(9, Form.Apply, "host.Send", "int", [6, 8], [], [], Effect.Ordered, "sink")
    ], 9);

    private static void CheckRoles(Plan body, bool invert, int project, int decide)
    {
        var stream = StreamPlan.Create(body);
        Check(ReferenceEquals(body, stream.Body) && stream.Project == project && stream.Decide == decide &&
            stream.Tag == 6 && stream.Transform == 7 && stream.Payload == 8 && stream.Commit == 9 &&
            stream.Invert == invert, "Incorrect stream roles.");
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static void Reject(Plan plan, string label)
    {
        try { StreamPlan.Create(plan); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException($"Unexpectedly accepted {label}.");
    }

    private static int Mutations(Plan body)
    {
        int count = 0;
        var nodes = body.Steps.Select(s => s.Activity).ToImmutableArray();
        void Invalid(ImmutableArray<Activity> changed, string label, int result = 9)
        {
            // Construct outside Reject. A malformed Plan is not a stream rejection.
            var plan = Plan.Create(changed, result);
            Reject(plan, label);
            count++;
        }

        Invalid(nodes.RemoveAt(8), "missing commit", 8);
        Invalid(nodes.Add(new(10, Form.Constant, "Extra", "int", [], [], [], Literal: 0)), "dead step");
        Invalid(nodes, "non-commit result", 6);
        Invalid(nodes.SetItem(0, nodes[0] with { Type = "text" }), "wrong input type");
        Invalid(nodes.SetItem(8, nodes[8] with { Type = "bytes" }), "wrong return type");
        Invalid(nodes.SetItem(6, nodes[6] with { Guards = [] }), "eager transform");
        Invalid(nodes.SetItem(7, nodes[7] with { Inputs = [6, 1, 1] }), "unrelated transform");
        Invalid(nodes.SetItem(6, nodes[6] with { Guards = [-6] })
            .SetItem(7, nodes[7] with { Inputs = [6, nodes[7].Inputs[2], 7] }), "negative transform");
        var decide = nodes[nodes[5].Inputs[0] - 1];
        Invalid(nodes.SetItem(6, nodes[6] with { Name = nodes[decide.Inputs[0] - 1].Name }), "reused provider");
        Invalid(nodes.SetItem(8, nodes[8] with { Resource = decide.Resource }), "aliased resources");
        Invalid(nodes.SetItem(decide.Id - 1, decide with { Type = "bytes" }), "wrong predicate type");
        foreach (var a in nodes)
        {
            void Change(Activity replacement, string label) =>
                Invalid(nodes.SetItem(a.Id - 1, replacement), $"{a.Id}: {label}");
            if (a.Id > 1) Change(a with { After = [1] }, "success gate");
            if (a.Form == Form.Constant)
            {
                Change(a with { Literal = 2 }, "nonbinary tag");
                Change(a with { Literal = 1 - a.Literal }, "equal tag literals");
            }
            if (a.Form == Form.Apply)
            {
                Change(a with { Name = "Other" }, "non-host operation");
                Change(a with { Name = "host." }, "missing operation");
                Change(a with { Inputs = a.Inputs.Add(1) }, "extra argument");
                Change(a with { Inputs = [] }, "missing arguments");
                Change(a with { Effect = Effect.Read, Resource = null }, "read effect");
                if (a.Effect == Effect.Ordered)
                {
                    Change(a with { Groups = ["cursor"] }, "grouped resource");
                    Change(a with { Effect = Effect.Pure, Resource = null }, "lost order");
                }
                else Change(a with { Effect = Effect.Ordered, Resource = "extra" }, "unexpected order");
            }

            // Try every earlier input slot. Some rewires are already invalid
            // at the generic plan layer because they escape a signed guard.
            for (int i = 0; i < a.Inputs.Length; i++)
            for (int id = 1; id < a.Id; id++)
            {
                if (id == a.Inputs[i]) continue;
                var changed = a with { Inputs = a.Inputs.SetItem(i, id) };
                Plan rewired;
                try { rewired = Plan.Create(nodes.SetItem(a.Id - 1, changed), 9); }
                catch (InvalidDataException) { continue; }
                Reject(rewired, $"slot {a.Id}, input {i} changed to {id}");
                count++;
            }
        }
        return count;
    }
}
