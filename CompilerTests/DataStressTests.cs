// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;

namespace Monad.Compiler;

public static class DataStressTests
{
    public static void Test()
    {
        Profiles();
        Edits();
        GuardedAliases();
        Serial();
        Expansion();
    }

    private static void Profiles()
    {
        // New operations must not reserve names in the existing profiles.
        var legacy = SyntaxTree.ParseText("text main(text source){var x=Count(source);return x;}" +
            "text Count(text item){return item;}");
        Require(TextCompiler.Analyze(legacy).Plan is { Steps.IsEmpty: true, Result: 0 },
            "A data operation became reserved in the text compiler");
        Bad(legacy, "MS5103");
        var integer = SyntaxTree.ParseText("int main(){var x=Length();return x;}int Length(){return 7;}");
        Require(new Compilation(integer).Emit().Success, "A data operation became reserved in the integer compiler");
        Bad(integer, "MS5102");
    }

    private static void Edits()
    {
        const string text = "/* 🍀 */\r\ntext main(text source){var a=Measure(source);var b=Measure(source);" +
            "var sum=a+b;var output=FormatInt(sum);return output;}\r" +
            "int Measure(text data){var raw=Utf8(data);var count=ByteCount(raw);return count;}";
        var original = SyntaxTree.ParseText(text, "measure.msf");
        var graph = Good(original);
        int leaf = text.IndexOf("ByteCount(raw)", StringComparison.Ordinal);
        var occurrences = graph.Nodes.Where(n => n.Op == "ByteCount").ToArray();
        Require(occurrences.Length == 2 && occurrences.All(n => n.Span == new TextSpan(leaf, "ByteCount(raw)".Length)),
            "Repeated helper lost its leaf span");
        int first = text.IndexOf("Measure(source)", StringComparison.Ordinal);
        int second = text.LastIndexOf("Measure(source)", StringComparison.Ordinal);
        Require(occurrences.Select(n => n.CallSites.Single().Start).Order().SequenceEqual([first, second]),
            "Same-line invocations lost their distinct columns");

        int pair = text.IndexOf("🍀", StringComparison.Ordinal);
        foreach (int offset in new[] { pair, pair + 1 })
        {
            var split = original.WithChanges([new(new(offset, 1), "")]);
            Require(split.Diagnostics.IsEmpty && Bad(split).Diagnostics.Any(d => d.Span == new TextSpan(pair, 1)),
                "Isolated surrogate in trivia was not diagnosed at its UTF-16 offset");
        }

        string[] changes = ["", "Measure(", "Measure(source,", "Measure(💥)", "source.", "/*", "(a+",
            new string('(', 256) + "1", "Measure(b)", "Length(a)", "ReadText(output.rate)", "2147483648"];
        string expected = Format.Json(graph);
        Parallel.ForEach(changes, replacement =>
        {
            var edit = original.WithChanges([new(new(first, "Measure(source)".Length), replacement)]);
            string changed = text[..first] + replacement + text[(first + "Measure(source)".Length)..];
            var broken = Bad(edit);
            Require(edit.ToFullString() == changed &&
                broken.Diagnostics.SequenceEqual(Bad(SyntaxTree.ParseText(changed)).Diagnostics),
                $"Inconsistent recovery after '{replacement}'");
            var repaired = edit.WithChanges([new(new(first, replacement.Length), "Measure(source)")]);
            Require(repaired.ToFullString() == text && Format.Json(Good(repaired)) == expected,
                $"Repair changed graph after '{replacement}'");
        });
        Require(Format.Json(Good(original)) == expected, "An edit changed the shared snapshot");

        // A failed binding can have a placeholder slot even when the function
        // has no parameters and emitted no steps. Measuring it used to throw.
        Bad(SyntaxTree.ParseText("text main(){return missing;}"), "MS5105");
        Bad(SyntaxTree.ParseText(text + "text Bad(){return missing;}"), "MS5105");
        Bad(SyntaxTree.ParseText(text + "text Bad(){var v=ReadText(bad);return v;}"), "MS5115");

        foreach (string declaration in new[]
        {
            "text Bad(text s){var x=ReadText(rate);return x;}",
            "text Bad(text s){var x=ReadText(output.rate);return x;}",
            "text Bad(text s){var x=ReadText(input.rate,s);return x;}",
            "text Bad(text s){var x=Count(s);return s;}",
            "text Bad(text s){var x=Utf8(s);var y=Length(x);return s;}",
            "text Bad(text s){var n=Length(s);if(n){return s;}else{return n;}}",
            "text Bad(text s){var n=Length(s);if(n){var y=s;return y;}else{return y;}}"
        })
            Bad(SyntaxTree.ParseText(text + declaration));
    }

