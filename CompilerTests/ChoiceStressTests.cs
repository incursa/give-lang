// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;

namespace Monad.Compiler;

/// <summary>Check typed terminal choices against explicit outcomes and all schedules of small graphs.</summary>
public static class ChoiceStressTests
{
    private const string Sample =
        "int main(){var number=1;var second=read(remote);var answer=Decide(number,second);return answer;} " +
        "int Decide(int number,int second){if (number < 10) { return 1; } else { var validated=check(second); return validated; }}";

    public static void Test()
    {
        Boundaries();
        Forwarding();
        GuardedEffects();
        SerialPermission();
        Edits();
        Profiles();
    }

    private static void Boundaries()
    {
        const string read = "main/second";
        const string check = "main/answer/validated";
        var original = SyntaxTree.ParseText(Sample, "decision.msf");
        int at = Sample.IndexOf("=1;", StringComparison.Ordinal) + 1;
        foreach (int number in new[] { int.MinValue, -1, 0, 1, 9, 10, 11, int.MaxValue })
        {
            var tree = original.WithChanges([new(new(at, 1), number.ToString(CultureInfo.InvariantCulture))]);
            var emit = Compile(tree);
            var graph = emit.Graph!;
            var less = graph.Nodes.Single(n => n.Op == "less");
            var select = graph.Nodes.Single(n => n.Op == "select");
            Require(select.Inputs.Length == 3 && select.Inputs[0] == less.Id && select.Inputs[2] == check &&
                select.Guards.Length == 0, "wrong comparison or branch producer");
            bool takeFirst = number < 10;
            var held = Simulator.Pause(graph, [], [read]);
            Require(held.Observation.Effects.Length == 0 && held.Observation.Failures.Length == 0 &&
                (takeFirst ? held.Observation.Values["result"] == 1 : held.Observation.Values.Count == 0),
                "held read changed readiness of the wrong arm");
            foreach (bool fault in new[] { false, true })
            {
                Failure[] failures = fault ? [new(read, "injected")] : takeFirst ? [] : [new(check, "validation")];
                var expected = new Observation(takeFirst ? new() { ["result"] = 1 } : [],
                    [new(read, "remote", "read", fault ? null : 0, fault ? "injected" : null)], failures, []);
                bool early = false;
                Explore(emit, fault ? [read] : [], expected, run =>
                {
                    var comparison = run.Trace.Single(f => f.Id == less.Id);
                    Require(comparison.Value == (takeFirst ? 1 : 0), "less must yield signed Int32 comparison as 0 or 1");
                    if (!takeFirst) return;
                    Require(run.Trace.Single(f => f.Id == check).State == "skipped", "inactive check was evaluated");
                    int publication = Array.FindIndex(run.Trace, f => f.Id == select.Id && f.Value == 1);
                    early |= publication >= 0 && publication < Array.FindIndex(run.Trace, f => f.Id == read) &&
                        publication < Array.FindIndex(run.Trace, f => f.Id == check);
                });
                if (takeFirst) Require(early, "choice waited for the unused argument or dormant check");
            }
        }
        Require(original.ToFullString() == Sample, "boundary edits changed the original");

        // Opposite extremes expose comparisons implemented by overflowing subtraction.
        int[] extremes = [int.MinValue, -1, 0, int.MaxValue];
        foreach (int left in extremes)
        foreach (int right in extremes)
        {
            string text = FormattableString.Invariant(
                $"int main(){{var __less={left};if(__less < {right}){{return -2147483648;}}else{{return 2147483647;}}}}");
            int value = left < right ? int.MinValue : int.MaxValue;
            Explore(Compile(SyntaxTree.ParseText(text)), [], new(new() { ["result"] = value }, [], [], []));
            string dynamicLimit = FormattableString.Invariant(
                $"int main(){{var n={left};var bound={right};if(n < bound){{return -2147483648;}}else{{return 2147483647;}}}}");
            Explore(Compile(SyntaxTree.ParseText(dynamicLimit)), [], new(new() { ["result"] = value }, [], [], []));
        }
    }

    private static void Forwarding()
    {
        // Neither reference is local to the choice. The unused producer really executes and fails.
        foreach (bool first in new[] { true, false })
        {
            string text = "int main(){var flag=" + (first ? "-1" : "0") + ";var good=7;var bad=fail();" +
                (first ? "if(flag){return good;}else{return bad;}}" : "if(flag){return bad;}else{return good;}}");
            var emit = Compile(SyntaxTree.ParseText(text));
            string select = emit.Graph!.Nodes.Single(n => n.Op == "select").Id;
            bool before = false, after = false;
            Explore(emit, [], new(new() { ["result"] = 7 }, [], [new("main/bad", "explicit")], []), run =>
            {
                int failure = Array.FindIndex(run.Trace, f => f.Id == "main/bad");
                int publication = Array.FindIndex(run.Trace, f => f.Id == select);
                before |= publication < failure;
                after |= publication > failure;
            });
            Require(before && after, "nonselected pending or failed input constrained selection");
        }
    }

