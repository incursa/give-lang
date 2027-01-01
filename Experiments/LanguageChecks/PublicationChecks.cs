// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class PublicationChecks
{
    private static void Check(bool test)
    {
        if (!test) throw new Exception("Record publication invariant failed");
    }

    private static ScalarPlan Compile(string source)
    {
        var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseText(source));
        if (result.Scalar == null) throw new Exception(source + " " + string.Join(" ", result.Diagnostics));
        var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(result.Scalar.Write()));
        Check(plan.Version == ScalarPlan.RecordSchema);
        return plan;
    }

    public static void Test()
    {
        const string pair = "record Pair{int a;long b;}";
        var raw = Compile(pair + "Pair main(int x){return Pair(x,8/x);}");
        var capture = Compile(pair + "serial PairResult main(int x){var r=Attempt(Pair(x,8/x));return r;}");
        var recover = Compile(pair + "Pair main(int x){return Recover(Pair(7,8/x),Pair(42,2/(x-2)));}");
        var extract = Compile(pair + "Pair main(int x){var r=Attempt(Pair(5,8/x));return r.value;}");
        var resolve = Compile(pair + "serial int main(int x){return Resolve(Attempt(Pair(x,8/x)),Good,Bad);}" +
            "int Good(Pair p){return p.a;}int Bad(int error){return 0-error;}");
        var constrained = Compile("shape Layout{int x;requires Valid;}record Positive extends Layout{}int Valid(int x){return if(0<x){1}else{0};}" +
            "PositiveResult main(int x){return Attempt(Positive(x));}");
        var owned = Compile("record Blob{bytes a;bytes b;}Blob main(bytes b){return Blob(b,b);}");
        foreach (var run in new Func<ScalarPlan, object?, object>[] { ScalarRunner.Run, ScalarRunner.RunChecked })
        {
            Check(run(raw, 4) is PublishedRecord {Type:"Pair"} p && p.Fields["a"] is 4 && p.Fields["b"] is 2L);
            Check(run(capture, 4) is PublishedResult {Error:0, Value:PublishedRecord value} && value.Fields["b"] is 2L);
            Check(run(capture, 0) is PublishedResult {Error:2, Value:null});
            Check(run(recover, 0) is PublishedRecord fallback && fallback.Fields["a"] is 42 && fallback.Fields["b"] is -1L);
            Check(run(recover, 2) is PublishedRecord first && first.Fields["a"] is 7 && first.Fields["b"] is 4L);
            Check(run(resolve, 0) is -2 && run(resolve, 2) is 2);
            Check(run(constrained, -1) is PublishedResult {Error:4, Value:null});
            byte[] input = [5];
            var blob = (PublishedRecord)run(owned, input);
            ((byte[])blob.Fields["a"])[0] = 9;
            Check(input[0] == 5 && ((byte[])blob.Fields["b"])[0] == 5);
        }
        Check(ScalarRunner.TryRun<PublishedRecord>(raw, 0) is ScalarResult<PublishedRecord>.Failure {Kind:ScalarFailure.DivisionByZero});
        Check(ScalarRunner.TryRun<PublishedRecord>(extract, 0) is ScalarResult<PublishedRecord>.Failure {Kind:ScalarFailure.Contract});
        foreach (var (plan, label) in new[] {(recover, "Recover"), (capture, "Attempt")})
        {
            var replay = ScalarRunner.Trace(plan, 0);
            Check(replay.Failure == null && replay.Events.Any(e => e.HandledBy == label));
        }
        var module = GiveModule.Create("Pairs", SyntaxTree.ParseText(pair + "PairResult Id(PairResult p){return p;}"));
        Check(module.Link(SyntaxTree.ParseText("PairResult main(){return Id(Attempt(Pair(1,2)));}")).Plan().Scalar != null);
        Check(!module.Link(SyntaxTree.ParseText("record PairResult{int a;}PairResult main(){return Id(PairResult(1));}"))
            .Diagnostics.IsEmpty);
        Console.WriteLine("PASS checked atomic record publication, ownership, recovery, guarded extraction and replay");
    }
}
