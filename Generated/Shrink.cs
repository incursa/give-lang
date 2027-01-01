// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad;

public static partial class GeneratedChecks
{
    // Keep the same script, violation category and occurrence. Re-explore after
    // each edit since a smaller graph need not admit the old schedule.
    private static Finding Shrink(Finding first, Mutation mutation)
    {
        var current = first;
        while (true)
        {
            Finding? smaller = null;
            foreach (var candidate in Edits(current.Witness.Source))
            {
                Source source;
                try { source = Frontend.Parse(Format.Json(candidate)); }
                catch (InvalidDataException) { continue; } // dangling or out of scope
                var graph = Validation.Compile(source);
                if (graph.Nodes.Length > 6) continue;
                var edited = Mutate(graph, mutation);
                if (edited == null) continue;
                string[] faults = first.Witness.Faults;
                if (faults.Any(id => !edited.Nodes.Any(n => n.Id == id && n.Resource != null))) continue;
                Verifier.Verify(edited);
                smaller = Script(source, edited, faults, new(), first.Issue);
                if (smaller != null) break;
            }
            if (smaller == null) return current;
            current = smaller;
        }
    }

    private static IEnumerable<Source> Edits(Source source)
    {
        for (int i = 0; i < source.Functions.Length; i++)
        {
            var function = source.Functions[i];
            Source Replace(Function updated) => new(With(source.Functions, i, updated));
            if (function.Name != "main")
                yield return new(Without(source.Functions, i));

            // A strict move to an earlier binding, or deletion, guarantees progress.
            // The real frontend checks visibility, including isolated branch scopes.
            var names = new List<string>(function.Parameters);
            foreach (var body in EditBody(function.Body))
                yield return Replace(function with { Body = body });
            foreach (var (port, reference) in function.Returns)
                foreach (string earlier in Earlier(reference))
                    yield return Replace(function with { Returns = new(function.Returns) { [port] = earlier } });

            IEnumerable<string> Earlier(string reference) => names.TakeWhile(n => n != reference);
            IEnumerable<Step[]> EditBody(Step[] steps)
            {
                for (int j = 0; j < steps.Length; j++)
                {
                    yield return Without(steps, j);
                    var step = steps[j];
                    if (step.Args is { } args)
                        for (int k = 0; k < args.Length; k++)
                            foreach (string earlier in Earlier(args[k]))
                                yield return With(steps, j, step with { Args = With(args, k, earlier) });
                    if (step.Body != null)
                        foreach (var body in EditBody(step.Body))
                            yield return With(steps, j, step with { Body = body });
                    if (step.Else != null)
                        foreach (var arm in EditBody(step.Else))
                            yield return With(steps, j, step with { Else = arm });
                    if (step.Function != null)
                    {
                        var callee = source.Functions.Single(f => f.Name == step.Function);
                        names.AddRange(callee.Returns.Keys.Select(p => $"{step.Id}.{p}"));
                    }
                    else if (step.Body == null) names.Add(step.Id);
                }
            }
        }

        static T[] With<T>(T[] items, int index, T replacement) =>
            [.. items[..index], replacement, .. items[(index + 1)..]];
        static T[] Without<T>(T[] items, int index) => [.. items[..index], .. items[(index + 1)..]];
    }
}
