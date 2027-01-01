// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// Use the same independent runner matrix as an explicit signed range.
// The iteration cursor counts tests, not the number of positions consumed.
internal static partial class CountedStartChecks
{
    private static void Cursors()
    {
        Compare("var p=n; while(p<6) { p++; } return p;", n => Math.Max(6, n),
            -6, -1, 0, 3, 6, int.MaxValue);
        Compare("var p=n; while(p<6) { p=p+2; } return p;",
            n => n >= 6 ? n : 6 + (n & 1), -6, -1, 0, 1, 3, 6, int.MaxValue);
        Compare("""
            var p=0;
            var total=0;
            while ((p<n) && p<19 && 1/(p-19)<1) {
                if (p==2) { p+=2; continue; }
                if (p==8) { break; }
                total+=p;
                p++;
            }
            return total*100+p;
            """, n =>
            {
                int total=0, p=0;
                while (p<n && p<19 && 1/(p-19)<1)
                {
                    if (p==2) { p+=2; continue; }
                    if (p==8) break;
                    total+=p++;
                }
                return total*100+p;
            }, -1, 0, 1, 2, 3, 4, 7, 8, 9, int.MaxValue);
        Compare("var p=0;while(p<n && p<3 && 1/(3-p)>-10){p++;}return p;",
            n => Math.Clamp(n, 0, 3), -1, 0, 1, 3, 8);
        Compare("var p=0;while(p<n && 5/(n-p-1)<7){p+=2;}return p;",
            n => n <= 0 ? 0 : (n & 1) == 1 ? ScalarFailure.DivisionByZero : (object)n, -2, 0, 1, 2, 3, 4);
        Compare("""
            var p=0;
            var count=0;
            while(p<n) {
                var next=p;
                while (next<n) {
                    if(next==7) {return count;}
                    count++;
                    next+=2;
                }
                p=p+1;
            }
            return count;
            """, n =>
            {
                int total=0;
                for(int p=0;p<n;p++) for(int next=p;next<n;next+=2)
                {
                    if(next==7) return total;
                    total++;
                }
                return total;
            }, -1, 0, 1, 2, 4, 7, 8, 15);
        Compare("var p=n;while (p<2147483647) {p+=2;} return p;",
            n => n == int.MaxValue-1 ? ScalarFailure.Overflow : (object)int.MaxValue,
            int.MaxValue-2, int.MaxValue-1, int.MaxValue);
        Compare("var p=0;while(p<n){if (n==1){return 4;}else{break;}}return p;",
            n => n==1 ? 4 : 0, -1, 0, 1, 2);
        Compare("var p=0;while(p<n){if(p<2){p++;}else{p+=2;}}return p;",
            n => n <= 0 ? 0 : n<=2 ? n : n+(n&1), -1,0,1,2,3,4,7);

        foreach (var run in Engines("var i=0;while(i<n){i+=2;}return i;"))
        {
            var events = new List<IterationEvent>();
            Check(run(7, default, new(4,events.Add)).Equals(8) &&
                events[^1] is { ExactCount: 7, ExactVisits: 4, Phase: IterationPhase.Close }, "exact visits");
            Check(Observe(() => run(7, default, new(3))).Equals(("limit", 3L)), "no prefix on exhaustion");
            Check(run(0, default, new(0)).Equals(0), "empty cursor");
        }
        foreach (var run in Engines("var i=n;while(i<2147483647 && i<n+2){i++;}return i;"))
        {
            var events = new List<IterationEvent>();
            Check(run(int.MinValue, default, new(3,events.Add)).Equals(int.MinValue+2) &&
                events[^1] is { ExactCount: uint.MaxValue, ExactVisits: 3, Phase: IterationPhase.Close },
                "guard stops a full-width range");
            Check(run(int.MaxValue, default, new(0)).Equals(int.MaxValue), "skip overflowing tail");
        }
        CursorStrides();
        CursorErrors();
        WhileProgressDepth();
        CursorModules();
        CursorEffects();
    }

