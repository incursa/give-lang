// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;

namespace Monad.Compiler;

public static class DataCompilerTests
{
    public static void Test()
    {
        TextCompatibility();
        Expressions();
        Branches();
        Serial();
        InvalidPrograms();
        Limits();
    }

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static DataGraph Good(string source)
    {
        var result = DataCompiler.Analyze(SyntaxTree.ParseText(source));
        if (result.Graph is not { } graph || !result.Diagnostics.IsEmpty)
            throw new InvalidOperationException(string.Join(", ", result.Diagnostics.Take(4)));
        DataVerifier.Verify(graph);
        return graph;
    }

    private static void Bad(string source, string code, string? token = null)
    {
        var result = DataCompiler.Analyze(SyntaxTree.ParseText(source));
        Require(result.Graph == null && result.Diagnostics.Any(d =>
            d.Code == code && (token == null || source.Substring(d.Span.Start, d.Span.Length) == token)),
            $"Expected {code} at '{token}', got {string.Join(", ", result.Diagnostics.Take(4))}");
        Require(result.Diagnostics.SequenceEqual(result.Diagnostics.OrderBy(d => d.Span.Start)), "Unsorted diagnostics.");
    }

    private static void TextCompatibility()
    {
        const string text = """
            /* 🌱 */ text main(text source){
                var a=Wrap(source);var b=Wrap(a);var result=Concat(a,b);return result;
            }
            text Wrap(text raw){var alias=raw;var encoded=Encode(alias);return encoded;}
            text Encode(text x){var bytes=Utf8(x);var hex=Hex(bytes);return hex;}
            """;
        var plan = TextCompiler.Analyze(SyntaxTree.ParseText(text)).Plan!;
        var graph = Good(text);
        Require(graph.Nodes.Length == plan.Steps.Length && graph.Result == plan.Result, "Text plan shape changed.");
        foreach (var node in graph.Nodes)
        {
            var step = plan.Steps[node.Id - 1];
            Require(node.Op == step.Op && node.Inputs[0] == step.Left && node.Span == step.Span &&
                (step.Right is int right ? node.Inputs.Length == 2 && node.Inputs[1] == right : node.Inputs.Length == 1),
                "Lost a text operation or operand.");
        }
        string Slice(TextSpan span) => text.Substring(span.Start, span.Length);
        Require(graph.Nodes[0].CallSites.Select(Slice).SequenceEqual(["Wrap(source)", "Encode(alias)"]) &&
            graph.Nodes[2].CallSites.Select(Slice).SequenceEqual(["Wrap(a)", "Encode(alias)"]) &&
            Slice(graph.Nodes[2].Span) == "Utf8(x)", "Helper provenance changed.");
        Require(Good("text main(text x){var a=x;return a;}") is { Nodes.IsEmpty: true, Result: 0 },
            "Bare alias changed the source slot.");
    }

    private static void Expressions()
    {
        const string text = """
            text main(text input){
                var lines=SplitLines(input);var count=Count(lines);var n=Length(input);
                var bytes=Utf8(input);var size=ByteCount(bytes);var x=Eval(n,size,count);
                var y=FormatInt(x);return y;
            }
            int Eval(int a,int b,int c){return -2147483648 + (a-b) * c / 2 % 3;}
            """;
        var graph = Good(text);
        Require(graph.Nodes.Select(n => n.Op).SequenceEqual(["SplitLines", "Count", "Length", "Utf8",
            "ByteCount", "Const", "Sub", "Mul", "Const", "Div", "Const", "Mod", "Add", "FormatInt"]),
            "Incorrect arithmetic precedences.");
        Require(graph.Nodes[5].Literal == int.MinValue && graph.Nodes[6].Inputs.SequenceEqual([3, 5]) &&
            graph.Nodes[7].Inputs.SequenceEqual([7, 2]) && graph.Nodes[12].Inputs.SequenceEqual([6, 12]),
            "Incorrect helper arguments or arithmetic slots.");
        Require(graph.Nodes.All(n => n.After.IsEmpty && n.Guards.IsEmpty), "Invented evaluation order.");
    }

    private static void Branches()
    {
        const string text = """
            text main(text input){
                var remote=ReadText(input.rate);var n=ParseInt(input);var result=Quote(n,remote);return result;
            }
            text Quote(int n,text remote){
                if(n < 10){var small=n*12;return FormatInt(small);}
                else{var rate=ParseInt(remote);var large=n*(rate+1);return FormatInt(large);}
            }
            """;
        var graph = Good(text);
        Require(graph.Nodes[0] is { Op: "ReadText", Resource: "rate", Inputs.IsEmpty: true, Guards.IsEmpty: true },
            "Literal host input was looked up as a variable.");
        Require(graph.Nodes[3].Op == "Less" && graph.Nodes[3].Inputs.SequenceEqual([2, 3]) &&
            graph.Nodes[4..7].All(n => n.Guards.SequenceEqual([4])) &&
            graph.Nodes[7..12].All(n => n.Guards.SequenceEqual([-4])) &&
            graph.Nodes[12] is { Op: "Select", Guards.IsEmpty: true } &&
            graph.Nodes[12].Inputs.SequenceEqual([4, 7, 12]), "Incorrect signed branch or selected result.");

        const string repeated = """
            text main(text x){var n=Length(x);var y=Outer(n,n,x);return y;}
            text Outer(int a,int b,text raw){if(a){return Inner(b,raw);}else{return raw;}}
            text Inner(int flag,text s){if(flag){return s;}else{return ReadText(input.remote);}}
            """;
        var read = Good(repeated).Nodes.Single(n => n.Op == "ReadText");
        Require(read.Guards.SequenceEqual([1, -1]), "Nested alias guards changed polarity.");
    }