    private static void GuardedAliases()
    {
        // Two formal predicates can point at the same slot. Check the active
        // path whether lowering shares the slot or copies it for a fresh guard.
        foreach (string alias in new[] { "n", "0", "-7" })
        {
            string text = $$"""
                text main(text source){
                    var n=ParseInt(source);var alias={{alias}};var value=Outer(n,alias,source);return value;
                }
                text Outer(int test,int other,text raw){
                    if(test){var t=Inner(other,raw);return t;}
                    else{var f=ReadText(input.outer);return f;}
                }
                text Inner(int flag,text raw){
                    if(flag){return raw;}
                    else{var missed=ReadText(input.inner);return missed;}
                }
                """;
            var graph = Good(SyntaxTree.ParseText(text));
            var read = graph.Nodes.Single(n => n.Resource == "inner");
            Require(read.Guards.Length == 2 && read.Guards[0] > 0 && read.Guards[1] < 0 &&
                read.CallSites.Select(s => text.Substring(s.Start, s.Length))
                    .SequenceEqual(["Outer(n,alias,source)", "Inner(other,raw)"]),
                "Nested read lost guard polarity or caller order");

            foreach (string input in new[] { "-3", "0", "4" })
            {
                string expected = input == "0" ? "outer" : alias == "0" ? "inner" : input;
                CheckPath(graph, input, expected);
            }
        }
    }

    // Evaluate only this fixture's primitive operations. Disabled slots stay
    // null so a Select that reads the wrong arm cannot pass as a default value.
    private static void CheckPath(DataGraph graph, string input, string expected)
    {
        var slots = new object?[graph.Nodes.Length + 1];
        slots[0] = input;
        var reads = new List<string>();
        foreach (var node in graph.Nodes)
        {
            if (node.Guards.Any(g => slots[Math.Abs(g)] is not int value || (value != 0) != (g > 0))) continue;
            object Operand(int i) => slots[node.Inputs[i]] ?? throw new InvalidOperationException("Disabled input");
            if (node.Op == "ReadText") reads.Add(node.Resource!);
            slots[node.Id] = node.Op switch
            {
                "ParseInt" => int.Parse((string)Operand(0), CultureInfo.InvariantCulture),
                "Const" => node.Literal,
                "Copy" => Operand(0),
                "ReadText" => node.Resource,
                "Select" => Operand((int)Operand(0) != 0 ? 1 : 2),
                _ => throw new InvalidOperationException($"Unexpected path operation {node.Op}")
            };
        }
        Require(Equals(slots[graph.Result], expected) && reads.SequenceEqual(expected == input ? [] : new[] { expected }),
            $"Expected {expected} for input {input}, got {slots[graph.Result]} and reads {string.Join(",", reads)}");
    }

