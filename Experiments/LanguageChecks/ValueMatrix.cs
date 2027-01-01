// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.MapExecution;

internal static class ValueMatrix
{
    // All seven producers yield 3. The supplementary character occupies two UTF-16 units.
    private const string Sample = "a🌱";
    private const string Record = "record R{int x;}";
    private const string Helper = "int Next(int x){return x+1;}";

    public static void Test()
    {
        foreach (var expression in new[] { "3", "local", "Next(2)", "(1+2)", "if(1){3}else{0}", "Length(src)", "r.x" })
        {
            var prefix = expression == "r.x" ? Record : "";
            var declarations = expression switch
            {
                "local" => "var local=3;", "r.x" => "var r=R(3);", _ => ""
            };
            void At(string body, int expected) =>
                Value(prefix + "int main(text src){" + declarations + body + "}" + Helper, Sample, expected);

            At($"var x={expression};return x;", 3);
            At($"return Next({expression});", 4);
            At($"return {expression};", 3);
            At($"return 17-2*{expression};", 11);
            At($"if({expression}){{return 9;}}else{{return 1/0;}}", 9);
            At($"return if({expression}<4){{9}}else{{1/0}};", 9);
            At($"return if(1){{{expression}}}else{{1/0}};", 3);
            At($"return if(0){{1/0}}else{{{expression}}};", 3);

            At($"return Narrow({expression});", 3);
            Value(prefix + "long main(text src){" + declarations + $"return {expression};}}" + Helper, Sample, 3L);

            if (expression != "Length(src)") Bound(expression, declarations, prefix);
        }

        // The same checked arithmetic and branch demand apply when folding sizes.
        Bound("Narrow(2147483648-2147483645)");
        Bound("if(0){2147483647+1}else{3}");
        // Bound folding currently supports numeric operations only. Even a closed
        // FormatInt/Length expression is outside that subset.
        foreach (var invalid in new[] { "Widen(3)", "Count(src)", "Length(FormatInt(123))",
                     "Narrow(2147483648)", "(2147483647+1)-2147483645", "if(1){1/0}else{3}" })
            Reject($"long main(lines src){{return Sum(Take(Decode(src,Numbers.Int32),{invalid}));}}");

        NumericEdges();
        RecordFields();
        Demand();
        WrongTypes();
        FlowFields();
        Console.WriteLine("PASS Give value substitutions, closed bounds, checked int and long, demand, invalid types");
        Console.WriteLine("PASS legacy Flow field substitutions");
    }

    private static void Bound(string expression, string declarations = "", string prefix = "")
    {
        var rows = Analyze(prefix + "long main(lines src){" + declarations +
            $"return Sum(Take(Decode(src,Numbers.Int32),{expression}));}}" + Helper);
        var pieces = Analyze(prefix + "indexed main(bytes src){" + declarations +
            $"return Indexed(Lengths(Segments(src,{expression})));}}" + Helper);
        if (rows.Pipeline is not { Take: 3, Reduction: "sum" } || pieces.Segments is not { Width: 3 })
            throw new InvalidOperationException($"Incorrect folded bound for {expression}.");
    }

