// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public static class ArithmeticTests
{
    public static void Test()
    {
        Boundaries();
        Precedence();
        NavigationAndRecovery();
        Types();
        Faults();
        BitwiseTests.Test();
    }

    private static void Boundaries()
    {
        int[] values = [int.MinValue, int.MinValue + 1, -46341, -7, -3, -1, 0, 1, 2, 3, 7, 46341, int.MaxValue];
        (char, string)[] operations = [('+', "add"), ('-', "sub"), ('*', "mul"), ('/', "div"), ('%', "mod")];
        foreach (int left in values)
        foreach (int right in values)
        foreach (var (symbol, op) in operations)
        {
            string text = FormattableString.Invariant(
                $"int main(){{var a={left};var b={right};var result=a{symbol}b;return result;}}");
            var emit = Compile(text);
            var operation = emit.Graph!.Nodes.Single(n => n.Op == op);
            Require(operation.Inputs.Length == 2 && operation.Resource == null, $"invalid lowering for {text}");
            if (right == 0 && symbol is '/' or '%')
                Check(emit, new([], [], [new(operation.Id, "division by zero")], []));
            else
                Check(emit, Result(Expected(left, right, symbol)));
        }
    }

    // Every int32 product fits in int64. Narrow once, even for MIN / -1.
    // Derive remainder from the truncated quotient to check its sign independently.
    private static int Expected(long a, long b, char symbol) => unchecked((int)(symbol switch
    {
        '+' => a + b,
        '-' => a - b,
        '*' => a * b,
        '/' => a / b,
        '%' => a - a / b * b,
        _ => throw new ArgumentOutOfRangeException(nameof(symbol))
    }));

    private static void Precedence()
    {
        foreach (var (expression, expected) in new (string, int)[]
        {
            ("2+3*4", 14), ("(2+3)*4", 20), ("40-7-5", 28), ("40-(7-5)", 38),
            ("100/5/4", 5), ("20/3*3", 18), ("20%6*3", 6), ("20/(3*3)", 2),
            ("-7%3", -1), ("7%-3", 1), ("1--2*3", 7), ("(-2147483648)/-1", int.MinValue),
            ("-2147483648%-1", 0), ("2147483647+1", int.MinValue), ("65536*65536", 0),
            ("(9/* *// 2) + // comment\r\n 3", 7)
        })
        {
            Check(Compile($"int main(){{var n={expression};return n;}}"), Result(expected));
            Check(Compile($"int main(){{return {expression};}}"), Result(expected));
        }

        const string calls = """
            record Item { int Price; }
            int main(){var n=6;var item=Item(n);var count=Twice(n);return (count-2)*item.Price;}
            int Twice(int n){return n+n;}
            """;
        Check(Compile(calls), Result(60));
    }

    private static void NavigationAndRecovery()
    {
        const string expression = "(a+b)*a/b-a%b";
        const string text = "/*📐*/\r\nint main(){var a=6;var b=2;var q=" + expression + ";return q;}";
        var tree = SyntaxTree.ParseText(text, "arithmetic.msf");
        var model = SemanticModel.Create(tree);
        var emit = Compile(tree);
        Check(emit, Result(24));
        var operators = tree.Root.DescendantNodes().OfType<BinaryExpressionSyntax>().ToArray();
        Require(operators.Length == 5 && operators[0].Operator.Text == "-", "incorrect arithmetic tree");
        foreach (var binary in operators)
        {
            int offset = binary.Operator.Span.Start;
            Require(ReferenceEquals(tree.FindNode(offset), binary) && model.GetSymbolInfo(offset) == null,
                "operator navigation selected the wrong node or symbol");
            Require(tree.FindToken(offset).Span == binary.Operator.Span, "wrong operator token");
            string op = binary.Operator.Text switch
            {
                "+" => "add", "-" => "sub", "*" => "mul", "/" => "div", "%" => "mod",
                _ => throw new InvalidOperationException("unexpected arithmetic token")
            };
            var node = emit.Graph!.Nodes.Single(n => n.Op == op);
            Require(emit.Locations[node.Location + "/op"] == binary.Operator.Span, $"wrong source location for {op}");
        }
        int open = text.IndexOf(expression, StringComparison.Ordinal);
        Require(tree.FindNode(open) is ParenthesizedExpressionSyntax, "group not navigable");
        for (int offset = open; offset < open + expression.Length; offset++)
        {
            if (text[offset] is not ('a' or 'b')) continue;
            string name = text[offset].ToString();
            int declaration = text.IndexOf("var " + name, StringComparison.Ordinal) + 4;
            Require(tree.FindNode(offset) is ReferenceSyntax &&
                model.GetSymbolInfo(offset) == new SymbolInfo(name, SymbolKind.Local, new(declaration, 1)),
                $"arithmetic operand at {offset} lost its definition");
        }

        foreach (string broken in new[] { "(a+b", "a+*b", "()", "a/", "a%/*", "a+\ud800", "a b", "a**b" })
        {
            var edit = tree.WithChanges([new(new(open, expression.Length), broken)]);
            Reject(edit);
            var repaired = edit.WithChanges([new(new(open, broken.Length), expression)]);
            Require(repaired.ToFullString() == text && Validation.SameGraph(Compile(repaired).Graph!, emit.Graph!),
                $"repair changed arithmetic after '{broken}'");
        }
        Require(tree.ToFullString() == text, "editing corrupted the original snapshot");

        const string fork = "int main(){var __expr0=9;var __expr1=3;return (__expr0+__expr1)*(__expr0-__expr1);}";
        Check(Compile(fork), Result(72));

        static string Group(int depth) => "int main(){return " + new string('(', depth) + "1+2" + new string(')', depth) + ";}";
        Check(Compile(Group(63)), Result(3));
        Check(Compile(Group(64)), Result(3));
        Check(Compile(Group(4096)), Result(3));
        var longSum = SyntaxTree.ParseText("int main(){return 1" + string.Concat(Enumerable.Repeat("+1", 4096)) + ";}");
        Require(longSum.Diagnostics.IsEmpty && longSum.Root.DescendantNodes().OfType<BinaryExpressionSyntax>()
            .Count() == 4096, "lost operators");
    }

    private static void Types()
    {
        const string nominal = "type Amount(int); int main(){var n=6;var id=Amount(n);";
        Check(Compile(nominal + "var raw=value(id);return raw*2;}"), Result(12));
        foreach (char op in "+-*/%")
        {
            Reject(SyntaxTree.ParseText(nominal + $"var bad=id{op}n;return bad;}}"), "MS3");
            Reject(SyntaxTree.ParseText(nominal + $"return n{op}(id);}}"), "MS3");
        }
        const string field = """
            type Amount(int);
            record Charge { Amount Total; }
            int main(){var n=6;var a=Amount(n);var c=Charge(a);return 1+c.Total;}
            """;
        var invalid = SyntaxTree.ParseText(field);
        Reject(invalid, "MS3");
        var use = new TextSpan(field.LastIndexOf("Total", StringComparison.Ordinal), "Total".Length);
        Require(SemanticModel.Create(invalid).Diagnostics.Any(d => d.Span == use),
            "nominal field diagnostic missed the operand");

        Reject(SyntaxTree.ParseText("int main(){return 1+2147483648;}"), "MS3");
        Reject(SyntaxTree.ParseText("int main(){return -2147483649*1;}"), "MS3");
        Reject(SyntaxTree.ParseText("int main(){var x=x+1;return x;}"), "MS3");
        Reject(SyntaxTree.ParseText("int main(){var x=2;return x+missing;}"), "MS3");
        Reject(SyntaxTree.ParseText("fn main(){let x=2+3;return{result=x};}"), "MS2");
        Check(Compile("fn main(){let a=2;let b=3;let p=add(a,b);return{result=p};}"), Result(5));
    }

    private static void Faults()
    {
        // A compound initializer is one serial sibling. The two independent faults
        // inside it must both survive even when its consumer cannot execute.
        const string text = "int main(){var n=8;var z=0;var bad=(n/z)+(n%z);var save=write(log,n);return save;}";
        foreach (bool serial in new[] { false, true })
        {
            var emit = Compile((serial ? "serial " : "") + text);
            var failures = emit.Graph!.Nodes.Where(n => n.Op is "div" or "mod")
                .Select(n => new Failure(n.Id, "division by zero")).OrderBy(f => f.Id, StringComparer.Ordinal).ToArray();
            Require(failures.Length == 2, "lost one of the independent arithmetic operations");
            foreach (bool inject in new[] { false, true })
            {
                bool published = !serial && !inject;
                Failure[] errors = inject && !serial
                    ? failures.Append(new("main/save", "injected")).OrderBy(f => f.Id, StringComparer.Ordinal).ToArray()
                    : failures;
                Observation expected = new(published ? new() { ["result"] = 8 } : [],
                    serial ? [] : [new("main/save", "log", "write", inject ? null : 8, inject ? "injected" : null)],
                    errors, published ? new() { ["log"] = 8 } : []);
                Check(emit, expected, inject ? ["main/save"] : [], allSchedules: true);
            }
        }

        // The failing predecessor must gate even a constant-only subtree.
        var disabled = Compile("serial int main(){var stop=fail();return (7+2)/0;}");
        Check(disabled, new([], [], [new("main/stop", "explicit")], []), allSchedules: true);
        var forwarded = Compile("serial int main(){var n=6;var stop=fail();return ((n));}");
        Check(forwarded, new(new() { ["result"] = 6 }, [], [new("main/stop", "explicit")], []), allSchedules: true);

        // A missing denominator blocks division. It must never be substituted with a zero.
        var input = Compile("int main(){var d=read(input);return 8/d;}");
        string division = input.Graph!.Nodes.Single(n => n.Op == "div").Id;
        Check(input, new([], [new("main/d", "input", "read", 0, null)], [new(division, "division by zero")], []),
            allSchedules: true);
        Check(input, new([], [new("main/d", "input", "read", null, "injected")],
            [new("main/d", "injected")], []), ["main/d"], allSchedules: true);

        foreach (string flag in new[] { "-1", "0" })
        {
            var guarded = Compile($"int main(){{var flag={flag};var n=8;if(flag){{return n*2;}}else{{return n/0;}}}}");
            var bad = guarded.Graph!.Nodes.Single(n => n.Op == "div");
            Require(bad.Guards is [{ Id: "main/flag", Nonzero: false }], "division escaped its arm");
            Check(guarded, flag != "0" ? Result(16) : new([], [], [new(bad.Id, "division by zero")], []),
                allSchedules: true);
        }
    }

    private static Observation Result(int value) => new(new() { ["result"] = value }, [], [], []);

    private static EmitResult Compile(string text) => Compile(SyntaxTree.ParseText(text));

    private static EmitResult Compile(SyntaxTree tree)
    {
        var emit = new Compilation(tree).Emit();
        if (!emit.Success)
            throw new InvalidOperationException($"Rejected '{tree.SourceText.Text}' with {string.Join(", ", emit.Diagnostics)}");
        Require(tree.ToFullString() == tree.SourceText.Text, "arithmetic source changed during parsing");
        Validation.CheckTranslation(emit.Source!, emit.Graph!);
        return emit;
    }

    private static void Reject(SyntaxTree tree, string? phase = null)
    {
        string text = tree.SourceText.Text;
        var result = new Compilation(tree).Emit();
        if (result.Source != null || result.Graph != null || result.Diagnostics.IsEmpty ||
            (phase != null && !result.Diagnostics.Any(d => d.Code.StartsWith(phase, StringComparison.Ordinal))))
            throw new InvalidOperationException($"Expected {phase} rejection of '{text[..Math.Min(120, text.Length)]}'");
        Require(tree.ToFullString() == text && result.Diagnostics.All(d => d.Span.End <= text.Length) &&
            tree.MissingTokens.All(t => t.IsMissing && t.Span.Length == 0 && t.Span.End <= text.Length),
            "arithmetic recovery lost source or produced invalid spans");
    }

    private static void Check(EmitResult emit, Observation expected, string[]? faults = null, bool allSchedules = false)
    {
        faults ??= [];
        var graph = emit.Graph!;
        Verify(Reference.Evaluate(emit.Source!, faults));
        if (allSchedules)
            Require(Simulator.Visit(graph, faults, 10000, run => { Verify(run.Observation); return true; }),
                "arithmetic schedule exploration truncated");
        else
            Verify(Simulator.Execute(graph, faults).Observation);

        void Verify(Observation actual)
        {
            if (!Compare.Equal(expected, actual))
                throw new InvalidOperationException($"Arithmetic mismatch for {Format.Json(emit.Source)} " +
                    $"expected {Format.Json(expected)}, got {Format.Json(actual)}");
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
