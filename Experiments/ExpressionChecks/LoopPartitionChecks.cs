// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class LoopPartitionChecks
{
    static void Check(bool value, string issue)
    {
        if (!value) throw new Exception("Loop partition: " + issue);
    }

    static void Refuses<T>(Func<object> run) where T : Exception
    {
        try { run(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    static (TransformPlan, ApplicationSites) Build(string text)
    {
        var tree = SyntaxTree.ParseGiveText(new SourceText(text, "Counter.gv"));
        var analysis = DataCompiler.ObserveApplication(tree, out var sites);
        if (analysis.Transform is not { } plan || !analysis.Diagnostics.IsEmpty)
            throw new Exception("Expected a retained transform. " + string.Join("\n", analysis.Diagnostics));
        Check(DataCompiler.AnalyzeGive(tree).Transform!.Write().SequenceEqual(plan.Write()), "observation changed plan");
        return (plan, sites);
    }

    static EntryRunner Reopen(TransformPlan original, int? calls = null)
    {
        var plan = TransformPlan.Read(original.Write());
        return new EntryRunner(plan.Package.Link([plan.Name], [])[plan.Name],
            (_, _) => throw new Exception("Unexpected host operation"), null, 0, calls);
    }

    public static void Run()
    {
        foreach (int count in new[] { 130, 260 })
        {
            string increments = string.Concat(Enumerable.Repeat("total = total + 1;\n", count));
            string source = $$"""
                string main(int n) {
                    var total = 0;
                    for (var i = 0; i < 4; i++) {
                        if (i == 1) { continue; }
                        if (i == 3) { break; }
                        if (n != 0) {
                            {{increments}}
                            total = total + (12 / (n - 1)) + (2147483647 + n);
                        }
                    }
                    return FormatInt(total);
                }
                """;
            var (plan, sites) = Build(source);
            int calls = 0, movedAdds = 0;
            var incrementsSeen = new HashSet<TextSpan>();
            foreach (var def in plan.Package.Definitions)
            {
                var steps = def.Plan.Steps;
                Check(steps.Length <= Plan.MaxActivities, "plan size");
                var locations = sites.For(def.Plan);
                Check(locations.Count == steps.Length, "origin table " + def.Name);
                foreach (var step in steps)
                {
                    var op = step.Activity;
                    var span = locations[op.Id - 1];
                    if (op.Name.Contains(".Part.P", StringComparison.Ordinal))
                    {
                        calls++;
                        Check(span == default, "synthesized call claimed a source expression");
                    }
                    if (op.Name == "Add")
                    {
                        Check(span.Length > 0 && source.Substring(span.Start, span.Length).Contains('+'), "wrong Add origin");
                        Check(incrementsSeen.Add(span), "two different additions mapped to the same origin");
                        if (def.Name.Contains(".Part.P", StringComparison.Ordinal)) movedAdds++;
                    }
                }
            }
            Check(calls > 0 && movedAdds > 0, "unexpected split");
            Check(incrementsSeen.Count == count + 3, "a source addition disappeared");
            foreach (bool prepared in new[] { false, true })
            {
                var runner = Reopen(plan);
                object Run(int n, int visits = 4) => prepared
                    ? runner.Run([n], default, new(visits)) : runner.RunChecked([n], default, new(visits));
                Check(Run(0).Equals("0"), "dormant arm");
                Check(Run(-2147483647).Equals((2 * count).ToString()), "continue/break");
                Refuses<DivideByZeroException>(() => Run(1));
                Refuses<OverflowException>(() => Run(2));
                Refuses<IterationLimitException>(() => Run(0, 3));
                runner = Reopen(plan, 1);
                Refuses<EntryCallLimitException>(() => Run(-2147483647));
            }
        }

        // A provider call cannot cross the new boundary, even with enough
        // independent arithmetic to make a useful private plan.
        string wide = string.Concat(Enumerable.Repeat("total = total + 1;\n", 145));
        {
            var retained = new GivePackage([new SourceText($$"""
                namespace Host;
                read int Fetch(int x);
                public int main(int n) {
                    var total = 0;
                    for (var i = 0; i < n; i++) {
                        total = total + Fetch(i);
                        {{wide}}
                    }
                    return total;
                }
                """, "Host.gv")]).Model;
            var step = EntryPackage.Read(retained.Write()).Definitions.Single(d =>
                d.Plan.Steps.Any(s => s.Activity.Name.EndsWith(".Fetch", StringComparison.Ordinal)));
            Check(step.Plan.Steps.Length > Plan.MaxActivities &&
                step.Plan.Steps[^1].Activity.Name is "IterationResult" or "BlockResult", "Split an effectful loop");
        }

        var small = new GivePackage([new SourceText("""
            namespace Visits;
            public string main(int n) {
                var total = 0;
                for (var i = 0; i < n; i++) { total = total + 1; }
                return FormatInt(total);
            }
            """, "Visits.gv")]).Model;
        Check(!small.Definitions.Any(d => d.Name.Contains(".Part.P", StringComparison.Ordinal)), "small loop split");
        var counter = new EntryRunner(small.Link(["Visits.main"], [])["Visits.main"], (_, _) => throw new Exception());
        Check(counter.RunChecked([65537], default, new(65537)).Equals("65537"), "checked visit 65537");
        Refuses<IterationLimitException>(() => counter.Run([65537], default, new(65536)));
        Check(counter.Run([65537], default, new(65537)).Equals("65537"), "fresh prepared quota");
        Console.WriteLine("PASS retained loop splits, operation origins, ordered faults, call limits and 65,537 visits");
    }
}