    private static void NumericEdges()
    {
        Value("int main(){return -2147483648;}", null, int.MinValue);
        Value("long main(){return -9223372036854775808;}", null, long.MinValue);
        Value("long main(){return 9223372036854775807;}", null, long.MaxValue);
        Value("long main(int n){return n;}", int.MinValue, (long)int.MinValue);
        Value("long main(int n){return Widen(n)+1;}", int.MaxValue, 2147483648L);
        Value("long main(int n){return 1+Wide(n);}long Wide(long x){return x;}", int.MaxValue, 2147483648L);
        Value("int main(long n){return Narrow(n);}", (long)int.MinValue, int.MinValue);
        Value("int main(long n){return Narrow(n);}", (long)int.MaxValue, int.MaxValue);
        Value("int main(long n){return if(n){1}else{0};}", 1L << 32, 1);
        Value("long main(long n){return n%-1;}", long.MinValue, 0L);
        Value("int main(int n){return n%-1;}", int.MinValue, 0);
        Value("long main(long n){return n/2;}", -7L, -3L);
        Value("long main(long n){return n%2;}", -7L, -1L);
        Value("text main(long n){return FormatInt(Narrow(n));}", -3L, "-3");

        // Choose both arms, with the int on either side of the type join.
        const string wideRight = "long main(int n){return if(n){7}else{2147483648};}";
        const string wideLeft = "long main(int n){return if(n){2147483648}else{7};}";
        Value(wideRight, 1, 7L);
        Value(wideRight, 0, 2147483648L);
        Value(wideLeft, 1, 2147483648L);
        Value(wideLeft, 0, 7L);

        Overflow("int main(int n){return n+1;}", int.MaxValue);
        Overflow("int main(int n){return n-1;}", int.MinValue);
        Overflow("int main(int n){return n/-1;}", int.MinValue);
        Overflow("long main(int n){return n+1;}", int.MaxValue);
        Overflow("long main(int n){return Widen(n*2);}", int.MaxValue);
        Overflow("long main(long n){return n+1;}", long.MaxValue);
        Overflow("long main(long n){return n-1;}", long.MinValue);
        Overflow("long main(long n){return n*Widen(2);}", long.MaxValue);
        Overflow("long main(long n){return n/-1;}", long.MinValue);
        Overflow("int main(long n){return Narrow(n);}", 2147483648L);
        Overflow("int main(long n){return Narrow(n);}", -2147483649L);
    }

    private static void RecordFields()
    {
        Value(Record + "int main(){var r=R(3);return r.x;}", null, 3);
        Value(Record + "long main(int n){var r=R(n);return Widen(r.x)+1;}", int.MaxValue, 2147483648L);
        Overflow(Record + "int main(int n){var r=R(n);return r.x+1;}", int.MaxValue);

        // A projection needs only its field. Serial completion also needs the sibling.
        const string pair = "record Pair{int x;long y;}";
        const string body = "int main(int n){var p=Pair(n,2147483647+1);return p.x;}";
        Value(pair + body, 4, 4);
        Overflow(pair + "serial " + body, 4);
        Value(pair + "long main(int n){return Get(Pair(1/0,n));}long Get(Pair p){return p.y;}", -4, -4L);
        const string select = pair + "int main(int n){var r=if(n){Pair(n,1/0)}else{Pair(5,6)};return r.x;}";
        Value(select, 2, 2);
        Value(select, 0, 5);

        Value(pair + "Pair Make(int n){return Pair(n,1/0);}int main(int n){return Make(n).x+2;}", 3, 5);
        Value(pair + "long main(int n){return (if(n){Pair(0,4)}else{Pair(1/0,6)}).y;}", 0, 6L);
        Reject(pair + "int main(){return Pair(1,2).missing;}");
        Reject("int main(){return (3).missing;}");
        const string stage = Record + "int Step(int n){var r=R(n+1);return r.x;}";
        var rows = Analyze(stage + "long main(lines s){return Sum(Map(Decode(s,Numbers.Int32),Step));}");
        var pieces = Analyze(stage + "indexed main(bytes b){return Indexed(CountWhere(Segments(b,3),Step));}");
        if (rows.Pipeline?.Stages is not [{ Body: var map, Checked: true }] ||
            pieces.Segments is not { Predicate: { } test, CheckedPredicate: true } ||
            MapRunner.Run(map, [2, 3], 1) is not [3, 4] || MapRunner.Run(test, [0, 1], 1) is not [1, 2])
            throw new InvalidOperationException("Field projection in integer collection helpers.");
    }

    private static void Demand()
    {
        const string conditional = "int main(int n){var bad=2147483647+1;return if(n){n}else{bad};}";
        Value(conditional, -3, -3);
        Overflow(conditional, 0);
        Overflow("serial " + conditional, -3);

        // Forwarding helpers must not force unused arguments or dormant arms.
        const string nested = "int main(int n){return if(n){First(n,1/0)}else{if(n){1/0}else{2}};}" +
                              "int First(int x,int y){return x;}";
        Value(nested, 3, 3);
        Value(nested, 0, 2);
    }

