// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.MapExecution;

public static class ColumnStudyChecks
{
    private static string Source(string relative)
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
            for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, relative))) return File.ReadAllText(Path.Combine(dir.FullName, relative));
        throw new FileNotFoundException(relative);
    }

    private static ScalarPlan Compile(string code)
    {
        var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(code, "Columns.gv")));
        if (result.Scalar is not { } scalar) throw new Exception(string.Join("\n", result.Diagnostics));
        return ScalarPlan.Read(Wire(scalar));
    }

    private static byte[] Wire(ScalarPlan p) => Encoding.UTF8.GetBytes(p.Write());

    public static int Run()
    {
        int checks = 0;
        void Check(bool ok, string label)
        {
            if (!ok) throw new Exception(label);
            checks++;
        }

        ColumnStudy.Report Verify(ScalarPlan program, SafetyVerdict verdict, params int[] points)
        {
            var bytes = Wire(program);
            var report = ColumnStudy.Analyze(bytes);
            Check(report.Verdict == verdict && program.Proof.UsesDynamicChecks && Wire(program).SequenceEqual(bytes),
                $"expected {verdict}, got {report.Verdict} for {string.Join(' ',program.Body.Steps.Select(s => s.Activity.Name))}");
            if (verdict == SafetyVerdict.Unknown)
            {
                Check(report.Cover.IsEmpty, "partial proof");
                return report;
            }
            long next = program.Input == "char" ? 0 : int.MinValue;
            foreach (var part in report.Cover)
            {
                if (program.Input == "char" && next == 0xd800) next = 0xe000;
                Check(part.Inputs.Low == next && part.Inputs.High >= next, "gap or overlap");
                next = (long)part.Inputs.High + 1;
                foreach (var read in part.Reads)
                    Check(read.Failure switch
                    {
                        null => read.Count >= 0 && (read.Index == null ||
                            read.Index.Value.Low >= 0 && read.Index.Value.High < read.Count),
                        ScalarFailure.Bounds => read.Count != null && read.Index is { } r &&
                            (read.Count == 0 || r.High < 0 || r.Low >= read.Count),
                        ScalarFailure.InvalidValue => read.Count == null,
                        _ => false
                    }, "unsound transfer");
                foreach (int point in points.Append(part.Inputs.Low).Append(part.Inputs.High).Distinct()
                    .Where(n => n >= part.Inputs.Low && n <= part.Inputs.High))
                {
                    object input = program.Input == "char" ? (object)new Rune(point) : point;
                    var replay = ScalarRunner.TraceChecked(program, input);
                    Check(!replay.Truncated && replay.Failure == part.Failure?.Failure, "checked failure mismatch");
                    var demanded = replay.Events.Where(e => e.Phase != "skipped" &&
                        e.Operation.StartsWith("Column", StringComparison.Ordinal)).ToArray();
                    var completed = demanded.Where(e => e.Phase == "value").Select(e =>
                        new ColumnStudy.Site(e.Function, e.Iteration, e.Slot, e.Operation));
                    Check(completed.SequenceEqual(part.Reads.Where(r => r.Failure == null).Select(r => r.Site)),
                        "changed column demand");
                    if (part.Failure is { } failure)
                    {
                        var first = replay.Events.First(e => e.Phase == "fault");
                        Check(failure.Input == part.Inputs.Low &&
                            failure.Site == new ColumnStudy.Site(first.Function, first.Iteration, first.Slot, first.Operation),
                            "wrong first fault");
                    }
                }
            }
            Check(next == (program.Input == "char" ? 0x110000L : 1L + int.MaxValue), "incomplete input domain");
            return report;
        }

        const SafetyVerdict Safe = SafetyVerdict.Proved, Fault = SafetyVerdict.Witness, Unknown = SafetyVerdict.Unknown;
        var shared = Source("Experiments/ArrayExamples/Series.gv");
        string local = shared.Replace("namespace Collections;", "").Replace("public ", "private ");
        string alphabet = Source("examples/fastid/array/Alphabet.gv");
        var fast = Compile(alphabet.Replace("import Collections;", local).Replace("int Digit(", "int main("));
        var retained = new GivePackage([new(shared,"Series.gv"), new(alphabet,"Alphabet.gv")]).Model;
        const string entry = "Incursa.FastDigits.Digit";
        var runner = new EntryRunner(retained.Link([entry], [])[entry], (_,_) => throw new Exception("provider"));
        var positions = Verify(fast, Safe, [.. Enumerable.Range(0,128)]);
        Check(fast.Functions.IsEmpty && positions.Cover.SelectMany(p => p.Reads).Any(r =>
            r.Count == 43 && r.Index != null), "no compiled positions");
        const string keys = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
        foreach (int n in Enumerable.Range(0,128).Append(0x1f686).Append(0x10ffff))
        {
            var input = new Rune(n);
            int expected = n switch { 'O' => 0, 'I' or 'L' => 1, > 127 => -1, _ => keys.IndexOf((char)n) };
            Check(ScalarRunner.RunChecked(fast, input).Equals(expected) && runner.RunChecked([input]).Equals(expected),
                "position oracle");
        }

        var header = "namespace Tables;" + local + """
            private Series<int> Build(){
                var items=Start<int>();
                for(var i=0;i<8;i++){items=Push<int>(items,3*i+1);}
                return items;
            }
            private const Series<int> Saved=Build();
            private const Series<int> Empty=Start<int>();
            """;
        ScalarPlan Table(string body) => Compile(header + "public int main(int n){" + body + "}");
        int[] samples = [int.MinValue,-2,-1,0,1,2,7,8,9,31,int.MaxValue];
        var masked = Table("return Saved.values[(n >>> 2) & 7];");
        var mask = Verify(masked, Safe, samples);
        Check(mask.Cover is [{ Reads: [{ Count: 8, Index: { Low: 0, High: 7 } }] }], "lost mask");
        foreach (int n in samples)
            Check(ScalarRunner.RunChecked(masked, n).Equals(3 * ((n >>> 2) & 7) + 1), "mask oracle");
        Verify(Table("return Saved.values[n & 15];"), Unknown);
        Verify(Table("return Read<int>(Saved,n,-1);"), Safe, samples);
        Verify(Table("return Saved.values[^n];"), Fault, samples);
        Verify(Table("return Empty.values[n];"), Fault, samples);
        var raw = Table("return Saved.values[n];");
        var range = Verify(raw, Fault, samples);
        Check(range.Cover.Where(p => p.Failure != null).All(p => p.Failure!.Failure == ScalarFailure.Bounds), "bounds kind");
        Verify(Table("var a=if(n<0){Empty.values}else{Saved.values};return Count(a);"), Safe, samples);
        Verify(Table("var a=if(n<0){Empty.values}else{Saved.values};return a[0];"), Fault, samples);
        Verify(Table("return Require(n==0,Saved.values[n]);"), Fault, samples);
        Verify(Table("return Saved.values[1/0];"), Fault, samples);
        Verify(Table("return Count(Append(Saved.values,n));"), Unknown);

        ScalarPlan Loop(string count, string guard = "") =>
            Table($"var s=0;for(var i=0;i<{count};i++){{{guard}s=s+Saved.values[i];}}return s;");
        var sum = Loop("Count(Saved.values)");
        var loop = Verify(sum, Safe, samples);
        Check(loop.Cover.Single().Reads.Count(r => r.Index != null) == 8 &&
            ScalarRunner.RunChecked(sum, 0).Equals(92), "loop oracle");
        Verify(Loop("9", "if(i==8){break;}"), Safe, samples);
        var ninth = Verify(Loop("9"), Fault, samples);
        Check(ninth.Cover.Single().Failure is { Failure: ScalarFailure.Bounds, Site.Visit: 8 }, "wrong loop visit");
        Verify(Loop("n"), Unknown);
        Verify(Loop("129"), Unknown);

        static Activity Arg(string type = "int") => new(1, Form.Argument, "Parameter", type, [], [], [], Literal: 0);
        static Activity Num(int id, int n) => new(id, Form.Constant, "Const", "int", [], [], [], Literal: n);
        static Activity Bytes(int id, byte[] data) => new(id, Form.Constant, "Bytes", "bytes", [], [], []) { Bytes = new(data) };
        static Activity Op(int id, string name, string type, params int[] args) =>
            new(id, Form.Apply, name, type, [.. args], [], []);
        static ScalarPlan Body(params Activity[] steps) => new(Plan.Create([.. steps], steps.Length));

        var bad = OwnedColumn.Append("bool", OwnedColumn.Append("bool", OwnedColumn.Empty("bool"), true), false);
        bad[^1] = 2; // slot zero is readable by itself, but the trailing Boolean is not canonical
        var badRead = Body(Arg(), Bytes(2,bad), Num(3,0), Op(4,"ColumnGet.bool","bool",2,3));
        var invalid = Verify(badRead, Fault);
        Check(invalid.Cover.Single().Failure?.Failure == ScalarFailure.InvalidValue, "ignored corrupt suffix");
        Verify(Body(Arg(), Bytes(2,bad), Op(3,"ColumnCount.bool","int",2)), Fault);
        var wrong = Verify(Body(Arg(), Bytes(2,OwnedColumn.Empty("bool")), Num(3,-1),
            Op(4,"ColumnGet.int","int",2,3)), Fault);
        Check(wrong.Cover.Single().Failure?.Failure == ScalarFailure.InvalidValue, "bounds before validation");
        var hidden = Body(Arg(), Bytes(2,bad), Op(3,"ColumnCount.bool","int",2), Num(4,42));
        Check(Verify(hidden, Safe).Cover.Single().Reads.IsEmpty, "forced dead bytes");
        var choice = Body(Arg(), Bytes(2,bad), Op(3,"ColumnCount.bool","int",2), Num(4,42),
            new(5,Form.Select,"Select","int",[1,3,4],[],[]));
        Check(Verify(choice, Fault, samples).Cover.Single(p => p.Inputs.Low == 0).Reads.IsEmpty, "unselected read");
        var earlier = Body(Arg(), Num(2,0), Op(3,"Div","int",1,2), Bytes(4,bad),
            Op(5,"ColumnCount.bool","int",4) with { After = [3] });
        Check(Verify(earlier, Fault).Cover.Single() is
            { Failure: { Failure: ScalarFailure.DivisionByZero, Site.Slot: 3 }, Reads.IsEmpty: true }, "skipped predecessor");
        var failedIndex = Body(Arg(), Num(2,0), Op(3,"Div","int",1,2), Bytes(4,bad),
            Op(5,"ColumnGet.int","int",4,3));
        Check(Verify(failedIndex, Fault).Cover.Single() is
            { Failure: { Failure: ScalarFailure.DivisionByZero, Site.Slot: 3 }, Reads.IsEmpty: true },
            "validated bytes before evaluating strict index");
        var guarded = Body(Arg(), Bytes(2,bad), Op(3,"ColumnCount.bool","int",2) with { Guards = [1] },
            Num(4,1), Op(5,"Copy","int",4) with { After = [3] });
        Check(Verify(guarded, Fault, samples).Cover.Single(p => p.Inputs.Low == 0).Reads.IsEmpty, "skipped After");
        var competing = Body(Arg(), Bytes(2,bad), Op(3,"ColumnCount.bool","int",2),
            Op(4,"ColumnCount.bool","int",2), Op(5,"Add","int",4,3));
        Check(Verify(competing, Fault).Cover.Single().Failure?.Site.Slot == 4, "picked first lexical slot");
        Verify(Body(Arg("bytes"), Op(2,"ColumnCount.int","int",1)), Unknown);
        Verify(Body(Arg(), Bytes(2,bad), Op(3,"ColumnCount.bool","int",2),
            Op(4,"Recover","int",3,1)), Unknown);
        var wire = Wire(raw);
        foreach (byte[] invalidWire in new[] { wire[..^1], wire.Append((byte)' ').ToArray(),
            Encoding.UTF8.GetBytes(raw.Write().Replace("give.scalar.v17", "give.scalar.v16")) })
            Check(ColumnStudy.Analyze(invalidWire) is { Verdict: Unknown, Cover.IsEmpty: true }, "unverified plan");
        int steps = checked((int)range.Steps), bytes = checked((int)range.Bytes);
        Check(ColumnStudy.Analyze(wire, steps, bytes).Verdict == Fault &&
            ColumnStudy.Analyze(wire, steps - 1, bytes) is { Verdict: Unknown, Cover.IsEmpty: true } &&
            ColumnStudy.Analyze(wire, steps, bytes - 1) is { Verdict: Unknown, Cover.IsEmpty: true }, "partial quota result");
        var loopWire = Wire(sum);
        Check(ColumnStudy.Analyze(loopWire, bytes: checked((int)loop.Bytes - 1)) is
            { Verdict: Unknown, Cover.IsEmpty: true }, "loop scans not charged");
        Check(ScalarRunner.RunChecked(raw,7).Equals(22) &&
            ScalarRunner.TraceChecked(raw,8).Failure == ScalarFailure.Bounds, "changed execution");
        Console.WriteLine($"PASS literal reads, FastId {positions.Cover.Length} parts, unrelated table, mask, choices, loop, malformed data and limits");
        return checks;
    }
}