    private static void CursorErrors()
    {
        void Error(string source, string code, string span)
        {
            var text = "int main(int n){var i=0;" + source + " return i;}";
            var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new(text, "Cursor.gv")));
            Check(result.Scalar == null && result.Diagnostics.Any(d => d.Code == code &&
                text.Substring(d.Span.Start,d.Span.Length)==span),
                $"{source} expected {code} at {span}, got {string.Join('\n',result.Diagnostics)}");
        }

        Error("while(i<n){}", "GV2139","i");
        Error("while(i<n){i+=0;}", "GV2139","i+=0");
        Error("while(i<n){if(i<8){i++;}}", "GV2139","i");
        Error("while(i<n){if(i<8){continue;}i++;}", "GV2139","continue");
        Error("while(i<n){i++;if(i<8){i=0;}}", "GV2139","0");
        Error("while(i<n){i=i+n;}", "GV2139","i+n");
        foreach (var guard in new[] {"n!=0", "n>=0", "n>-1", "0<=n", "n==0", "n>0 || i==1", "!(n<0)"})
            Error($"while(i<12 && ({guard})){{i+=n;}}", "GV2139", "i+=n");
        Error("while(i<4){if(n>0){i++;}i+=n;}", "GV2139","i+=n");
        Error("while(i<4){if(n<=0){if(i==1){break;}}i+=n;}", "GV2139","i+=n");
        Error("var w=n;while(i<4 && w>0){w=0;i+=w;}", "GV2139","i+=w");
        Error("var w=n;while(i<4 && w>0){for(var j=0;j<2;j++){i+=w;w=0;}i++;}", "GV2139","i+=w");
        Error("while(i<4 && n>0){i+=1-n;}", "GV2139","i+=1-n");
        Error("while(i<n){for(var k=0;k<n;k++){i++;}}", "GV2139","i");
        Error("while(i<n){i++;for(var k=0;k<n;k++){i--;}}", "GV2139","i--");
        Error("var limit=n;while(i<limit){i++;limit--;}", "GV2034","limit");
        Error("while(i<=n){i++;}", "GV2138","i<=n");
        Error("while(i<n+2){i++;}", "GV2138","n+2");
        Error("while(i<n && i){i++;}", "MS5108","i");
        Error("while(i<n){i++;return 3;i++;}", "GV2041","i");
        var syntax = SyntaxTree.ParseGiveText(new("int main(int n){var i=0;while(i<n){i=i+1;}return i;}", "Loop.gv"));
        Check(syntax.Root.UsesCursorLoops && !syntax.Root.UsesCountedStart &&
            syntax.Root.DescendantNodes().OfType<WhileSyntax>().Count()==1, "source tree");
        var ordinary = SyntaxTree.ParseGiveText(new("int while(int n){return n;} int main(int n){return while(n);}", "Name.gv"));
        Check(!ordinary.Root.UsesCursorLoops && DataCompiler.AnalyzeGive(ordinary).Scalar != null, "contextual name");
    }

    private static void CursorModules()
    {
        const string source = """
            namespace Cursor;
            public T Pick<T>(T[] rows,int start,T fallback) {
                var i=start;
                while(i<Count(rows)) {
                    if(i<0){i+=2;continue;}
                    return rows[i];
                }
                return fallback;
            }
            """;
        SourceText library = new(source,"Cursor.gv");
        SourceText client = new("""
            namespace Picking;
            import Cursor;
            public int main(int n) {
                var data=Append(Append(int[](),42),79);
                return Pick(data,n,91);
            }
            """, "Picking.gv");
        var bytes = GiveModule.Create("Cursor",[library]).Write();
        var text = Encoding.UTF8.GetString(bytes);
        Check(text.Contains("""["genericStatements","cursorLoops"]"""), "generic cursor pin");
        var pin = GiveModule.Read(bytes,Convert.ToHexStringLower(SHA256.HashData(bytes)));
        foreach (string replacement in new[] { "", ",\"cursorLoops\",\"cursorLoops\"", ",\"countedStart\"" })
        {
            var wrong = Encoding.UTF8.GetBytes(text.Replace(",\"cursorLoops\"",replacement));
            Reject(() => GiveModule.Read(wrong,Convert.ToHexStringLower(SHA256.HashData(wrong))),"forged cursor profile");
        }
        var direct = new GivePackage([client,library]).Model;
        var loaded = new GivePackage([client], modules:[pin]).Model;
        Check(direct.Write().SequenceEqual(loaded.Write()),"cursor source and pin");
        foreach(var run in Engines(loaded, "Picking.main"))
        foreach(int n in new[] {-3,-2,-1,0,1,2,5})
            Check(run(n,default,new(3)).Equals(n>=2 ? 91 : (n&1)==0 ? 42 : 79), "generic cursor answer");
    }

    private static void CursorEffects()
    {
        var model = new GivePackage([new("""
            namespace Scan;
            read int Check(int i);
            ordered log int Mark(int i);
            public int main(int n) {
                var i=0;
                while(i<n && Check(i)>0) {
                    var written=Mark(i);
                    i+=2;
                }
                return i;
            }
            """, "Scan.gv")]).Model;
        foreach(var package in new[] {model, GiveSpecialization.Apply(model)})
        {
            var bound = EntryPackage.Read(package.Write()).Link(["Scan.main"],[
                new HostBinding(new("host.Scan.Check",["int"],"int",Effect.Read)),
                new HostBinding(new("host.Scan.Mark",["int"],"int",Effect.Ordered,"log"),"log")
            ])["Scan.main"];
            var seen = new List<string>();
            var runner = new EntryRunner(bound,(hook,args) =>
            {
                string name=hook.Contract.Name.Split('.')[2];
                seen.Add(name + args[0]);
                return name=="Check" && (int)args[0]==4 ? 0 : 1;
            });
            foreach(var (n, expected, calls) in new[] { (0,0,""), (1,2,"Check0,Mark0"), (3,4,"Check0,Mark0,Check2,Mark2"),
                (5,4,"Check0,Mark0,Check2,Mark2,Check4") })
            foreach(bool prepared in new[] {false,true})
            {
                seen.Clear();
                var actual = prepared ? runner.Run([n]) : runner.RunChecked([n]);
                Check(actual.Equals(expected) && string.Join(",",seen)==calls, $"cursor callbacks {n}");
            }
        }
    }
}