    private static void Serial()
    {
        const string source = """
            text main(text source){
                var start=ReadText(input.first);var value=Pair(source);
                var finish=ReadText(input.last);return value;
            }
            text Pair(text raw){var a=ParseInt(raw);var b=Length(raw);return raw;}
            """;
        var plain = Good(SyntaxTree.ParseText(source));
        Require(plain.Result == 0 && plain.Nodes.All(n => n.After.IsEmpty), "Implicit serial barrier on an alias");

        const string region = """
            text main(text source){
                serial group {
                    var start=ReadText(input.first);
                    par pair {var a=ParseInt(source);var b=Length(source);}
                    var finish=ReadText(input.last);
                }
                return source;
            }
            """;
        foreach (string program in new[] { "serial " + source, region })
        {
            var serial = Good(SyntaxTree.ParseText(program));
            var first = serial.Nodes.Single(n => n.Resource == "first");
            var last = serial.Nodes.Single(n => n.Resource == "last");
            var parse = serial.Nodes.Single(n => n.Op == "ParseInt");
            var length = serial.Nodes.Single(n => n.Op == "Length");
            Require(!Needs(serial, parse.Id, length.Id) && !Needs(serial, length.Id, parse.Id),
                "Serial parent ordered independent operations inside one sibling");
            foreach (var sibling in new[] { parse, length })
                Require(Needs(serial, sibling.Id, first.Id) && Needs(serial, last.Id, sibling.Id),
                    "Serial permission did not encompass the whole sibling");
            Require(serial.Result != 0 && serial.Nodes[serial.Result - 1].Op == "Copy" && Needs(serial, serial.Result, last.Id),
                "Forwarded result bypassed serial completion");
        }

        const string conditional = """
            serial text main(text source){
                var n=Length(source);
                if(n<2){var active=Trim(source);return active;}
                else{var unused=ReadText(input.task);return source;}
            }
            """;
        var branch = Good(SyntaxTree.ParseText(conditional));
        var copy = branch.Nodes[branch.Result - 1];
        var choice = branch.Nodes.Single(n => n.Op == "Select");
        var task = branch.Nodes.Single(n => n.Resource == "task");
        Require(copy is { Op: "Copy", Guards.IsEmpty: true } && copy.Inputs.SequenceEqual([choice.Id]) &&
            copy.After.Contains(task.Id) && task.Guards.SequenceEqual([-choice.Inputs[0]]) &&
            choice.Inputs[2] == 0, "Conditional serial read lost its guarded completion edge");

        // Both callers ignore their helper's result. The serial helper still
        // owns its parse failure and must gate its read on that parse.
        const string ignored = """
            text main(text source){var dead=Relay(source);return source;}
            text Relay(text raw){var x=Validate(raw);return raw;}
            serial text Validate(text s){var n=ParseInt(s);var wait=ReadText(input.audit);return s;}
            """;
        var retained = Good(SyntaxTree.ParseText(ignored));
        int audit = retained.Nodes.Single(n => n.Resource == "audit").Id;
        int gate = retained.Nodes.Single(n => n.Op == "ParseInt").Id;
        Require(Needs(retained, audit, gate) && Needs(retained, retained.Result, audit),
            "Discarding a forwarded alias dropped serial work");
    }

    private static bool Needs(DataGraph graph, int consumer, int producer)
    {
        var depends = new bool[graph.Nodes.Length + 1];
        depends[producer] = true;
        foreach (var node in graph.Nodes)
            depends[node.Id] |= node.Inputs.Concat(node.After).Any(slot => depends[slot]);
        return depends[consumer];
    }

