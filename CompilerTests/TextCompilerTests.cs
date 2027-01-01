// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;

namespace Monad.Compiler;

public static class TextCompilerTests
{
    public static void Test()
    {
        Slots();
        Operations();
        Diagnostics();
        Limits();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static TextPlan Good(string source)
    {
        var result = TextCompiler.Analyze(SyntaxTree.ParseText(source));
        Require(result.Diagnostics.IsEmpty, string.Join(", ", result.Diagnostics.Take(4)));
        return result.Plan ?? throw new InvalidOperationException("Missing text plan.");
    }

    private static void Bad(string source, string code, string? offending = null)
    {
        var result = TextCompiler.Analyze(SyntaxTree.ParseText(source));
        Require(result.Plan == null && result.Diagnostics.Any(d => d.Code == code &&
            (offending == null || source.Substring(d.Span.Start, d.Span.Length) == offending)),
            $"Expected {code} at '{offending}', got {string.Join(", ", result.Diagnostics.Take(4))}");
        Require(result.Diagnostics.SequenceEqual(result.Diagnostics.OrderBy(d => d.Span.Start)), "Text diagnostics out of order.");
    }

    private static void Slots()
    {
        const string source = """
            /* 🌿 */ text main(text source){
              var alias=source;
              var cleaned=Trim(alias);
              var first=Encode(source,cleaned);
              var second=Encode(first,source);
              var keep=First(first,second);
              return keep;
            }
            text First(text x,text y){return x;}
            text Encode(text prefix,text suffix){
              var bytes=Utf8(suffix);
              var encoded=Hex(bytes);
              var joined=Concat(prefix,encoded);
              return joined;
            }
            """;
        var plan = Good(source);
        TextStep Step(string name, int left, int? right, string invocation) =>
            new(name, left, right, new(source.IndexOf(invocation, StringComparison.Ordinal), invocation.Length));
        TextStep[] expected =
        [
            Step("Trim", 0, null, "Trim(alias)"),
            Step("Utf8", 1, null, "Utf8(suffix)"),
            Step("Hex", 2, null, "Hex(bytes)"),
            Step("Concat", 0, 3, "Concat(prefix,encoded)"),
            Step("Utf8", 0, null, "Utf8(suffix)"),
            Step("Hex", 5, null, "Hex(bytes)"),
            Step("Concat", 4, 6, "Concat(prefix,encoded)")
        ];
        Require(plan.Steps.SequenceEqual(expected) && plan.Result == 4, "Helper slots or source spans differ.");
        var identity = Good("text main(text text){var copy=Id(text);return copy;}text Id(text a){return a;}");
        Require(identity is { Steps.IsEmpty: true, Result: 0 }, "An identity created new slots.");
    }

    private static void Operations()
    {
        var plan = Good("""
            text main(text input){
              var bytes=Utf8(input);var hex=Hex(bytes);var fromHex=Unhex(hex);
              var b64=Base64(bytes);var from64=Unbase64(b64);var both=ConcatBytes(fromHex,from64);
              var value=DecodeUtf8(both);var clean=Trim(value);var lines=SplitLines(clean);
              var trimmed=TrimLines(lines);var used=NonEmpty(trimmed);var unique=Distinct(used);
              var ordered=Sort(unique);var reversed=Reverse(ordered);var all=AppendLines(ordered,reversed);
              var joined=JoinLines(all);var result=Concat(joined,clean);return result;
            }
            """);
        Require(plan.Result == 17 && plan.Steps.Length == 17 &&
            plan.Steps.Select(s => s.Op).ToHashSet().SetEquals(TextCatalog.Operations.Select(op => op.Name)),
            "Unexpected operation coverage.");
        Require(plan.Steps[5] is { Left: 3, Right: 5 } && plan.Steps[14] is { Left: 13, Right: 14 } &&
            plan.Steps[16] is { Left: 16, Right: 8 }, "Binary operands lost order or sharing.");
    }

    private static void Diagnostics()
    {
        const string valid = "text main(text x){return x;}";
        Bad("fn main(){return {};}", "MS5100", "main");
        Bad("type Id(int);" + valid, "MS5100", "Id");
        Bad("serial " + valid, "MS5100", "serial");
        Bad("text main(text x){par g{}return x;}", "MS5100", "g");
        Bad("text main(text x){if(x){return x;}else{return x;}}", "MS5100");
        Bad("text main(text x){return x.item;}", "MS5100", "item");
        Bad("text main(text x){return x+x;}", "MS5100", "x+x");
        Bad(valid + "text F(int i){return i;}", "MS5101", "int");
        Bad("text Main(text x){return x;}", "MS5102");
        Bad("text main(bytes x){var y=Hex(x);return y;}", "MS5102", "main");
        Bad("text main(text x,text y){return x;}", "MS5102", "main");
        Bad(valid + valid, "MS5103", "main");
        Bad(valid + "text Trim(text x){return x;}", "MS5103", "Trim");
        Bad(valid + "text read(text x){return x;}", "MS5103", "read");
        Bad(valid + "text F(text x,text x){return x;}", "MS5104", "x");
        Bad("text main(text x){var x=x;return x;}", "MS5104", "x");
        Bad("text main(text x){var main=x;return x;}", "MS5104", "main");
        Bad("text main(text x){var y=Trim(z);var z=x;return y;}", "MS5105", "z");
        Bad("text main(text x){var y=y;return x;}", "MS5105", "y");
        Bad(valid + "text F(text x){var y=trim(x);return y;}", "MS5106", "trim");
        Bad("text main(text x){var y=Concat(x);return y;}", "MS5107", "Concat");
        Bad("text main(text x){var y=F(x,x);return y;}text F(text x){return x;}", "MS5107", "F");
        Bad("text main(text x){var b=Utf8(x);var y=Concat(x,b);return y;}", "MS5108", "b");
        Bad("text main(text x){var y=F(x);return y;}text F(lines a){var v=JoinLines(a);return v;}", "MS5108", "x");
        Bad(valid + "bytes F(text x){return x;}", "MS5109", "x");
        Bad(valid + "text F(text x){var y=G(x);return y;}text G(text x){var y=F(x);return y;}", "MS5110", "F");
        Bad("/*\ud800*/" + valid, "MS5114");
        foreach (var broken in new[] { "", "text main(text x){var y=Trim(Trim(x),);return y;}", valid + "@" })
        {
            var tree = SyntaxTree.ParseText(broken);
            var result = TextCompiler.Analyze(tree);
            Require(!tree.Diagnostics.IsEmpty && result.Plan == null && result.Diagnostics.SequenceEqual(tree.Diagnostics),
                "Syntax errors were changed by text analysis.");
        }
        var integer = SyntaxTree.ParseText("int main(){return 1;}");
        Require(new Compilation(integer).Emit().Success && TextCompiler.Analyze(integer).Plan == null,
            "Integer and text profiles interfered.");
    }

    private static void Limits()
    {
        static string Bindings(int count, bool alias)
        {
            var source = new StringBuilder("text main(text x){");
            for (int i = 0; i < count; i++) source.Append($"var v{i}={(alias ? "x" : "Trim(x)")};");
            return source.Append("return x;}").ToString();
        }

        static string Chain(int depth, bool twice = false, bool cycle = false)
        {
            var source = new StringBuilder();
            for (int i = 0; i <= depth; i++)
            {
                string name = i == 0 ? "main" : $"F{i}";
                source.Append($"text {name}(text x){{");
                if (i == depth && !cycle) source.Append("return x;}");
                else
                {
                    string next = i == depth ? "main" : $"F{i + 1}";
                    source.Append($"var a={next}(x);");
                    if (twice) source.Append($"var b={next}(a);");
                    source.Append("return a;}");
                }
            }
            return source.ToString();
        }

        // The same operation syntax is expanded once per call site. Computing
        // the helper's cost first must still count every emitted operation.
        string helper = Bindings(32, false).Replace("main", "Burst", StringComparison.Ordinal);
        string Repeated(int count) => helper + Bindings(count, false).Replace("Trim", "Burst", StringComparison.Ordinal);
        Require(Good(Repeated(8)).Steps.Length == 256, "Repeated helper expansion lost operations.");
        Bad(Repeated(9), "MS5111", "Burst");
        Bad("text main(text x){return x;}" + Bindings(257, false).Replace("main", "Unused", StringComparison.Ordinal),
            "MS5111", "Trim");

        Require(Good(Bindings(256, false)).Steps.Length == 256, "256 operations rejected.");
        Bad(Bindings(257, false), "MS5111", "Trim");
        Require(Good(Bindings(4096, true)) is { Steps.IsEmpty: true, Result: 0 }, "Aliases changed the plan.");
        Require(Good(Chain(4096, twice: true)) is { Steps.IsEmpty: true, Result: 0 },
            "Repeated forwarding helpers changed the plan.");
        string work = Chain(4096).Replace("return x;}", "return Trim(x);}", StringComparison.Ordinal);
        string reversed = string.Concat(work.Split('}', StringSplitOptions.RemoveEmptyEntries)
            .Reverse().Select(body => body + "}"));
        foreach (var source in new[] { work, reversed })
            Require(Good(source) is { Steps: [{ Op: "Trim", Left: 0 }], Result: 1 },
                "Deep helper expansion depends on declaration order.");
        Bad(Chain(4096, cycle: true), "MS5110", "main");

        const int depth = 8192;
        string Nested(string operand) => "text main(text x){return " +
            string.Concat(Enumerable.Repeat("Second(x,", depth)) + operand + new string(')', depth) +
            ";}text Second(text a,text b){return (b);}";
        Require(Good(Nested("Trim(x)")) is { Steps: [{ Op: "Trim", Left: 0 }], Result: 1 },
            "Lost a projected operand.");
        Bad(Nested("absent"), "MS5105", "absent");
        Bad(Nested("Trim()"), "MS5107", "Trim");
        Bad(Nested("main(x)"), "MS5110", "main");
        Bad(Nested("Utf8(x)"), "MS5108", "Utf8(x)");
        string groups = new string('(', depth) + "x" + new string(')', depth);
        Require(Good($"text main(text x){{return {groups};}}") is { Steps.IsEmpty: true, Result: 0 },
            "Grouped reference changed the plan.");
    }
}
