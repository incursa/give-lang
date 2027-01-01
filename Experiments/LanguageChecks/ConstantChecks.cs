// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class ConstantChecks
{
    public static void Test()
    {
        void Check(bool ok, string context)
        {
            if (!ok) throw new Exception("Constant check failed for " + context);
        }

        const string declarations = """
            const bool Enabled = Size >= 42 && !false;
            const int Size = Double(21);
            int Double(int n){return n * 2;}
            const long Limit = if (Enabled) { -9223372036854775808 } else { 1 / 0 };
            """;
        const string consumer = "long main(){return Limit;}";
        var bound = DataCompiler.AnalyzeGive(SyntaxTree.ParseText(declarations + consumer));
        var scalar = bound.Scalar ?? throw new Exception(string.Join(" ", bound.Diagnostics));
        var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(scalar.Write()));
        Check(plan.Body.Steps.Length == 3 && (long)ScalarRunner.Run(plan) == long.MinValue, "folded wide literal");
        var bytes = GiveModule.Create("Limits", SyntaxTree.ParseText(declarations)).Write();
        var module = GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        Check(module.Link(SyntaxTree.ParseText(consumer)).Plan().Scalar?.Write() == plan.Write(), "linked constants");

        var collection = DataCompiler.AnalyzeGive(SyntaxTree.ParseText("""
            const int CountLimit = 16 >> 1;
            long main(lines input){
                var rows=Decode(input,Numbers.Int32);
                return Sum(Take(rows,if(CountLimit <= 8){CountLimit}else{0}));
            }
            """));
        Check(collection.Pipeline?.Take == 8, "checked stage bound " + string.Join(", ", collection.Diagnostics));

        foreach (var source in new[] {
            "const int Bad=2147483647+1;", "const int Bad=1/0;", "const long Bad=1<<32;",
            "const bool Bad=1;", "const int A=B;const int B=A;", "const int A=A;",
            "const int X=1;const int X=2;", "const int X=1;int F(){return X();}",
            "const int X=1;int F(int X){return X;}", "const int Bad=Missing;",
            "const int Bad=Fold(1,0,Step);int Step(int n,int i){return n/i;}",
            "const int Bad=F();serial int F(){return 1/0;}", "const int Bad=;", "const Bad=1;"
        })
            Check(!DataCompiler.AnalyzeGive(SyntaxTree.ParseText(source + "int main(){return 0;}")).Diagnostics.IsEmpty, source);

        var step = SyntaxTree.ParseGiveText(new SourceText(
            "const int Saved=Fold(1,0,Step);int Step(int n,int i){return n+i;}int main(){return Saved;}"));
        var folded = DataCompiler.BindGive(step);
        Check(folded.UsesBuildEvaluation && folded.Plan().Scalar is { HasFoldSteps: false } value &&
            ScalarRunner.RunChecked(value) is 0 && ScalarRunner.Run(value) is 0, "closed named fold");
        Check(DataCompiler.BindGive(step, GiveTextMode.Inline, true).Diagnostics.Any(d => d.Code == "GV2015"),
            "original layout rejects constant folds");

        var ordered = SyntaxTree.ParseGiveText(new SourceText(
            "const int Saved=F();serial int F(){return 1;}int main(){return Saved;}"));
        var pure = DataCompiler.BindGive(ordered);
        Check(pure.UsesBuildEvaluation && pure.Plan().Scalar is { } frozen && ScalarRunner.RunChecked(frozen) is 1,
            "pure ordered helper");
        Check(DataCompiler.BindGive(ordered, GiveTextMode.Inline, true).Diagnostics.Any(d => d.Code == "GV2015"),
            "original layouts retain old initialization limits");

        const string api = "namespace Api; import Limits; public bool Ready(int n){return n >= Threshold;}";
        const string limits = "namespace Limits; const int Base=21; public const int Threshold=Base*2;";
        var package = new GivePackage([new(api), new(limits)]);
        var restored = EntryPackage.Read(package.Model.Write());
        var runner = new EntryRunner(restored.Link(["Api.Ready"], [])["Api.Ready"], (_,_) => throw new Exception());
        Check(runner.Run([41]) is false && runner.Run([42]) is true, "import");
        foreach (var invalid in new[] {
            "namespace Policy; read int Read(); const int X=Read(); public int Test(){return X;}",
            "namespace Limits; public int Threshold(){return 42;}"
        })
        {
            try
            {
                if (invalid.Contains("Policy")) _ = new GivePackage([new(invalid)]);
                else _ = new GivePackage([new(api), new(invalid)], package);
            }
            catch (InvalidDataException) { continue; }
            throw new Exception("Accepted " + invalid);
        }
        Console.WriteLine("PASS constant folding, checked failure, stage bounds, module and package imports");
    }
}
