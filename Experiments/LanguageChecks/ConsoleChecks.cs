// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class ConsoleChecks
{
    const string Header = "namespace Learn; import Give.Console; ";

    static GiveAnalysis Analyze(string code) =>
        DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(code, "Lesson.gv")));

    public static void Test()
    {
        var program = Analyze(Header + """
            public int main(int n) {
                Console.WriteLine("Hello, Give!" + " Me");
                if (n > 0) {
                    Console.WriteLine(Labels.Success());
                    return 0;
                } else {
                    Console.WriteLine("empty");
                    return 3;
                }
            }
            static class Labels {
                text Success() { return "ok\n\"✅\""; }
            }
            """);
        if (program.Entries == null) throw new Exception(string.Join(" ", program.Diagnostics));
        var package = EntryPackage.Read(program.Entries.Write());
        var binding = new HostBinding(new("host.Learn.Console.WriteLine", ["text"], "int", Effect.Ordered, "stdout"), "stdout");
        var linked = package.Link(["Learn.main"], [binding])["Learn.main"];
        var lines = new List<string>();
        var runner = new EntryRunner(linked, (_, args) => { lines.Add((string)args[0]); return 0; });
        foreach (var guided in new[] { true, false })
        foreach (int n in new[] { 1, 0 })
        {
            lines.Clear();
            var exit = (int)(guided ? runner.Run([n]) : runner.RunChecked([n]));
            if (exit != (n == 1 ? 0 : 3) || !lines.SequenceEqual(["Hello, Give! Me", n == 1 ? "ok\n\"✅\"" : "empty"]))
                throw new Exception("Console order, guard, literal or status changed.");
        }
        var nested = Analyze(Header + """
            public int main(int n) {
                if (n < 0) { Console.WriteLine("negative"); return 1; }
                else if (n > 0) {
                    var message = "positive";
                    if (n == 1) { Console.WriteLine("one"); return 2; }
                    else { Console.WriteLine(message); return 3; }
                } else { Console.WriteLine("zero"); return 4; }
            }
            """);
        if (nested.Entries == null) throw new Exception(string.Join(" ", nested.Diagnostics));
        var branch = EntryPackage.Read(nested.Entries.Write()).Link(["Learn.main"], [binding])["Learn.main"];
        var nestedRunner = new EntryRunner(branch, (_, args) => { lines.Add((string)args[0]); return 0; });
        foreach (bool guided in new[] { true, false })
        foreach (var (n, status, line) in new[] { (-1,1,"negative"), (1,2,"one"), (2,3,"positive"), (0,4,"zero") })
        {
            lines.Clear();
            var actual = guided ? nestedRunner.Run([n]) : nestedRunner.RunChecked([n]);
            if (!actual.Equals(status) || !lines.SequenceEqual([line])) throw new Exception("Nested console guard");
        }
        var pure = Analyze("int main(){return Math.Twice(3);} static class Math{int Twice(int n){return n*2;}}");
        if (pure.Scalar == null || !ScalarRunner.Run(pure.Scalar, null).Equals(6))
            throw new Exception("Static call in scalar source failed. " + string.Join(" ", pure.Diagnostics));

        var concat = Analyze("""
            text main(text name) {
                var first = "" + name;
                return "👋 " + first + Suffix(2 + 3 * 4);
            }
            text Suffix(int n) { return ": " + FormatInt(n); }
            """);
        if (concat.Scalar == null) throw new Exception(string.Join(" ", concat.Diagnostics));
        var text = ScalarPlan.Read(System.Text.Encoding.UTF8.GetBytes(concat.Scalar.Write()));
        if (!ScalarRunner.Run(text, "Zoë").Equals("👋 Zoë: 14") ||
            !ScalarRunner.RunChecked(text, "Zoë").Equals("👋 Zoë: 14"))
            throw new Exception("Text addition or arithmetic precedence changed.");

        foreach (var invalid in new[] {
            """text main(){return 1 + "a";}""",
            """text main(){return "a" + true;}""",
            """text main(){return "a" - "b";}""",
            """namespace Learn; public int main(){Console.WriteLine("oops");return 0;}""",
            Header + """public text main(){return "oops";}""",
            Header + "public int main(){Console.WriteLine(1,2);return 0;}",
            Header + """public int main(){return Console.WriteLine("receipt");}""",
            Header + """public int main(){return 0;} int Log(){Console.WriteLine("hidden");return 0;}""",
            Header + """public int main(){Console.WriteLine("\q");return 0;}""",
            "int main(){return 0;} static class A{int X(){return 1;}} static class A{int Y(){return 2;}}",
            "int main(){Math.Twice(2);return 0;} static class Math{int Twice(int n){return n*2;}}"
        })
            if (Analyze(invalid).Diagnostics.IsEmpty) throw new Exception("Accepted invalid source " + invalid);
    }
}
