// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

public static class CallbackUpdateChecks
{
    public static int Run()
    {
        const string scan = """
            bool Scan<T>(T[] rows, bool(int) test) {
                for (var j = 0; j < Count(rows); j++) {
                    if (!test(j)) { return false; }
                }
                return true;
            }
            """;
        const string updates = """
            private record Box {
                int x;
                mut operation void Put(bool ok) { self = Box(if(ok){self.x+10}else{self.x+1}); }
                mut operation void Inspect(int[] rows) {
                    var old = () => self.x;
                    self = Box(self.x+1);
                    var ok = Scan<int>(rows, (int i) => rows[i]+old() <= self.x);
                    self = Box(if(ok){self.x+10}else{self.x+1});
                }
            }
            private void Set(mut int x, bool ok) { x = if(ok){x+10}else{x+1}; }
            private void Last(bool ok, mut int x) { Set(mut x,ok); }
            private void Grow(mut int[] rows, int n) { rows = Append(rows,n); }
            private void Assess(mut int x, int[] rows) {
                var ok = Scan<int>(rows, (int i) => i<x);
                x = x+1;
                x = if(ok){x+10}else{x+1};
            }
            """;
        const string start = """
            public int main(int n) {
                var rows = Append(Append(int[](),0),1);
                var x = n;
                var b = Box(n);
            """;
        const string entry = "Witness.main";
        var library = new SourceText("namespace Rules; public " + scan, "Rules.gv");
        var other = new SourceText("namespace Other; read int ReadIt(int n); public bool Report(int n){return ReadIt(n)>0;}", "Other.gv");

        GivePackage Package(string body, string extra = "", bool read = false)
        {
            var source = new SourceText("namespace Witness; import Rules; " + (read ? "import Other; " : "") +
                extra + "\n" + updates + "\n" + start + "\n" + body + "\n}", "Witness.gv");
            return new GivePackage(read ? [source, library, other] : [source, library]);
        }

        int checks = 0;
        void Cases(string label, string body, params (int Input, object Expected, int Visits)[] cases)
        {
            var model = EntryPackage.Read(Package(body).Model.Write());
            var linked = model.Link([entry], [])[entry];
            if (model.Exports is not [entry] || !linked.Bindings.IsEmpty) throw new Exception(label + " exposed a helper");
            var runner = new EntryRunner(linked, (_, _) => throw new Exception("Unexpected host"));
            var plain = scan + "\n" + updates.Replace("private ", "", StringComparison.Ordinal) +
                "\n" + start.Replace("public ", "", StringComparison.Ordinal) + "\n" + body + "\n}";
            var analysis = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(plain, "Plain.gv")));
            if (analysis.Scalar is not { } plan) throw new Exception(label + " " + string.Join("\n", analysis.Diagnostics));
            var scalar = ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write()));

            foreach (var (input, expected, visits) in cases)
            {
                void Probe(string mode, Func<IterationOptions, object> run)
                {
                    int count = 0;
                    var options = new IterationOptions(visits, e => { if (e.Phase == IterationPhase.Visit) count++; });
                    object result;
                    try { result = run(options); }
                    catch (IterationLimitException e) when (e.Limit == visits) { result = typeof(IterationLimitException); }
                    catch (Exception e) when (ScalarRunner.Classify(e) is { } failure) { result = failure; }
                    if (!result.Equals(expected) || count != visits)
                        throw new Exception($"{label}({input}) {mode}: expected {expected}/{visits}, got {result}/{count}");
                    checks++;
                }
                Probe("checked package", q => runner.RunChecked([input], default, q));
                Probe("prepared package", q => runner.Run([input], default, q));
                Probe("checked scalar", q => ScalarRunner.RunChecked(scalar, input, default, q));
                Probe("prepared scalar", q => ScalarRunner.Run(scalar, input, default, q));
            }
        }

        foreach (var statement in new[] {
            "Set(mut x, Scan<int>(rows, (int i) => i<x));",
            "Last(Scan<int>(rows, (int i) => i<x), mut x);"
        })
            Cases(statement, "var old=()=>x; " + statement + " return 100*old()+x;",
                (0, 1, 1), (1, 102, 2), (3, 313, 2));
        Cases("receiver", """
            var old=()=>b.x;
            mut b.Put(Scan<int>(rows, (int i) => i<b.x));
            return 100*old()+b.x;
            """, (0, 1, 1), (1, 102, 2), (3, 313, 2));

        // Assess binds the predicate before reassignment. Inspect binds it after,
        // alongside a closure over the earlier receiver.
        Cases("before", "Assess(mut x,rows); return x;", (0, 2, 1), (1, 3, 2), (2, 13, 2));
        Cases("after", "mut b.Inspect(rows); return b.x;", (-1, 10, 2), (3, 14, 2));
        Cases("array", """
            var prior=()=>Scan<int>(rows, (int i)=>rows[i]==i);
            Grow(mut rows,n);
            return if(prior()){if(Scan<int>(rows, (int i)=>rows[i]==i)){3}else{2}}else{1};
            """, (2, 3, 5), (9, 2, 5));
        Cases("nested", """
            Set(mut x,Scan<int>(rows,(int i)=>Scan<int>(rows,(int j)=>i+j<x)));
            return x;
            """, (0, 1, 2), (1, 2, 3), (3, 13, 6), (3, typeof(IterationLimitException), 5));
        Cases("fresh local in closure", """
            var f=()=>{var y=x; Set(mut y,Scan<int>(rows,(int i)=>i<y)); return y;};
            return f()+x;
            """, (1, 3, 2), (3, 16, 2));
        Cases("demand", """
            Set(mut x,Scan<int>(rows,(int i)=>i!=n && 1/(1-i)>0));
            return if(n<0){n}else{x};
            """, (-1, -1, 0), (0, 1, 1), (1, 2, 2), (3, ScalarFailure.DivisionByZero, 2),
            (3, typeof(IterationLimitException), 1));

        void Reject(string code, string body, string extra = "")
        {
            try { _ = Package(body + " return 0;", extra); }
            catch (InvalidDataException e) when (e.Message.Contains(code, StringComparison.Ordinal))
            {
                checks++;
                return;
            }
            throw new Exception($"Expected {code} for {extra} {body}");
        }
        Reject("GV2043", "var f=()=>{Set(mut x,Scan<int>(rows,(int i)=>i<x));return x;};");
        Reject("GV2043", "var f=()=>{mut b.Put(Scan<int>(rows,(int i)=>i<b.x));return b.x;};");
        Reject("GV2036", "var g=(int i)=>i<x; mut b.Put(Scan<int>(rows,g));");
        Reject("GV2036", "Set(mut x,Scan<int>(rows,(int i)=>x+i));");
        Reject("GV2036", "Last(Scan<int>(rows,(bool i)=>i),mut x);");
        Reject("GV2036", "Set(mut x,(int i)=>true);");
        Reject("GV2036", "Last((int i)=>true,mut x);");
        Reject("GV2036", "mut b.Put((int i)=>true);");
        Reject("GV2093", "", "private void Bad<T>(mut T[] rows,bool(int) p){rows=rows;}");
        Reject("GV4002", "", "private void Bad(mut int x,bool(int) p){x=if(p(x)){1}else{0};}");
        Reject("GV2093", "var z=Set(x,Scan<int>(rows,(int i)=>i==0));");
        Reject("GV2093", "var z=Scan<int>(rows,(int i)=>b.Put(true).x==1);");
        Reject("GV2093", "Last(Scan<int>(rows,(int i)=>Set(x,true)==i),mut x);");
        Reject("GV2036", "mut b.Put(Scan<int>(rows,(int i)=>{var y=x;Set(mut y,true);return y==i;}));");
        Reject("GV2100", "var z=Scan<int>(rows,(int i)=>Set(mut x,true));");
        Reject("GV2100", "Set(mut x,Scan<int>(rows,(int i)=>Set(mut x,true)));");
        Reject("GV2100", "Last(Scan<int>(rows,(int i)=>if(false){Set(mut x,true)}else{true}),mut x);");
        Reject("GV2100", "mut b.Put(Scan<int>(rows,(int i)=>Set(mut x,true)));");
        // The replacement value demands the traversal only when selected.
        // A read inside the callback is fresh for each visited row.
        var read = new HostBinding(new("host.Other.ReadIt", ["int"], "int", Effect.Read));
        foreach (var (statement, result) in new[] {
            ("Set(mut x,Scan<int>(rows,(int i)=>Report(i)));", "x"),
            ("Last(Scan<int>(rows,(int i)=>Report(i)),mut x);", "x"),
            ("mut b.Put(Scan<int>(rows,(int i)=>Report(i)));", "b.x")
        })
        foreach (bool dormant in new[] { false, true })
        {
            string action = dormant ? statement.Replace("Report(i)", "if(false){Report(i)}else{true}") : statement;
            string body = action + "return if(n<0){n}else{" + result + "};";
            var model = EntryPackage.Read(Package(body, read: true).Model.Write());
            try
            {
                _ = model.Link([entry], []);
                throw new Exception("Read in an update lost its grant requirement");
            }
            catch (InvalidDataException e) when (e.Message.Contains(read.Contract.Name, StringComparison.Ordinal))
            { checks++; }
            var target = model.Link([entry], [read])[entry];
            foreach (bool prepared in new[] { false, true })
            foreach (var (input, firstFalse) in new[] { (-1, 0), (3, 0), (3, 1), (3, 2) })
            {
                var calls = new List<int>();
                var runner = new EntryRunner(target, (binding, args) =>
                {
                    if (binding != read) throw new Exception("Unexpected callback read");
                    int index = (int)args.Single();
                    calls.Add(index);
                    return index < firstFalse ? 1 : 0;
                });
                int visits = 0;
                var quota = new IterationOptions(2, e => { if (e.Phase == IterationPhase.Visit) visits++; });
                var value = prepared ? runner.Run([input], default, quota) : runner.RunChecked([input], default, quota);
                int expected = input < 0 ? input : input + (dormant || firstFalse == 2 ? 10 : 1);
                int rows = input < 0 ? 0 : dormant || firstFalse > 0 ? 2 : 1;
                if (!value.Equals(expected) || visits != rows || !calls.SequenceEqual(Enumerable.Range(0, dormant ? 0 : rows)))
                    throw new Exception($"{body} at {input}/{firstFalse}, prepared={prepared}, got {value} in {visits} visits with [{string.Join(",", calls)}]");
                checks++;
            }
        }

        // An outer service may supply a lazy read. The callback shares the
        // captured input across visits, even when both visits demand it.
        var client = new SourceText("namespace Witness; import Rules; " + updates + """
            public int Apply(int n, bool allow) {
                var x=n;
                var rows=Append(Append(int[](),0),1);
                Set(mut x,Scan<int>(rows,(int i)=>i<x && allow));
                return if(n<0){n}else{x};
            }
            """, "ReadClient.gv");
        var owner = new SourceText("""
            namespace Service;
            import Witness;
            read int ReadIt(int n);
            public int main(int n){return Apply(n,ReadIt(n)>0);}
            """, "Service.gv");
        const string call = "Service.main";
        var snapshot = EntryPackage.Read(new GivePackage([owner, client, library], entries: [call]).Model.Write());
        var provider = new HostBinding(new("host.Service.ReadIt", ["int"], "int", Effect.Read));
        var route = snapshot.Link([call], [provider])[call];
        foreach (bool prepared in new[] { false, true })
        {
            var seen = new List<int>();
            var runner = new EntryRunner(route, (binding, args) =>
            {
                if (binding != provider) throw new Exception("Unexpected read");
                seen.Add((int)args[0]);
                return (int)args[0] == 3 ? 0 : 1;
            });
            foreach (var (n, expected) in new[] { (-1, -1), (0, 1), (1, 2), (2, 12), (3, 4) })
            {
                seen.Clear();
                var value = prepared ? runner.Run([n]) : runner.RunChecked([n]);
                if (!value.Equals(expected) || !seen.SequenceEqual(n > 0 ? [n] : Array.Empty<int>()))
                    throw new Exception($"Captured read({n}) prepared={prepared}, got {value} and [{string.Join(",", seen)}]");
                checks++;
            }
        }
        return checks;
    }
}