    private static void GuardedEffects()
    {
        const string text = """
            int main(){var flag=1;var n=23;
                if(flag){var yes=write(left,n);return yes;}
                else{var no=write(right,n);return no;}}
            """;
        foreach (string flag in new[] { "1", "0", "fail()" })
        {
            var emit = Compile(SyntaxTree.ParseText(text.Replace("flag=1", "flag=" + flag)));
            var graph = emit.Graph!;
            var left = graph.Nodes.Single(n => n.Resource == "left");
            var right = graph.Nodes.Single(n => n.Resource == "right");
            Require(left.Guards is [{ Id: "main/flag", Nonzero: true }] &&
                right.Guards is [{ Id: "main/flag", Nonzero: false }], "wrong arm guards");
            foreach (var faults in Validation.FaultSets(graph, 2))
            {
                if (flag == "fail()")
                {
                    Explore(emit, faults, new([], [], [new("main/flag", "explicit")], []));
                    continue;
                }
                var active = flag == "1" ? left : right;
                bool fail = faults.Contains(active.Id);
                Explore(emit, faults, new(fail ? [] : new() { ["result"] = 23 },
                    [new(active.Id, active.Resource!, "write", fail ? null : 23, fail ? "injected" : null)],
                    fail ? [new(active.Id, "injected")] : [], fail ? [] : new() { [active.Resource!] = 23 }));
            }
        }
    }

    private static void SerialPermission()
    {
        const string text = """
            int main(){var n=8;var x=Pick(n);var save=write(log,x);return save;}
            int Pick(int n){if(n){var lost=fail();return n;}else{return n;}}
            """;
        // The selected arm can publish n. Its failed statement still prevents whole-call success.
        foreach (bool serial in new[] { false, true })
        {
            var emit = Compile(SyntaxTree.ParseText((serial ? "serial " : "") + text));
            string lost = emit.Graph!.Nodes.Single(n => n.Op == "fail").Id;
            Explore(emit, [], new(serial ? [] : new() { ["result"] = 8 },
                serial ? [] : [new("main/save", "log", "write", 8, null)],
                [new(lost, "explicit")], serial ? [] : new() { ["log"] = 8 }));
        }

        const string disabled = """
            serial int main(){var n=8;var stop=fail();var x=Pick(n);return x;}
            int Pick(int n){if(n){return n;}else{return n;}}
            """;
        Explore(Compile(SyntaxTree.ParseText(disabled)), [], new([], [], [new("main/stop", "explicit")], []));
    }

    private static void Edits()
    {
        var original = SyntaxTree.ParseText(Sample, "decision.msf");
        var baseline = Compile(original).Graph!;
        foreach (var (from, to) in new (string, string)[]
        {
            ("number < 10", "number < "), ("<", "<<"), ("<", "\ud800"),
            ("if (", "if "), ("10)", "10"), ("return 1;", "return ;"),
            ("return 1;", "return 1"), ("else", ""), ("return validated;", ""),
            ("return validated;", "return missing;"), ("return 1;", "return validated;"),
            ("return validated; }", "return validated; } var after=1;"),
            ("< 10", "< 2147483648"), ("return 1;", "return -2147483649;")
        })
        {
            int at = Sample.IndexOf(from, StringComparison.Ordinal);
            var broken = original.WithChanges([new(new(at, from.Length), to)]);
            Reject(broken);
            var repaired = broken.WithChanges([new(new(at, to.Length), from)]);
            Require(repaired.ToFullString() == Sample && Validation.SameGraph(Compile(repaired).Graph!, baseline),
                $"repair changed graph after editing '{from}'");
        }

        // Every proper prefix either has incomplete syntax or lacks a complete Decide definition.
        for (int end = 0; end < Sample.Length; end++)
            Reject(original.WithChanges([new(new(end, Sample.Length - end), "")]));
        var spaced = Sample.Replace("<", "/*\ud800*/\r\n<// threshold\n");
        Require(Validation.SameGraph(Compile(SyntaxTree.ParseText(spaced)).Graph!, baseline),
            "trivia changed comparison");
    }

