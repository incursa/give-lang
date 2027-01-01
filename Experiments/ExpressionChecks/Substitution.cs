// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// Keep one asymmetric choice in each consumer. A test that passed the same
// value to both positions would miss a swapped argument or a wrong projection.
internal static class Substitution
{
    private sealed record Sample(string Type, string Value, string Other, object Input, string Wrong);

    private static readonly Sample[] Samples =
    [
        new("int", "7", "-3", 7, "false"),
        new("long", "Widen(2147483647)+2", "Widen(-3)", 2147483649L, "false"),
        new("bool", "true", "false", true, "7"),
        new("string", "\"A💡\"", "\"b\"", "A💡", "false"),
        new("text", "\"A💡\"", "\"b\"", "A💡", "false"),
        new("bytes", "Byte(7)", "Byte(3)", new byte[] { 7 }, "false"),
        new("lines", "SplitLines(\"a\\r\\nb\")", "SplitLines(\"c\")", new[] { "a", "b" }, "false")
    ];

    private static string Program(Sample sample, string statement)
    {
        string t = sample.Type;
        return $$"""
            namespace Test;
            public {{t}} main({{t}} input) {
                var local = input;
                var box = Item(input);
                var other = {{sample.Other}};
                var pair = Pair(box, Item(other));
                var keep = ({{t}} x) => x;
                var captured = () => local;
                var chooseLocal = (bool first, {{t}} x, {{t}} y) => {
                    if (first) { return x; }
                    return y;
                };
                var make = ({{t}} x) => Item(x);
                {{statement}}
            }
            {{t}} Echo({{t}} x) { return x; }
            {{t}} Pick(bool first, {{t}} x, {{t}} y) { return if (first) { x } else { y }; }
            record Item {
                {{t}} value;
                operation {{t}} Read() { return self.value; }
                operation {{t}} Choose(bool first, {{t}} x, {{t}} y) {
                    return Pick(first, x, y);
                }
            }
            record Pair {
                Item left;
                Item right;
                operation Item Side(bool first) {
                    return if (first) { self.left } else { self.right };
                }
            }
            """;
    }

