// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class ReplayChecks
{
    private static ScalarReplay Trace(string source, object? input = null)
    {
        var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseText(source));
        var plan = result.Scalar ?? throw new Exception(string.Join(", ", result.Diagnostics));
        return ScalarRunner.Trace(ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write())), input);
    }

    private static void Check(bool condition)
    {
        if (!condition) throw new Exception("Inconsistent scalar replay.");
    }

    public static void Test()
    {
        var cached = Trace("int main(){var a=Attempt(1/0);return a.error+a.value;}");
        Check(cached.Failure == null && cached.Events.Single(e => e.Phase == "fault") is
            { Operation: "Div", HandledBy: "Attempt", Value: "DivisionByZero" });
        Check(cached.Events.Count(e => e.Caught == "DivisionByZero") == 2);

        var nested = Trace("int main(){var a=Attempt(Recover(2147483647+1,1/0));return a.error;}");
        Check(nested.Failure == null && nested.Events.Single(e => e.Operation == "Recover") is
            { Phase: "fault", Value: "DivisionByZero", Caught: "Overflow", HandledBy: "Attempt" });
        Check(nested.Events.Single(e => e.Operation == "Add").HandledBy == "Recover");
        Check(nested.Events.Single(e => e.Operation == "Div").HandledBy == "Attempt");

        var escapes = Trace("int main(){var bad=1/0;return Recover(bad,bad);}");
        Check(escapes.Failure == ScalarFailure.DivisionByZero &&
            escapes.Events[^1] is { Phase: "fault", HandledBy: null, Caught: "DivisionByZero" } &&
            escapes.Events[^2] is { Phase: "fault", HandledBy: "Recover" });
        var ordinary = Trace("int main(){return Recover(4,1/0);}");
        Check(ordinary.Events.All(e => e.HandledBy == null && e.Caught == null && e.Phase != "fault"));

        var states = Trace("""
            record Pair {int x; long y;}
            Pair Step(Pair p,int i){return Pair(Narrow(p.y),p.x);}
            int main(){var p=Fold(2,Pair(1,2),Step);return p.x;}
            """);
        Check(states.Events.Single(e => e.Operation == "Pack" && e.Iteration == 0).Fields
            is ["int 2", "long 1"]);
        Check(states.Events.Single(e => e.Operation == "Pack" && e.Iteration == 1).Fields
            is ["int 1", "long 2"]);
        var wide = Trace("""
            record Wide {int a;int b;int c;int d;int e;int f;int g;int h;int i;}
            Wide Step(Wide s,int j){return s;}
            int main(){var p=Fold(0,Wide(1,2,3,4,5,6,7,8,9),Step);return p.i;}
            """);
        Check(wide.Events.Single(e => e.Operation == "Pack") is { Value: "9 fields", Fields.Length: 8 });
        var data = new byte[1048576];
        var buffers = Trace("""
            record Data { text name; bytes b; lines parts; }
            Data Step(Data s,int i){return s;}
            int main(bytes input){
                var label=CodePoint(65);
                var p=Fold(1,Data(label,input,SplitLines(label)),Step);
                return ByteCount(Slice(p.b,1,3));
            }
            """, data);
        Array.Fill(data, (byte)255);
        Check(buffers.Events.Single(e => e.Operation == "Slice") is { Value: "3 borrowed bytes", Fields: null });
        Check(buffers.Events.Where(e => e.Operation == "SplitLines").All(e => e.Fields == null));
        Check(buffers.Events.Single(e => e.Operation == "Pack" && e.Iteration == 0).Fields
            is ["1 UTF-16 units", "1048576 bytes", "1 lines"]);
        var clipped = Trace("int main(text s){return Length(s);}", new string('x', 1048576));
        Check(clipped.Events.First().Value == "1048576 UTF-16 units");

        string large = new('x', 1048576);
        Check(Trace("TextResult main(text s){return Attempt(s);}", large).Events[^1].Value == "success");
        Check(Trace("TextOption main(text s){return Optional(1,s);}", large).Events[^1].Value == "present");
        Check(Trace("IntOption main(){return Optional(0,1/0);}").Events[^1].Value == "absent");
        Check(Trace("IntResult main(){return Attempt(1/0);}").Events[^1].Value == "error 2");

        var truncated = Trace("""
            int Step(int s,int i){return Recover(1/0,s+1);}
            int main(){return Fold(4096,0,Step)/0;}
            """);
        Check(truncated is { Truncated: true, Failure: ScalarFailure.DivisionByZero, Events.Length: 4096 });
        Check(truncated.Events.Where(e => e.Phase == "fault").All(e => e.HandledBy == "Recover"));
        Console.WriteLine("PASS scalar replay snapshots, captured and escaping failures, cache and truncation");
    }
}
