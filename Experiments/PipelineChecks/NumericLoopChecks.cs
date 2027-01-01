// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.Library;
using Monad.MapExecution;

internal static partial class NumericChecks
{
    private static void NumericLoops()
    {
        static ScalarPlan Source(string source)
        {
            var analysis = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(source, "Loop.gv")));
            if (analysis.Scalar == null || !analysis.Diagnostics.IsEmpty)
                throw new Exception(source + "\n" + string.Join("\n", analysis.Diagnostics));
            return ScalarPlan.Read(Encoding.UTF8.GetBytes(analysis.Scalar.Write()));
        }
        static IEnumerable<long[]> Range(int start, int count) =>
            Enumerable.Range(start, count).Select(n => new long[] { n });
        static void Unsupported(ScalarPlan plan, string code, string detail)
        {
            foreach (var emit in new Func<ScalarPlan, byte[]>[] { Cil.EmitNumeric, NumericWasm.Emit })
                try { emit(plan); throw new Exception("Expected target refusal for " + detail); }
                catch (InvalidDataException ex) when (ex.Message.Contains(code) && ex.Message.Contains(detail)) { }
        }

        // Immutable byte iteration uses the same schedule for inline and
        // external sources. The chosen view and its length depend on the call.
        Verify(Source("""
            const bytes Values = Unhex("00013280ff");
            int main(int stop) {
                var view = if (stop < 0) { Values[2..] } else { Values[..4] };
                var total = 0;
                foreach (var item in view) {
                    if (item == stop) { break; }
                    if (item == 1) { continue; }
                    total = total + item;
                }
                return total;
            }
            """), Range(-2, 260));
        Verify(Source("""
            const bytes Values = Unhex("000180ff");
            int main(int n) {
                var total = 0;
                for (var i=0; i<n; i++) {
                    foreach (var b in Values) {
                        if (b == n) { break; }
                        total = total + b;
                    }
                }
                return total;
            }
            """), Range(-1, 15));

        // A bound fault precedes the initial value, even if both would fail.
        // A skipped body does not exempt the initial value.
        Verify(Source("""
            int main(int n) {
                var sum = Require(n != 0, 12 / (n+1));
                for (var i=0; i<5/n; i++) { sum=sum+i; }
                return sum;
            }
            """), Range(-10, 21));

        // An inline type test, a captured Boolean and a local reader
        // must preserve the exact checked branch and the dormant sibling.
        Verify(Source("""
            shape Active {int value; requires Valid;}
            bool Valid(int value){return value != 0;}
            record Item {int value; int spare;}
            record Job {Item data; int runs;}
            int main(int n){
                var job=Job(Item(n,1/0),3);
                var read=(int x)=>x+12/job.data.value;
                var total=0;
                for(var i=0;i<job.runs;i++){
                    var ok=(job.data is Active);
                    if(!ok){continue;}
                    total=read(total);
                }
                return total;
            }
            """), Range(-32,65));

        // Calls under separate sibling loops have different step storage.
        // Both refer to a single outer result that itself requires iteration.
        Verify(Source("""
            int main(int n){
                var amount=0;
                for(var p=0;p<n;p++){amount=amount+1;}
                var total=0;
                for(var i=0;i<n;i++){
                    var inner=0;
                    for(var j=0;j<2;j++){inner=inner+i+amount;}
                    total=total+inner;
                }
                for(var k=0;k<2;k++){total=total+amount;}
                return total;
            }
            """), Range(-2,25));

        // This exposes a stale visit flag. The first demand of x alternates
        // between a conditional read and the unconditional read after a join.
        var joined = Source("""
            int main(int n) {
                var sum=0;
                for (var i=0; i<n; i++) {
                    var x=i+1;
                    var selected=if(i%2==0){x}else{0};
                    sum=sum+selected+x;
                }
                return sum;
            }
            """);
        Verify(joined, Range(-3, 50));

        // The outer producer is shared in one visit and fresh next time.
        // A zero divisor on the skipped row must remain dormant.
        Verify(Source("""
            int main(int n) {
                var total=0;
                for (var row=0; row<n; row++) {
                    var rate=12/(row-2);
                    var subtotal=0;
                    for (var i=0; i<row+2; i++) {
                        if (row==2) { break; }
                        if (i==0) { continue; }
                        subtotal=subtotal+rate+row;
                    }
                    total=total+subtotal;
                }
                return total;
            }
            """), Range(-3, 23));

        foreach (var op in new[] { "a+v", "a-v", "a*v", "a/v", "a%v", "a>>i", "RotateLeft(a,i)" })
        {
            var plan = Source($$"""
                record Bounds { long start; long value; int count; }
                long main(Bounds p) {
                    var a=p.start;
                    var v=p.value;
                    for(var i=0;i<p.count;i++){ a={{op}}; }
                    return a;
                }
                """);
            Verify(plan, from start in new[] { long.MinValue, -1, 0, 3, long.MaxValue }
                         from value in new long[] { -2, -1, 0, 1, long.MaxValue }
                         from count in new long[] { -1, 0, 1, 3, 65 }
                         select new[] { start, value, count });
        }

        var near = Source("""
            int main(int n) {
                var total=2147155967;
                for (var i=0; i<n; i++) { total=total+5; }
                return total;
            }
            """);
        Verify(near, [[0], [1], [65535], [65536], [65537]]);
        var stop = Source("""
            int main(int n) {
                var s=0;
                for (var i=0; i<2147483647; i++) {
                    if (i==n) { break; }
                    s=s+5;
                }
                return s;
            }
            """);
        Verify(stop, [[0], [1], [3], [65535], [65536]]);

        // Compare the exact admitted prefix at the source boundary with the
        // independent expected state and the generated answer. Failing
        // to skip the update on break would divide by zero even at n=0.
        var prefix = Source("""
            int main(int n) {
                var visits=0;
                for (var i=0; i<2147483647; i++) {
                    if (i==n) { break; }
                    visits=visits+((n-i)/(n-i));
                }
                return visits;
            }
            """);
        var counts = new int[] { 0, 1, 3, 8, 127 };
        foreach (int n in counts)
        {
            var events = new List<IterationEvent>();
            var answer = ScalarRunner.RunChecked(prefix, n, default, new(n + 1, events.Add));
            if (!answer.Equals(n) || events.Count != n + 3 || events[^1].Phase != IterationPhase.Close ||
                events[^1].Visits != n + 1 || !events.Skip(1).Take(n + 1).Select(e => e.Visits)
                    .SequenceEqual(Enumerable.Range(1, n + 1)))
                throw new Exception("Incorrect break prefix.");
        }
        Verify(prefix, counts.Select(n => new long[] { n }));

        // Direct models exercise forms not required of any particular source lowering.
        static Activity Arg(int n, string kind) => new(n, Form.Argument, "Parameter", kind, [], [], [], Literal: n-1);
        static Activity Const(int n, int value) => new(n, Form.Constant, "Const", "int", [], [], [], Literal: value);
        static Activity Apply(int n, string op, string type, params int[] ids) => new(n, Form.Apply, op, type, [.. ids], [], []);
        static ScalarPlan Loop(Plan main, Plan body) => new(main, [new("Step", body)]);

        // Count the stopping visit itself in the model. Reaching even one
        // surplus visit fails a contract. Returning before the final update
        // loses one from the answer. This witness survives emission with
        // no instrumentation or extra imports in either deployed target.
        var witnessMain = Plan.Create([Arg(1, "int"), Const(2, int.MaxValue), Const(3, 0),
            Apply(4, "Iterate.Step", "int", 2, 3, 1)], 4);
        var witnessStep = Plan.Create([Arg(1, "int"), Arg(2, "int"), Arg(3, "int"), Const(4, 1),
            Apply(5, "Same", "bool", 2, 3), Apply(6, "AtMost", "bool", 2, 3), Apply(7, "Flag", "int", 6),
            Apply(8, "Add", "int", 1, 4), Apply(9, "Require", "int", 7, 8),
            Apply(10, "IterationResult", "iteration.int", 5, 9)], 10);
        var witness = Loop(witnessMain, witnessStep);
        int[] stops = [0, 1, 3, 32, 65535, 65536];
        foreach (int n in stops)
        {
            int visits = 0;
            var got = ScalarRunner.RunChecked(witness, n, default, new(n + 1, e =>
            {
                if (e.Phase == IterationPhase.Visit && ++visits != e.Visits) throw new Exception("Visit sequence");
            }));
            if (visits != n + 1 || !got.Equals(visits)) throw new Exception("Missing stopping visit");
        }
        Verify(witness, stops.Select(n => new long[] { n }));

        // Stop aliases the OLD state. The new state must still be installed.
        var boolMain = Plan.Create([Arg(1, "int"), Const(2, 0), Apply(3, "Truth", "bool", 2),
            Apply(4, "Iterate.Step", "bool", 1, 3)], 4);
        var flip = Plan.Create([Arg(1, "bool"), Arg(2, "int"), Apply(3, "Not", "bool", 1),
            Apply(4, "IterationResult", "iteration.bool", 1, 3)], 4);
        Verify(Loop(boolMain, flip), [[-1], [0], [1], [2], [3], [int.MaxValue]]);

        // The one and only step stops. Its next value still fails, unless
        // a selected completion edge on the terminal has already failed.
        var main = Plan.Create([Arg(1, "int"), Const(2, 0), Apply(3, "Iterate.Step", "int", 1, 2, 1)], 3);
        var terminal = Plan.Create([Arg(1, "int"), Arg(2, "int"), Arg(3, "int"), Const(4, 1),
            Apply(5, "Same", "bool", 3, 4), Apply(6, "Flag", "int", 5),
            Apply(7, "Div", "int", 4, 2) with { Guards = [6] },
            Apply(8, "Truth", "bool", 4), Const(9, int.MaxValue), Apply(10, "Add", "int", 9, 4),
            Apply(11, "IterationResult", "iteration.int", 8, 10) with { After = [7] }], 11);
        Verify(Loop(main, terminal), [[-1], [0], [1], [2], [int.MaxValue]]);

        // One step definition shared by two distinct calls still gets two states.
        var twice = Plan.Create([Arg(1, "int"), Const(2, 2), Const(3, 10),
            Apply(4, "Iterate.Step", "int", 1, 2, 3),
            Apply(5, "Iterate.Step", "int", 1, 4, 4), Apply(6, "Sub", "int", 5, 4)], 6);
        var update = Plan.Create([Arg(1, "int"), Arg(2, "int"), Arg(3, "int"), Const(4, 0),
            Apply(5, "Truth", "bool", 4), Apply(6, "Add", "int", 1, 3),
            Apply(7, "IterationResult", "iteration.int", 5, 6)], 7);
        Verify(Loop(twice, update), Range(-2, 50));

        // Validate dormant instructions in every private definition before emission.
        var hidden = Plan.Create([Arg(1, "int"), Arg(2, "int"), Arg(3, "int"), Const(4, 0),
            Apply(5, "Truth", "bool", 4), Apply(6, "Recover", "int", 1, 3),
            Apply(7, "IterationResult", "iteration.int", 5, 1)], 7);
        Unsupported(Loop(main, hidden), "GV3010", "Recover (int) at Step slot 6");
        Unsupported(Source("int main(int n){return Fold(n,0,Next);} int Next(int x,int i){return x+i;}"),
            "GV3010", "Fold.");
        Verify(Source("""
            int main(int n) {
                var total=0;
                var scale=1;
                for (var i=0; i<n; i++) { total=total+scale; scale=scale+1; }
                return total;
            }
            """), Range(-3, 34));
        NumericState(Source);
        SharedProjections(Source);
        Unsupported(Source("""
            int main(int n){
                var a=0;
                var b=n;
                for(var k=0;k<2;k++){
                    var x=0;
                    for(var j=0;j<n;j++){x+=j;}
                    a=x+b;
                    b++;
                }
                return a;
            }
            """), "GV3010", "additional loop");

        // A later visit can replace the running total. The nested sum on
        // a discarded prefix must never be scheduled just to save space.
        Unsupported(Source("""
            int main(int n){
                var sum=0;
                var count=0;
                for(var i=0;i<3;i++){
                    var row=0;
                    for(var j=0;j<2;j++){row+=1/(n-i);}
                    sum=if(i==1){0}else{sum+row};
                    count++;
                }
                return sum+count;
            }
            """), "GV3010", "additional loop");

        // The seed of a nested reduction can follow a failing header.
        // Its mere presence doesn't prove a strict prior-state chain.
        Unsupported(Source("""
            int main(int n){
                var total=n;
                var visits=0;
                for(var i=0;i<3;i++){
                    for(var j=0;j<4/(n-i);j++){total+=j;}
                    visits++;
                }
                return total+visits;
            }
            """), "GV3010", "additional loop");

        var calls = new List<Activity> { Arg(1, "int"), Const(2, 0) };
        for (int i=3; i<=19; i++) calls.Add(Apply(i, "Iterate.Step", "int", 1, i-1));
        var wide = new List<Activity> { Arg(1, "int"), Arg(2, "int"), Const(3, 0), Apply(4, "Truth", "bool", 3) };
        for (int i=5; i<256; i++) wide.Add(Const(i, i));
        wide.Add(Apply(256, "IterationResult", "iteration.int", 4, 1));
        Unsupported(Loop(Plan.Create([.. calls], calls.Count), Plan.Create([.. wide], 256)), "GV3011", "specialization");
    }
}