    private static void Expect(string source, object input, object expected)
    {
        try
        {
            var text = new SourceText(source, "Test.gv");
            var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(text));
            if (!result.Diagnostics.IsEmpty || result.Scalar == null)
                throw new Exception(string.Join("\n", result.Diagnostics.Select(text.Format)));
            var scalar = ScalarPlan.Read(Encoding.UTF8.GetBytes(result.Scalar.Write()));
            var entries = EntryPackage.Read(new GivePackage([text]).Model.Write());
            var linked = entries.Link(["Test.main"], [])["Test.main"];
            var runner = new EntryRunner(linked, (_, _) => throw new Exception("Unexpected effect"));
            foreach (var value in new[] { ScalarRunner.RunChecked(scalar, input), ScalarRunner.Run(scalar, input),
                                           runner.RunChecked([input]), runner.Run([input]) })
                if (!StructuralComparisons.StructuralEqualityComparer.Equals(value, expected))
                    throw new Exception($"Expected {expected}, got {value}.");
        }
        catch (Exception e) { throw new Exception(source, e); }
    }

    private static void Reject(string source, string code, string? detail = null)
    {
        var text = new SourceText(source, "Test.gv");
        var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(text));
        if (result.Scalar != null || !result.Diagnostics.Any(d => d.Code == code &&
            (detail == null || d.Message.Contains(detail, StringComparison.Ordinal))))
            throw new Exception($"Expected {code} {detail}. {source}\n" +
                string.Join("\n", result.Diagnostics.Select(text.Format)));
        try { _ = new GivePackage([text]).Model; }
        catch (InvalidDataException e) when (e.Message.Contains(code, StringComparison.Ordinal) &&
            (detail == null || e.Message.Contains(detail, StringComparison.Ordinal))) { return; }
        throw new Exception("Retained package accepted an invalid program.\n" + source);
    }

    public static void Run()
    {
        string[] positions = [
            "return $;",
            "var first = $; return first;",
            "return Echo(($));",
            "return keep($);",
            "return chooseLocal(true, $, other);",
            "return chooseLocal(false, other, $);",
            "return make($).Read();",
            "return Pick(true, $, other);",
            "return Pick(false, other, $);",
            "return box.Choose(true, $, other);",
            "return (pair.Side(false)).Choose(false, other, $);",
            "return Pair(Item($), Item(other)).left.value;",
            "return Pair(Item(other), Item($)).Side(false).Read();",
            "return if (true) { $ } else { other };",
            "return if (false) { other } else { $ };",
            "if (true) { var kept = $; return Echo(kept); } else { return other; }"
        ];
        int programs = 0, rejected = 0;
        foreach (var sample in Samples)
        {
            string[] producers = [
                sample.Value, "input", "local", "box.value", "Echo(input)", "box.Read()",
                "keep(input)", "captured()", "chooseLocal(false, other, local)", "make(input).value",
                "pair.left.value", "pair.Side(true).Read()", "((pair).left).Read()",
                "(if (false) { pair.right } else { pair.left }).value",
                "if (true) { Echo(input) } else { other }",
                "((if (true) { pair } else { Pair(Item(other), box) }).Side(true)).Read()"
            ];
            foreach (var position in positions)
            {
                foreach (var producer in producers)
                {
                    Expect(Program(sample, position.Replace("$", producer)), sample.Input, sample.Input);
                    programs++;
                }
                Reject(Program(sample, position.Replace("$", sample.Wrong)),
                    position is "return $;" or "var first = $; return first;" ? "MS5109" : "MS5108");
                rejected++;
            }
        }
        Console.WriteLine($"PASS recursive substitution · {programs} programs, {rejected} wrong-type neighbors, scalar and retained, checked and guided");
        NumericPositions();
        Effects();
    }

    private static void NumericPositions()
    {
        // Implicit int -> long must happen equally at a function, member,
        // constructor, return and either arm, even inside an argument.
        const string template = """
            namespace Test;
            public long main(int input) {
                var item = Value(input);
                return $;
            }
            record Value {
                int count;
                operation int Read() { return self.count; }
                operation long Difference(long first, long second) { return first - second; }
            }
            record Wide { long count; }
            long Diff(long a, long b) { return a - b; }
            """;
        int cases = 0;
        foreach (string term in new[] { "input", "item.count", "(item).Read()", "(if (true) { input } else { 1/0 })" })
        foreach (string pattern in new[] { "?", "Wide(?).count", "Diff(?, 0)", "Diff(0, ?) * -1",
            "item.Difference(?,0)", "item.Difference(0,?)*-1", "if (true) { ? } else { Widen(0) }",
            "if (false) { Widen(0) } else { ? }" })
        {
            Expect(template.Replace("$", pattern.Replace("?", term)), int.MinValue, (long)int.MinValue);
            cases++;
        }
        Reject(template.Replace("$", "item.Difference(true, 1)"), "MS5108", "Argument 1 of 'Value.Difference'");
        Reject(template.Replace("$", "item.Difference(1, true)"), "MS5108", "Argument 2 of 'Value.Difference'");
        Reject(template.Replace("$", "item.Difference(1)"), "MS5107", "expects 2 argument(s), got 1");
        Reject(template.Replace("$", "Diff(1, false)"), "MS5108", "Argument 2 of 'Diff'");
        Reject(template.Replace("$", "Value(Widen(input)).Read()"), "MS5108");
        Reject(template.Replace("$", "if (\"text\") { 1 } else { 2 }"), "MS5108");
        Console.WriteLine($"PASS {cases} widening positions at signed minimum, explicit argument ordinals and narrowing rejections");
    }

    private static void Effects()
    {
        const string template = """
            namespace Test;
            read int Read(int id);
            ordered log int Mark(int n);
            public int main(int n) {
                var first = Mark(1);
                var x = Read(10);
                var unused = Read(99);
                var last = Mark(2);
                return $;
            }
            record Ticket {
                int count;
                requires Positive;
                operation int Pick(bool left, int x, int y) {
                    return if (left) { x + x } else { y };
                }
            }
            bool Positive(int n) { return n > 0; }
            """;
        foreach (string receiver in new[] { "Ticket(n)", "((Ticket(n)))",
            "(if (true) { Ticket(n) } else { Ticket(Read(99)) })" })
        {
            var text = new SourceText(template.Replace("$", receiver + ".Pick(n == 1, (x), Read(20))"), "Test.gv");
            var package = EntryPackage.Read(new GivePackage([text]).Model.Write());
            var root = package.Link(["Test.main"], [
                new HostBinding(new("host.Test.Read", ["int"], "int", Effect.Read)),
                new HostBinding(new("host.Test.Mark", ["int"], "int", Effect.Ordered, "log"), "log")
            ])["Test.main"];
            foreach (bool guided in new[] { false, true })
            foreach ((int n, object expected, int[] demanded) in new (int, object, int[])[]
            {
                (0, typeof(ContractException), []), (1, 20, [10]), (2, 20, [20]), (3, typeof(IOException), [20])
            })
            {
                List<int> reads = [], marks = [];
                var runner = new EntryRunner(root, (binding, args) =>
                {
                    int id = (int)args[0];
                    if (binding.Contract.Effect == Effect.Ordered) marks.Add(id);
                    else
                    {
                        reads.Add(id);
                        if (n == 3 || id == 99) throw new IOException("read");
                    }
                    return id;
                });
                object result;
                try { result = guided ? runner.Run([n]) : runner.RunChecked([n]); }
                catch (Exception e) when (e is IOException or ContractException) { result = e.GetType(); }
                if (!Equals(result, expected) || !reads.SequenceEqual(demanded) || !marks.SequenceEqual([1,2]))
                    throw new Exception($"{receiver}, input {n}, got {result}, reads {string.Join(',',reads)}, marks {string.Join(',',marks)}");
            }
        }
        Console.WriteLine("PASS grouped and selected receivers, mandatory validation, one read per selected producer and ordered drain");
    }
}
