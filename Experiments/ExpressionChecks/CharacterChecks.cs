// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class CharacterChecks
{
    public static void Run()
    {
        const string text = "A🎸e\u0301\0\U0010FFFF";
        var letters = text.EnumerateRunes().ToArray();
        foreach (bool reverse in new[] { false, true })
        {
            var read = Compile("char main(int i){return \"A🎸e\\u0301\\u0000\U0010FFFF" +
                "\"[" + (reverse ? "^" : "") + "i];}");
            foreach (int i in new[] { int.MinValue, -1, 0, 1, 2, 3, 4, 5, 6, 7, int.MaxValue })
            {
                long at = reverse ? letters.Length - (long)i : i;
                read(i, at >= 0 && at < letters.Length ? letters[at] : ScalarFailure.Bounds);
            }
        }
        Compile("char main(string s){return s[0];}")("", ScalarFailure.Bounds);
        Compile("char main(text s){return s[^1];}")("", ScalarFailure.Bounds);
        Compile("char main(int i){return \"a\"[i+1];}")(int.MaxValue, ScalarFailure.Overflow);
        Compile("int main(string s){return Length(s)*100 + CodePointCount(s);}")(text, 806);
        Compile("string main(string s){return $\"{s[1]}{s[^1]}\";}")("a🎸b", "🎸b");
        Compile("char main(string s){return if(false){s[1/0]}else{'x'};}")("", new Rune('x'));
        Compile("char main(int i){return Last;} const char Last=\"a🎸\"[^1];")(0, new Rune(0x1f3b8));
        Compile("char main(string s){var f=(string t)=>t[^1]; return f((if(true){s}else{\"\"}));}")
            ("a🎸", new Rune(0x1f3b8));
        Reads();
        Console.WriteLine("PASS Unicode scalar indices, signed limits, constants, UTF-16 length and single-demand reads");
    }

    private static Action<object, object> Compile(string body)
    {
        var source = new SourceText("namespace Letters; public " + body, "Letters.gv");
        var bound = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(source));
        if (bound.Scalar == null) throw new Exception(body + " " + string.Join(" ", bound.Diagnostics));
        var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(bound.Scalar.Write()));
        var model = EntryPackage.Read(new GivePackage([source]).Model.Write());
        var runner = new EntryRunner(model.Link(["Letters.main"], [])["Letters.main"], (_, _) => throw new Exception());
        return (input, wanted) =>
        {
            Check(() => ScalarRunner.RunChecked(plan, input));
            Check(() => ScalarRunner.Run(plan, input));
            Check(() => runner.RunChecked([input]));
            Check(() => runner.Run([input]));
            void Check(Func<object> get)
            {
                object value;
                try { value = get(); }
                catch (Exception e) when (ScalarRunner.Classify(e) is { } fault) { value = fault; }
                if (!value.Equals(wanted)) throw new Exception($"{body}: {input} gave {value}, expected {wanted}");
            }
        };
    }

    private static void Reads()
    {
        const string code = """
            namespace Letters;
            read string Source(int id);
            read int Position(int id);
            public char Pick(int mode) {
                if(mode == 0){return 'x';}
                return Source(1)[^Position(2)];
            }
            """;
        var entry = new GivePackage([new(code, "Letters.gv")]).Model.Link(["Letters.Pick"], [
            new HostBinding(new("host.Letters.Source", ["int"], "text", Effect.Read)),
            new HostBinding(new("host.Letters.Position", ["int"], "int", Effect.Read))
        ])["Letters.Pick"];
        foreach (bool guided in new[] { false, true })
        foreach (int mode in new[] { 0, 1, 2, 3 })
        {
            List<int> calls = [];
            var runner = new EntryRunner(entry, (_, values) =>
            {
                int id = (int)values[0];
                calls.Add(id);
                if (mode == 3 || mode == 2 && id == 2) throw new IOException("failed " + id);
                return id == 1 ? "x🎸" : 1;
            });
            object actual;
            try { actual = guided ? runner.Run([mode]) : runner.RunChecked([mode]); }
            catch (IOException error) { actual = error.Message; }
            object wanted = mode switch { 0 => new Rune('x'), 1 => new Rune(0x1f3b8), 2 => "failed 2", _ => "failed 1" };
            if (!actual.Equals(wanted) || !calls.SequenceEqual(mode == 0 ? [] : new[] { 1, 2 }))
                throw new Exception($"Character read {mode} got {actual}, calls {string.Join(",", calls)}");
        }
    }
}
