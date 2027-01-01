// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

namespace Monad;

internal static class DeepBindingTests
{
    internal static void Test(int depth)
    {
        int cases = 0;
        string Repeat(string token) => string.Concat(Enumerable.Repeat(token, depth));
        string Nest(string prefix, string suffix, string value = "n") => Repeat(prefix) + value + Repeat(suffix);
        static string Main(string value) => "int main(){var n=1;return " + value + ";}";

        SyntaxTree Parse(string text)
        {
            var tree = SyntaxTree.ParseText(text);
            Require(tree.Diagnostics.IsEmpty, "fixture " + tree.Diagnostics.FirstOrDefault());
            return tree;
        }

        Step[] Bind(CompilationUnitSyntax root)
        {
            cases++;
            var result = Binder.Bind(root);
            Require(result.Diagnostics.IsEmpty && result.Source != null, "binding " + result.Diagnostics.FirstOrDefault());
            return result.Source!.Functions[0].Body;
        }

        void Error(string text, string code, string token)
        {
            cases++;
            var tree = Parse(text);
            var result = Binder.Bind(tree.Root);
            Require(result.Source == null && result.Diagnostics is [var error] && error.Code == code &&
                error.Span.Start == text.LastIndexOf(token, StringComparison.Ordinal), "diagnostic " + code + " got " + string.Join(", ", result.Diagnostics.Take(2)));
        }

        void Symbols(string text, string name)
        {
            cases++;
            var model = SemanticModel.Create(Parse(text));
            var symbol = model.GetSymbolInfo(text.LastIndexOf(name, StringComparison.Ordinal));
            Require(model.Diagnostics.IsEmpty && symbol?.Definition.Start == text.IndexOf("var " + name, StringComparison.Ordinal) + 4,
                "symbol " + name);
        }

        var sum = Parse(Main("n" + Repeat("+1")));
        var additions = Bind(sum.Root)[^1].Body!;
        Require(additions.Length == 2 * depth && additions.Count(step => step.Op == "add") == depth &&
            additions[^1].Args![0] == additions[^3].Id, "left grouping");
        var right = Bind(Parse(Main(Nest("1-(", ")"))).Root)[^1].Body!;
        Require(right.Length == 2 * depth && right[^1].Args![1] == right[^2].Id, "right grouping");

        var seed = Parse(Main("n+1")).Root;
        var function = seed.Functions.Single();
        var plus = (BinaryExpressionSyntax)function.ReturnExpression!;
        ExpressionSyntax constructed = plus.Left;
        for (int i = 0; i < depth; i++) constructed = plus with { Left = constructed };
        var built = Bind(seed with { Functions = [function with { ReturnExpression = constructed }] })[^1].Body!;
        Require(built.Select(step => step.Op).SequenceEqual(additions.Select(step => step.Op)), "constructed tree");

        const string amount = "type Amount(int);";
        const string echo = "Amount Echo(Amount x){return x;}";
        string chain = Nest("Echo(", ")", "Amount(n)");
        var calls = Bind(Parse(amount + Main("value(" + chain + ")") + echo).Root)[^1].Body!;
        Require(calls.Length == depth + 2 && calls.Count(step => step.Function == "Echo") == depth &&
            calls[^1].Args![0] == calls[^2].Id + ".result", "nominal call results");
        Error(amount + Main("value(" + Nest("Echo(", ")") + ")") + echo, "MS3040", "n))");
        Error(Main(Nest("1+(", ")", "missing")), "MS3020", "missing");
        Error(Main(Nest("(", ")", "absent(n)")), "MS3011", "absent");

        foreach (string expression in new[]
        {
            "n" + Repeat("[0]"), Nest("n switch { Value(v) => ", " }"), Nest("$\"{", "}\"")
        })
        {
            cases++;
            var unsupported = SyntaxTree.ParseGiveText(new(Main(expression)));
            Require(unsupported.Diagnostics.IsEmpty && Binder.Bind(unsupported.Root).Diagnostics is
                [{ Code: "MS3060", Span: var span }] && span.Length == expression.Length, "profile diagnostic");
        }

        cases++;
        const int wrappers = 320;
        string wrapped = string.Concat(Enumerable.Repeat("Echo(", wrappers)) + "Amount(n)" + new string(')', wrappers);
        var emit = new Compilation(Parse(amount + Main("value(" + wrapped + ")") + echo)).Emit();
        Require(emit.Success && Simulator.Execute(emit.Graph!, []).Observation.Values["result"] == 1,
            "emitted nested calls");

        // The same computed argument object can occur at two source positions.
        // Each occurrence must produce its own value and effect.
        var shared = Parse(Main("add(check(n),check(n))")).Root;
        var entry = shared.Functions.Single();
        var add = (InvocationSyntax)entry.ReturnExpression!;
        var twice = add with { Arguments = [add.Arguments[0], add.Arguments[0]] };
        var effects = Bind(shared with { Functions = [entry with { ReturnExpression = twice }] })[^1].Body!;
        Require(effects is [{ Op: "check" }, { Op: "check" }, { Op: "add" }] &&
            effects[2].Args!.SequenceEqual([effects[0].Id, effects[1].Id]), "reused arguments");

        Symbols(Main(Nest("if(n){", "}else{0}", "n")), "n");
        Symbols(Main(Nest("if(", "){1}else{0}")), "n");
        Symbols("int main(){var flag=1;" + Nest("if(flag){", "}else{return 0;}", "return flag;") + "}", "flag");
        Symbols("int main(){var flag=1;" + Repeat("if(flag){return 0;}else ") + "{return flag;}}", "flag");
        var scopes = string.Concat(Enumerable.Range(0, depth).Select(i => $"serial s{i}{{"));
        Symbols("int main(){" + scopes + "var inner=1;" + Repeat("}") + "return inner;}", "inner");

        // Recovered source uses the lexical scope binder even while closing
        // delimiters are missing. A later sibling may reuse a closed name.
        string start = "int main(int input){" + new string('{', depth) + "var inner=input;var saved=inner;";
        foreach (var suffix in new[] { "", new string('}', depth) + "var inner=0;return inner;}" })
        {
            cases++;
            var text = start + suffix;
            var tree = SyntaxTree.ParseGiveText(new(text));
            var index = EditorModel.Create(tree);
            Require(tree.Diagnostics.IsEmpty == (suffix.Length > 0) &&
                index.GetSymbolInfo(start.LastIndexOf("inner", StringComparison.Ordinal))?.Definition.Start ==
                    start.IndexOf("inner", StringComparison.Ordinal) &&
                index.GetSymbolInfo(text.LastIndexOf("inner", StringComparison.Ordinal))?.Definition.Start ==
                    text.LastIndexOf("inner=", StringComparison.Ordinal), "recovered lexical scope");
        }

        // Check the path-bearing API at a depth beyond the former syntax
        // limits. Each source-map key includes its complete enclosing path.
        const int branches = 384;
        string Wrap(string code) => string.Concat(Enumerable.Repeat("if(n){", branches)) + code +
            string.Concat(Enumerable.Repeat("}else{return 0;}", branches));
        var terminal = Bind(Parse("int main(){var n=1;" + Wrap("return n;") + "}").Root)[^1];
        for (int i = 0; i < branches; i++)
        {
            Require(terminal.Op == "choose" && terminal.Else is [{ Value: 0 }], "terminal arms");
            if (i < branches - 1) terminal = terminal.Body!.Single();
        }
        Error("int main(){var n=1;" + Wrap("if(n){var local=1;return local;}else{return local;}") + "}",
            "MS3023", "local");
        Console.WriteLine($"PASS {cases} deep binding cases at expression depth {depth} and {branches} mapped branches");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Deep binding " + message);
    }
}