    private static void Serial()
    {
        const string source = """
            serial text main(text x){
                var a=Trim(x);var b=Id(x);var q=Pair(x);var c=Trim(x);return a;
            }
            text Id(text n){return n;}
            text Pair(text n){var left=Length(n);var right=ParseInt(n);return n;}
            """;
        var graph = Good(source);
        var nodes = graph.Nodes;
        Require(nodes[1].Op == "Copy" && nodes[1].After.SequenceEqual([1]) && nodes[1].Inputs.SequenceEqual([0]),
            "Identity sibling lost its permission.");
        Require(nodes[2].After.SequenceEqual([2]) && nodes[3].After.SequenceEqual([2]) &&
            nodes[5].After.SequenceEqual([3, 4, 5]), "A serial caller changed order within a helper.");
        Require(nodes[^1].Op == "Copy" && nodes[^1].Inputs.SequenceEqual([1]) &&
            nodes[^1].After.SequenceEqual(Enumerable.Range(1, 6)), "Serial completion bypassed work.");

        const string relay = """
            text main(text x){var dead=Relay(x);return x;}
            text Relay(text raw){var hidden=Validate(raw);return raw;}
            serial text Validate(text s){var n=ParseInt(s);var audit=ReadText(input.audit);return s;}
            """;
        var retained = Good(relay);
        Require(retained.Result == 5 && retained.Nodes[1].After.SequenceEqual([1]) &&
            retained.Nodes[2].After.SequenceEqual([1, 2]) && retained.Nodes[3].After.SequenceEqual([3]) &&
            retained.Nodes[4].After.SequenceEqual([4]), "A discarded wrapper dropped an unconditional serial call.");

        var block = Good("text main(text x){serial work{par p{var a=Trim(x);var b=Utf8(x);}var c=x;}return a;}");
        Require(block.Nodes[1].After.IsEmpty && block.Nodes[2].After.SequenceEqual([1, 2]) &&
            block.Nodes[^1].After.SequenceEqual([1, 2, 3]), "Named region order or visibility was lost.");
    }

    private static void InvalidPrograms()
    {
        const string valid = "text main(text x){return x;}";
        Bad("text main(){return missing;}", "MS5105", "missing");
        Bad(valid + "text Bad(){var v=ReadText(bad);return v;}", "MS5115", "bad");
        Bad(valid + "text Bad(){var v=Id(missing);return v;}text Id(text x){return x;}", "MS5105", "missing");
        Bad(valid + "bytes Unused(text x){return x;}", "MS5109", "x");
        Bad(valid + "text Count(text x){return x;}", "MS5103", "Count");
        Bad(valid + "text F(text x){var a=F(x);return a;}", "MS5110", "F");
        Bad("text main(text x){var a=ReadText(output.rate);return a;}", "MS5115", "output.rate");
        Bad("text main(text x){var a=ReadText();return a;}", "MS5107", "ReadText");
        Bad("text main(text x){var a=x.y;return a;}", "MS5100", "y");
        Bad("text main(text x){var a=x+1;return x;}", "MS5108", "x");
        Bad("text main(text x){if(x){return x;}else{return x;}}", "MS5108", "x");
        Bad("text main(text x){var n=Length(x);if(n){var q=x;return x;}else{return q;}}", "MS5105", "q");
        Bad("text main(text x){var n=Length(x);if(n){return n;}else{return x;}}", "MS5109", "n");
        Bad("text main(text x){var n=-2147483649;return x;}", "MS5116", "2147483649");
        Bad("text main(text x){var n=2147483648;return x;}", "MS5116", "2147483648");
        Bad("/*\ud800*/" + valid, "MS5114");
        var broken = SyntaxTree.ParseText("text main(text x){var n=Length(");
        var result = DataCompiler.Analyze(broken);
        Require(result.Graph == null && !broken.Diagnostics.IsEmpty && broken.Diagnostics.SequenceEqual(result.Diagnostics),
            "Parser diagnostics were lost.");
    }

    private static void Limits()
    {
        static string Serial(int size) => "serial text main(text x){" +
            string.Concat(Enumerable.Range(0, size).Select(i => $"var s{i}=Trim(x);")) + "return x;}";
        Require(Good(Serial(255)).Nodes.Length == 256, "Count the final serial barrier exactly once.");
        Bad(Serial(256), "MS5111", "serial");
        string forwarded = Serial(254).Replace("return x;", "var result=Wrap(x);return result;", StringComparison.Ordinal) +
            "text Wrap(text x){var local=Trim(x);var r=Id(local);return r;}text Id(text x){return x;}";
        Require(Good(forwarded).Nodes.Length == 256, "An internally produced value was charged as a forwarded parameter.");

        static string Chain(int depth, bool repeat = false)
        {
            var source = new StringBuilder("text main(text x){var y=F1(x);return y;}");
            for (int i = 1; i < depth; i++)
            {
                source.Append($"text F{i}(text x){{var a=F{i + 1}(x);");
                if (repeat) source.Append($"var b=F{i + 1}(a);");
                source.Append("return a;}");
            }
            return source.Append($"text F{depth}(text x){{var a=Trim(x);return a;}}").ToString();
        }
        Require(Good(Chain(128)).Nodes.Single().CallSites.Length == 128, "128-call limit rejected.");
        Bad(Chain(4096), "MS5113");
        Bad(Chain(60, true).Replace("Trim(x)", "x", StringComparison.Ordinal), "MS5112");
    }
}