    private static void Expansion()
    {
        static string Chain(int depth, bool cycle = false)
        {
            var program = new StringBuilder();
            for (int i = 0; i <= depth; i++)
            {
                string name = i == 0 ? "main" : $"F{i}";
                string callee = i < depth ? $"F{i + 1}" : cycle ? "main" : "Trim";
                program.Append($"text {name}(text source){{var v={callee}(source);return v;}}");
            }
            return program.ToString();
        }
        string chain = Chain(128);
        var leaf = Good(SyntaxTree.ParseText(chain)).Nodes.Single();
        Require(leaf.CallSites.Select(s => chain.Substring(s.Start, s.Length))
            .SequenceEqual(Enumerable.Range(1, 128).Select(i => $"F{i}(source)")), "Call depth or origin order changed");
        Bad(SyntaxTree.ParseText(Chain(129)), "MS5113");
        Bad(SyntaxTree.ParseText(Chain(4096, cycle: true)), "MS5110");

        static string Repeated(int count, string expression, string prefix = "v") =>
            string.Concat(Enumerable.Range(0, count).Select(i => $"var {prefix}{i}={expression};"));

        // Identity helpers emit no nodes. Each call site still expands the
        // child's bindings, even when two calls share an identical source.
        static string Fork(int depth)
        {
            var source = new StringBuilder();
            for (int i = 0; i < depth; i++)
            {
                string fn = i == 0 ? "main" : $"F{i}";
                source.Append($"text {fn}(text source){{");
                source.Append(Repeated(2, $"F{i + 1}(source)")).Append("return v0;}");
            }
            return source.Append($"text F{depth}(text source){{return source;}}").ToString();
        }
        Require(Good(SyntaxTree.ParseText(Fork(7))) is { Result: 0, Nodes.IsEmpty: true },
            "Identity expansion emitted work");
        Bad(SyntaxTree.ParseText(Fork(8)), "MS5112");

        string burst = "text Burst(text x){" + Repeated(32, "Trim(x)") + "return v31;}";
        string Calls(int n) => burst + "text main(text source){" + Repeated(n, "Burst(source)") + "return v0;}";
        Require(Good(SyntaxTree.ParseText(Calls(8))).Nodes.Length == 256, "Repeated expansion lost nodes");
        Bad(SyntaxTree.ParseText(Calls(9)), "MS5111");
        Bad(SyntaxTree.ParseText("text main(text source){return source;}text Unused(text x){" +
            Repeated(257, "Trim(x)") + "return x;}"), "MS5111");

        // Forwarding calls emit no ordinary work, but serial copies and the
        // final completion barrier must all be charged before expansion.
        string SerialAliases(int n) => "serial text main(text source){" + Repeated(n, "Id(source)") +
            "return source;}text Id(text x){return x;}";
        var aliases = Good(SyntaxTree.ParseText(SerialAliases(255)));
        Require(aliases.Nodes.Length == 256 && aliases.Nodes.All(n => n.Op == "Copy") && Needs(aliases, 255, 1),
            "Serial forwarding copies lost their count or permission chain");
        Bad(SyntaxTree.ParseText(SerialAliases(256)), "MS5111");

        // Count one parameter, one return, n and all aliases. Both arms count
        // towards the limit even though only one can produce a result.
        string Branch(int other) => "text main(text source){var n=Length(source);if(n){" +
            Repeated(511, "source") + "return source;}else{" +
            Repeated(other, "source", "w") + "return source;}}";
        Good(SyntaxTree.ParseText(Branch(510)));
        Bad(SyntaxTree.ParseText(Branch(511)), "MS5112");
    }

    private static DataGraph Good(SyntaxTree tree)
    {
        var result = DataCompiler.Analyze(tree);
        if (result.Graph is not { } graph || !result.Diagnostics.IsEmpty)
            throw new InvalidOperationException($"Expected graph, got {string.Join(", ", result.Diagnostics.Take(4))}");
        DataVerifier.Verify(graph);
        Require(graph.Nodes.All(n => n.CallSites.Append(n.Span).All(s =>
            s.Length > 0 && s.End <= tree.SourceText.Text.Length)), "Out-of-bounds node origin");
        return graph;
    }

    private static DataAnalysis Bad(SyntaxTree tree, string? code = null)
    {
        var result = DataCompiler.Analyze(tree);
        Require(result.Graph == null && !result.Diagnostics.IsEmpty &&
            (code == null || result.Diagnostics.Any(d => d.Code == code)) &&
            result.Diagnostics.All(d => d.Span.End <= tree.SourceText.Text.Length) &&
            (tree.Diagnostics.IsEmpty || tree.Diagnostics.SequenceEqual(result.Diagnostics)),
            $"Expected {code ?? "diagnostics"} for {tree.SourceText.Text[..Math.Min(100, tree.SourceText.Text.Length)]}, " +
            $"got {string.Join(", ", result.Diagnostics.Take(3))}");
        return result;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