    // Exercise the legacy binder and simulator separately from AnalyzeGive.
    private static void FlowFields()
    {
        foreach (var (body, expected) in new[]
        {
            ("var x=r.x;return x;", 3), ("return Next(r.x);", 4), ("return r.x;", 3),
            ("return r.x+1;", 4), ("if(r.x){return 1;}else{return 0;}", 1),
            ("if(1){return r.x;}else{return 0;}", 3)
        })
        {
            var source = Record + "int main(){var n=3;var r=R(n);" + body + "}" + Helper;
            var emitted = new Compilation(SyntaxTree.ParseText(source, "Fields.gv")).Emit();
            if (!emitted.Success)
                throw new InvalidOperationException($"Flow rejected {body}: {string.Join(", ", emitted.Diagnostics)}");
            var observation = Monad.Simulator.Execute(emitted.Graph!, []).Observation;
            if (observation.Failures.Length != 0 || observation.Values["result"] != expected)
                throw new InvalidOperationException($"Unexpected Flow field result in {body}.");
        }
    }

    private static void WrongTypes()
    {
        foreach (string expr in new[] { "src", "src+3", "Next(src)", "if(src){1}else{0}",
                     "if(1){3}else{src}", "Length(3)", "Narrow(src)", "Next(Widen(3))", "Widen(3)" })
            Reject($"int main(text src){{return {expr};}}" + Helper);
        Reject(Record + "int main(){var r=R(3);return r.y;}");
        Reject(Record + "int main(){var r=R(Widen(3));return r.x;}");
        Reject(Record + "int main(){var r=R(3);return r;}");
        Reject(Record + "record S{int x;}int main(){var r=if(1){R(3)}else{S(4)};return r.x;}");
        Reject("int main(){return 2147483648;}");
        Reject("long main(){return 9223372036854775808;}");
        Reject("long main(){return -9223372036854775809;}");
        Reject("int main(){return 3;}int Hidden(long x){return x;}");
    }

    private static GiveAnalysis Analyze(string source, bool reject = false)
    {
        var tree = SyntaxTree.ParseText(source, "Matrix.gv");
        var analysis = DataCompiler.AnalyzeGive(tree);
        int plans = (analysis.Scalar != null ? 1 : 0) + (analysis.Pipeline != null ? 1 : 0)
            + (analysis.Segments != null ? 1 : 0);
        if (!tree.Diagnostics.IsEmpty || analysis.Diagnostics.IsEmpty == reject || plans != (reject ? 0 : 1) ||
            analysis.Diagnostics.Any(d => d.Span.End > source.Length))
            throw new InvalidOperationException($"Unexpected Give analysis for {source}: {string.Join(", ", analysis.Diagnostics)}");
        return analysis;
    }

    private static void Reject(string source) => Analyze(source, reject: true);

    private static void Value(string source, object? input, object expected)
    {
        static string? Kind(object? value) => value switch
        {
            null => null, int => "int", long => "long", string => "text", _ => throw new ArgumentException()
        };
        var plan = Analyze(source).Scalar ?? throw new InvalidOperationException(source);
        object actual = ScalarRunner.Run(plan, input);
        if (plan.Input != Kind(input) || plan.Output != Kind(expected) || !expected.Equals(actual))
            throw new InvalidOperationException($"{source}: expected {Kind(expected)} {expected}, got {Kind(actual)} {actual}.");
    }

    private static void Overflow(string source, object input)
    {
        var plan = Analyze(source).Scalar ?? throw new InvalidOperationException(source);
        try { ScalarRunner.Run(plan, input); }
        catch (OverflowException) { return; }
        throw new InvalidOperationException($"Expected overflow in {source} with {input}.");
    }
}
