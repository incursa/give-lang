// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class ExpressionEvidenceChecks
{
    public static void Run()
    {
        // The expression supplies the type. Its result is kept in a var before
        // the return, and the exact inferred type is checked at the callee.
        const string Id = "namespace App;private T Id<T>(T value){return value;}";
        int count = 0;
        void Verify(string expression, string type, object expected)
        {
            SourceText Source(string arguments) => new(Id + "public " + type +
                " main(int n){var result=Id" + arguments + "(" + expression + ");return result;}", "App.gv");
            var source = Source("");
            var explicitSource = Source("<" + type + ">");
            var baseline = new GivePackage([explicitSource]);
            var actual = new GivePackage([source], baseline);
            var syntax = actual.SourceTree(source.Path)!;
            var call = syntax.Root.DescendantNodes().OfType<InvocationSyntax>().Single(c => c.Name.Text == "Id");
            if (actual.InferredArgumentAt(source.Path, call.Name.Span) != type || call.TypeArgument != null ||
                syntax.ToFullString() != source.Text) throw new Exception("Wrong inference site for " + expression);
            if (!actual.Model.Write().SequenceEqual(baseline.Model.Write()))
                throw new Exception("Different package for " + expression);

            ScalarPlan Plan(SourceText file)
            {
                var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(file));
                return result.Scalar ?? throw new Exception(expression + " " + string.Join("\n", result.Diagnostics));
            }
            var plan = Plan(source);
            if (plan.Write() != Plan(explicitSource).Write()) throw new Exception("Different plan for " + expression);
            var runner = new EntryRunner(actual.Model.Link(["App.main"], [])["App.main"],
                (_, _) => throw new Exception("Unexpected host call."));
            foreach (object result in new[] { ScalarRunner.RunChecked(plan, 3), ScalarRunner.Run(plan, 3),
                         runner.RunChecked([3]), runner.Run([3]) })
            {
                if (!expected.Equals(result)) throw new Exception($"{expression} expected {expected}, got {result}.");
                count++;
            }
        }

        Verify("n<4", "bool", true);
        Verify("n>=3", "bool", true);
        Verify("n==3||1/(n-3)>0", "bool", true);
        Verify("!(n==3)&&1/(n-3)>0", "bool", false);
        Verify("n+(~n)", "int", -1);
        Verify("(long)n+1L", "long", 4L);
        Verify("4294967295u", "uint", uint.MaxValue);
        Verify("'🎻'", "char", new Rune(0x1f3bb));
        Verify("\"x界\"[1]", "char", new Rune('界'));
        Verify("\"a🎻z\"[1..2]", "text", "🎻");
        Verify("Utf8(\"🎻\")[0]", "int", 240);
        Verify("Utf8(\"abc\")[1..][0]", "int", 98);
        Verify("\"x\"+\"y\"", "text", "xy");
        Verify("Count(Append(int[](),n))", "int", 1);
        Verify("ByteCount(Utf8(\"🎻\"))", "int", 4);
        Verify("n<<1", "int", 6);
        Verify("n[0]", "bit", new Bit(1));
        Verify("if(n!=0){1/n}else{0}", "int", 0);

        // Resolve the entire producer, including ordinary checked conversions.
        Verify("n+1L", "long", 4L);
        Verify("if(n>0){n}else{1L}", "long", 3L);

        // A failed producer still has its own use-site diagnostic.
        foreach (string expression in new[] { "NoSuch(n)" })
        {
            var file = new SourceText(Id + "public long main(int n){return Id(" + expression + ");}", "App.gv");
            var binding = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(file));
            if (binding.Scalar != null || !binding.Diagnostics.Any(d => d.Code == "MS5106" && d.Span.Start == file.Text.IndexOf("NoSuch", StringComparison.Ordinal)))
                throw new Exception("Unexpected inference for " + expression);
            count++;
        }
        Console.WriteLine($"PASS {count} exact operand executions and inference refusals");
    }
}