    private static void Profiles()
    {
        const string nominal = """
            type OrderId(int);
            type UserId(int);
            int main(){var n=1;var o=OrderId(n);var u=UserId(n);var x=Pick(n,o,u);var raw=value(x);return raw;}
            OrderId Pick(int flag,OrderId order,UserId user){if(flag){return order;}else{return order;}}
            """;
        Explore(Compile(SyntaxTree.ParseText(nominal)), [], new(new() { ["result"] = 1 }, [], [], []));
        Reject(SyntaxTree.ParseText(nominal.Replace("else{return order;", "else{return user;")), binding: true);
        Reject(SyntaxTree.ParseText(nominal.Replace("else{return order;", "else{return 0;")), binding: true);
        Reject(SyntaxTree.ParseText(nominal.Replace("if(flag)", "if(order)")), binding: true);
        Reject(SyntaxTree.ParseText(nominal.Replace("if(flag)", "if(order < 10)")), binding: true);
        Reject(SyntaxTree.ParseText(nominal.Replace("return order;}else", "return flag;}else")), binding: true);
        Reject(SyntaxTree.ParseText("int main(){var f=1;if(f){var a=1;return a;}else{return a;}}"), binding: true);
        Reject(SyntaxTree.ParseText("int main(){var f=0;if(f){return b;}else{var b=1;return b;}}"), binding: true);
        Reject(SyntaxTree.ParseText("fn main(){let f=1;if(f){return f;}else{return f;}}"));
        Reject(SyntaxTree.ParseText("int main(){var f=1;if(f){return f;}return f;}"));

        // Project a record through a reordered view, keeping user names that may resemble generated temporaries.
        const string projection = """
            shape Pair { int Flag; int Value; }
            record Data { int Value; int Flag; }
            int main(){var a=17;var b=-1;var d=Data(a,b);var result=Pick(d);return result;}
            int Pick(Pair __choice){if(__choice.Flag < 0){return __choice.Value;}else{return 0;}}
            """;
        Explore(Compile(SyntaxTree.ParseText(projection)), [], new(new() { ["result"] = 17 }, [], [], []));

        // Labeled conditionals remain statements in both existing profiles.
        const string typed = "int main(){var f=1;if route(f){var x=check(f);}else{var y=fail();}return f;}";
        const string legacy = "fn main(){let f=1;if route(f){let x=check(f);}else{let y=fail();}return{result=f};}";
        var old = Compile(SyntaxTree.ParseText(legacy));
        var current = Compile(SyntaxTree.ParseText(typed));
        Require(Validation.SameGraph(old.Graph!, current.Graph!) && current.Graph!.Nodes.All(n => n.Op != "select"),
            "labeled conditional changed meaning");
        Explore(current, [], new(new() { ["result"] = 1 }, [], [], []));
    }

    private static EmitResult Compile(SyntaxTree tree)
    {
        var emit = new Compilation(tree).Emit();
        if (!emit.Success)
            throw new InvalidOperationException($"Rejected {tree.ToFullString()} with {string.Join(", ", emit.Diagnostics)}");
        Require(tree.ToFullString() == tree.SourceText.Text && SemanticModel.Create(tree).Diagnostics.IsEmpty,
            "lossy source or semantic model disagreement");
        Validation.CheckTranslation(Frontend.Parse(Format.Json(emit.Source!)), emit.Graph!);
        return emit;
    }

    private static void Reject(SyntaxTree tree, bool binding = false)
    {
        var emit = new Compilation(tree).Emit();
        string text = tree.SourceText.Text;
        if (emit.Source != null || emit.Graph != null || emit.Diagnostics.IsEmpty ||
            (binding && !emit.Diagnostics.Any(d => d.Code.StartsWith("MS3", StringComparison.Ordinal))))
            throw new InvalidOperationException($"Expected {(binding ? "binding " : "")}error for {text}");
        Require(tree.ToFullString() == text && emit.Diagnostics.All(d => d.Span.End <= text.Length) &&
            tree.MissingTokens.All(t => t.IsMissing && t.Span.Length == 0 && t.Span.Start <= text.Length),
            "invalid choice recovery");
    }

    private static void Explore(EmitResult emit, string[] faults, Observation expected, Action<Run>? inspect = null)
    {
        var reference = Reference.Evaluate(emit.Source!, faults);
        if (!Compare.Equal(expected, reference))
            throw new InvalidOperationException($"Expected {Format.Json(expected)}, reference produced {Format.Json(reference)}");
        bool complete = Simulator.Visit(emit.Graph!, faults, 10000, run =>
        {
            if (!Compare.Equal(expected, run.Observation))
                throw new InvalidOperationException($"Choice mismatch with faults [{string.Join(',', faults)}]: {Format.Json(run)}");
            inspect?.Invoke(run);
            return true;
        });
        Require(complete, "choice schedule exploration truncated");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
