// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class BlockChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("Block: " + message);
    }

    private static void Invalid(Action action, string reason)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Accepted " + reason);
    }

    private static SyntaxTree Parse(string source) =>
        SyntaxTree.ParseGiveText(new SourceText(source, "Steps.gv"));

    private static ScalarPlan Scalar(string source)
    {
        var analysis = DataCompiler.AnalyzeGive(Parse(source));
        if (analysis.Scalar == null || !analysis.Diagnostics.IsEmpty)
            throw new Exception(source + "\n" + string.Join("\n", analysis.Diagnostics));
        string saved = analysis.Scalar.Write();
        var loaded = ScalarPlan.Read(Encoding.UTF8.GetBytes(saved));
        Check(loaded.Write() == saved, "scalar replay");
        return loaded;
    }

    private static EntryPackage Package(string source)
    {
        var model = new GivePackage([new SourceText(source, "Steps.gv")]).Model;
        var package = EntryPackage.Read(model.Write());
        Check(package.Write().SequenceEqual(model.Write()), "entry replay");
        return package;
    }

    internal static void Compare(string body, int[] inputs, Func<int, object> reference,
        string type = "int", string definitions = "")
    {
        string source = $"{type} main(int n){{{body}}}";
        var scalar = Scalar(source + definitions);
        var package = Package("namespace Steps; public " + source + definitions);
        var route = package.Link(["Steps.main"], [])["Steps.main"];
        var entry = new EntryRunner(route, (_, _) => throw new Exception("Unexpected host operation"));
        foreach (int n in inputs)
        {
            object expected = reference(n);
            foreach (Func<object> run in new Func<object>[] {
                () => ScalarRunner.RunChecked(scalar, n), () => ScalarRunner.Run(scalar, n),
                () => entry.RunChecked([n]), () => entry.Run([n]) })
            {
                object actual;
                try { actual = run(); }
                catch (Exception error) when (expected.Equals(error.GetType())) { continue; }
                Check(actual.Equals(expected), $"Expected {expected}, got {actual} at {n}: {body}");
            }
        }
    }

    private const string Mixed = """
        var sum = 0;
        var count = 0;
        for (var row = 0; row < n; row++) {
            var saved = sum;
            for (var col = 0; col < row + 2; col++) {
                { var unit = row * 13 + col; count = count + 1; sum = sum + unit; }
                if (col == 1) { { continue; } }
                if (row == 5 && col == 3) { return sum + count; }
                if (col == 3) { break; }
                sum = sum - 1;
            }
            if (row == 2) { continue; }
            if (saved > 3) { sum = sum + saved; }
            else { sum = sum + count; }
        }
        return sum * 10 + count;
        """;

    private static int Reference(int n)
    {
        int sum = 0, count = 0;
        for (int r = 0; r < n; r++)
        {
            int saved = sum;
            for (int c = 0; c < r + 2; c++)
            {
                count++;
                sum += r * 13 + c;
                if (c == 1) continue;
                if (r == 5 && c == 3) return sum + count;
                if (c == 3) break;
                sum--;
            }
            if (r != 2) sum += saved > 3 ? saved : count;
        }
        return sum * 10 + count;
    }

    internal static void Run()
    {
        int[] rows = [int.MinValue, -1, 0, 1, 2, 3, 4, 5, 6, 7, 65_537, 1_000_000, int.MaxValue];
        Compare(Mixed, rows, n => Reference(n));
        Compare("""
            var total=0;
            {var rate=2;total=rate*n;}
            var rate=3;
            if(n<0){return rate;}
            {total=total+rate;}
            return total;
            """,[-1,0,4], n=>n<0?3:2*n+3);
        Compare("""
            var cost=n*6;
            var before=cost;
            if(n>10){{var discount=4;cost=cost-discount;}}
            if(n<0){return before;}
            return cost;
            """,[-1,0,10,11], n=>n*6-(n>10?4:0));
        Compare("""
            var sum=0;var unused=0;
            for(var i=0;i<n;i++){sum=sum+1;unused=unused+1/0;}
            return sum;
            """, [0,1,65537],n=>n);
        var common = Scalar("""
            int main(int n){
                var a=Fold(1,0,Step);
                for(var i=0;i<n;i++){a=a+Fold(1,2147483647,Step);}
                return a;
            }
            int Step(int x,int i){return x+1;}
            """);
        foreach (bool guided in new[]{false,true})
        {
            object Run(int n) => guided ? ScalarRunner.Run(common,n) : ScalarRunner.RunChecked(common,n);
            Check(Run(0).Equals(1),"shared fold initial proof");
            try { Run(1); throw new Exception("The inner fold reused a different seed's proof."); }
            catch (OverflowException) { }
        }
        Compare("var x=1;var y=x;{x=2;{x=x+n;}x=x+y;}return x;", [-1, 0, 1, 29], n => n + 3);
        Compare("var x=Widen(n);if(n>0){x=2;}return x;", [-1, 0, 2], n => n > 0 ? 2L : n, "long");
        Compare("var a=1;for(var i=0;i<n;i++){var k=1;k=a+i;}return a;", [0, 1, 3], _ => 1);
        Compare("var x=1;{var saved=x;x=3;}return x;", [0], _ => 3);
        Compare("var x=0;{if(n==1){return 8;}else if(n==2){x=4;}else{x=3;}}return x;",
            [0, 1, 2], n => n == 1 ? 8 : n == 2 ? 4 : 3);
        Compare("if(n==0){return true;}if(n==1){return false;}return 1/n==0;",
            [-1, 0, 1, 2], n => n == 0 || n == 2, "bool");
        Compare("if(n==0){{return \"none\";}}{return FormatInt(12/n);}", [-1, 0, 2],
            n => n == 0 ? "none" : (12/n).ToString(), "string");
        Compare("var x=Cell(1,1/0);if(n==0){x=Cell(2,1/0);}return x.value;", [-1, 0, 2],
            n => n == 0 ? 2 : 1, definitions: "record Cell {int value;int unused;}");
        Compare("var x=0;for(var i=0;i<n;i++){{if(i==0){return n;}x=1/0;}}return x;", rows, n => Math.Max(0, n));
        Compare("""
            var a=0;var b=9;
            for(var i=0;i<n;i++){
                a=a+1; b=b+1/(i-i);
            }
            if(n==2){return b;}return a;
            """, [-1, 0, 1, 2, 3, 17], n => n == 2 ? typeof(DivideByZeroException) : Math.Max(n,0));
        Compare("""
            var textValue="";var count=0;
            foreach(var item in Utf8("abc")){
                textValue=textValue+FormatInt(item);
                count=count+1;
                if(count==n){return textValue;}
            }
            return "done";
            """, [0, 1, 2, 3, 4], n => n switch { 1 => "97", 2 => "9798", 3 => "979899", _ => "done" }, "string");
        Compare("var x=1;{x=2;var ignored=1/0;}return x;", [0], _ => 2);
        Compare("var x=1;serial work{{x=2;var needed=1/0;}}return x;", [0], _ => typeof(DivideByZeroException));
        // A strict step settles each price. A product step carries delayed
        // fields between visits. Serial at the call site orders the loop
        // statement. Serial in the body adds the per-visit obligation.
        const string change = "price = if (i == 0) { 4/i } else { 9 };";
        const string two = "var price=7; var visits=0; for(var i=0;i<n;i++){visits++; " + change +
            "} return if (visits<0) {0} else {price};";
        static object Strict(int n) => n == 0 ? 7 : typeof(DivideByZeroException);
        static object Projected(int n) => n > 1 ? 9 : Strict(n);
        Compare("var price=7; for(var i=0;i<n;i++){" + change + "}return price;", [0,1,2], Strict);
        Compare(two, [0,1,2], Projected);
        Compare(two, [0,1,2], Projected, type: "serial int");
        Compare(two.Replace(change, "serial visit {" + change + "}"), [0,1,2], Strict);
        // A private step is itself the completion boundary. Its result
        // can be dead in a pure caller and its serial work still matters.
        Compare("""
            var x=0;
            for(var i=0;i<n;i++){
                if(i==0){continue;}
                serial visit {{var needed=1/(i-1);}}
                x=x+1;
            }
            return 7;
            """, [-1,0,1,2,3], n=>n<=1 ? 7 : typeof(DivideByZeroException));
        Compare("""
            var x=0;
            for(var i=0;i<n;i++){x=x+Checked(i);}
            return 7;
            """, [0,1,2], n=>n==0 ? 7 : typeof(DivideByZeroException),
            definitions: "int Checked(int i){serial visit{var needed=1/i;}return i;}");
        Compare("""
            var x=0;
            for(var i=0;i<n;i++){
                for(var j=0;j<3;j++){
                    if(j==1 && i==0){break;}
                    serial visit {var needed=1/(j-1);}
                    x=x+1;
                }
            }
            return 7;
            """, [0,1,2], n=>n<=1 ? 7 : typeof(DivideByZeroException));
        Compare("if(n==0){var x=1;return x;}else{var x=3;{return x;}}", [0, 1], n => n == 0 ? 1 : 3);
        Compare("""
            var x=0;for(var i=0;i<n;i++){
                for(var j=0;j<2;j++){if(j==1){break;}x=x+F(i);}
                if(i==2) {return x;}
            }
            return x;
            """, rows, n => n <= 0 ? 0 : n == 1 ? 1 : n == 2 ? 3 : 6,
            definitions: "int F(int x){{if(x==0){return 1;}return x+1;}}");
        Console.WriteLine("PASS block joins, typed exits, dormant sibling, serial demand and nested control on four paths");
        Exits();
        Hosts();
        Trust();
        Source();
    }

    private static void Exits()
    {
        const string body = """
            var sum=0;
            for(var i=0;i<n;i++){
                for(var j=0;j<3;j++){
                    sum=sum+1;
                    if(j==1){if(i==1){return sum;}break;}
                }
            }
            return sum;
            """;
        var scalar = Scalar("int main(int n){" + body + "}");
        var package = Package("namespace Steps;public int main(int n){" + body + "}");
        var entry = new EntryRunner(package.Link(["Steps.main"], [])["Steps.main"], (_, _) => throw new Exception());
        foreach (int mode in Enumerable.Range(0,4))
        foreach (var (n, limit, cancel, expected, visits) in new (int,long?,int,object,int)[] {
            (0,0,0,0,0), (1,3,0,2,3), (int.MaxValue,6,0,4,6), (2,5,0,typeof(IterationLimitException),5),
            (3,0,0,typeof(IterationLimitException),0), (3,null,2,typeof(OperationCanceledException),2)
        })
        {
            var trace = new List<IterationEvent>();
            using var cts = new CancellationTokenSource();
            int actual = 0;
            var options = new IterationOptions(limit, e => {
                trace.Add(e);
                if (e.Phase == IterationPhase.Visit && ++actual == cancel) cts.Cancel();
            });
            object answer;
            try
            {
                answer = mode switch
                {
                    0 => ScalarRunner.RunChecked(scalar,n,cts.Token,options),
                    1 => ScalarRunner.Run(scalar,n,cts.Token,options),
                    2 => entry.RunChecked([n],cts.Token,options),
                    _ => entry.Run([n],cts.Token,options)
                };
            }
            catch (Exception error) when (expected.Equals(error.GetType())) { answer = error.GetType(); }
            Check(answer.Equals(expected) && actual == visits, $"visits {mode} {n} {actual} {answer}");
            Balanced(trace, n == 0 || limit == 0 ? 1 : 2);
        }
        Check(ScalarRunner.Trace(scalar,2).Events.Any(e=>e.Operation=="BlockResult" && e.Value=="break"),
            "missing transfer trace");
        Console.WriteLine("PASS nested return, nearest break, quota, cancellation and inner-first release on four paths");
    }

    private static void Balanced(List<IterationEvent> trace, int expected)
    {
        var scopes = new Stack<string>();
        int depth = 0;
        foreach (var e in trace)
        {
            if (e.Phase == IterationPhase.Open)
            {
                scopes.Push(e.Step);
                depth = Math.Max(depth,scopes.Count);
            }
            else if (e.Phase == IterationPhase.Visit) Check(scopes.Peek() == e.Step, "visit outside nearest loop");
            else Check(scopes.Pop() == e.Step, "out-of-order close");
        }
        Check(scopes.Count == 0 && depth == expected, "missing cursor or release");
    }

    private static void Hosts()
    {
        var package = Package("""
            namespace Steps;
            ordered journal int Write(int x);
            read int Rate();
            public int main(int n) {
                var factor=Rate();
                var start=Write(-1);
                var score=0;
                for (var i=0; i<n; i++) {
                    var row=i*10;
                    for (var j=0; j<4; j++) {
                        { var point=Write(row+j); }
                        if (j==0) { continue; }
                        if (j==2) { {break;} }
                        score=score+factor;
                        if (i==1) { {return score;} }
                    }
                    var endRow=Write(row+9);
                }
                var end=Write(-2);
                return score;
            }
            """);
        var read = new HostBinding(new("host.Steps.Rate", [], "int", Effect.Read));
        var write = new HostBinding(new("host.Steps.Write", ["int"], "int", Effect.Ordered,"journal"), "journal");
        Invalid(()=>package.Link(["Steps.main"],[read]), "hidden ordered callback");
        Invalid(()=>package.Link(["Steps.main"],[write]), "hidden read callback");
        var linked = package.Link(["Steps.main"],[read, write])["Steps.main"];
        foreach (bool guided in new[] {false,true})
        foreach (var (n,quota,stop,expected,writes) in new (int,long?,int,object,int[])[] {
            (0,0,-5,0,[-1,-2]), (1,4,-5,7,[-1,0,1,2,9,-2]),
            (int.MaxValue,7,-5,14,[-1,0,1,2,9,10,11]),
            (2,2,-5,typeof(IterationLimitException),[-1,0]),
            (2,null,0,typeof(OperationCanceledException),[-1,0]),
            (2,null,1,typeof(IOException),[-1,0,1])
        })
        {
            using var cts = new CancellationTokenSource();
            var trace = new List<IterationEvent>();
            var log = new List<int>();
            int reads=0;
            var run = new EntryRunner(linked,(binding,args) => {
                if (binding.Contract.Name=="host.Steps.Rate") { reads++; return 7; }
                int item=(int)args.Single();
                log.Add(item);
                if (item == stop)
                {
                    if (stop == 0) cts.Cancel();
                    else throw new IOException("interrupted");
                }
                return item;
            });
            var options = new IterationOptions(quota,trace.Add);
            object answer;
            try { answer = guided ? run.Run([n],cts.Token,options) : run.RunChecked([n],cts.Token,options); }
            catch (Exception error) when (expected.Equals(error.GetType())) { answer=error.GetType(); }
            Check(answer.Equals(expected) && log.SequenceEqual(writes),
                $"ordered prefix {guided} {expected}: {answer} [{string.Join(',',log)}]");
            Check(reads<=1 && (expected is not int || reads==(n>0 ? 1 : 0)), "captured read count");
            Balanced(trace,n==0 ? 1 : 2);
        }
        Console.WriteLine("PASS nested ordered prefix, guarded shared read, permission, fault, quota, cancellation and return");
    }

    private static void Trust()
    {
        string code = "int main(int n){" + Mixed + "}";
        var program = Scalar(code);
        var package = Package("namespace Steps;public "+code);
        Check(program.Version==ScalarPlan.BlockSchema && package.Version==EntryPackage.BlockSchema,"block version");
        string text = program.Write(), json=Encoding.UTF8.GetString(package.Write());
        static string Change(string original,string before,string after)
        {
            Check(original.Contains(before), "fixture missing " + before);
            return original.Replace(before,after);
        }
        foreach (var (before,after) in new[] {
            (ScalarPlan.BlockSchema,ScalarPlan.IterationSchema), (ScalarPlan.BlockSchema,ScalarPlan.WideSchema),
            ("BlockField.0","BlockField.00"), ("BlockField.0","BlockField.64"),
            ("BlockResult","IterationResult"), ("BlockState","Record"),
            ("Iterate.Loop1","Iterate.Loop0"), ("locals.int.int","locals.view.int")
        })
            Invalid(()=>ScalarPlan.Read(Encoding.UTF8.GetBytes(Change(text,before,after))),before+" -> "+after);
        foreach (var (before,after) in new[] {
            (EntryPackage.BlockSchema,EntryPackage.IterationSchema), (EntryPackage.BlockSchema,EntryPackage.WideSchema),
            ("BlockField.0","BlockField.00"), ("BlockField.0","BlockField.64"), ("BlockResult","IterationResult"),
            ("BlockState","Record"), ("Iterate.Steps.Loop1","Iterate.Steps.Loop0"),
            ("locals.int.int","locals.view.int")
        })
            Invalid(()=>EntryPackage.Read(Encoding.UTF8.GetBytes(Change(json,before,after))),before+" -> "+after);
        string helper = """
            int main(int n){var sum=0;for(var i=0;i<n;i++){sum=sum+Part(i);}return sum;}
            int Part(int n){var total=0;for(var j=0;j<n;j++){total=total+1;}return total;}
            """;
        var indirect = Package("namespace Steps;public "+helper);
        string forged = Change(Encoding.UTF8.GetString(indirect.Write()),"BlockResult","IterationResult");
        Invalid(()=>EntryPackage.Read(Encoding.UTF8.GetBytes(forged.Replace(EntryPackage.BlockSchema, EntryPackage.IterationSchema))),
            "nested ordinary call hidden behind the old step marker");
        var prior = Scalar("int main(int n){var a=0;for(var i=0;i<n;i++){a=a+1;}return a;}");
        Check(prior.Version==ScalarPlan.IterationSchema,"unnecessary schema change");
        Check(Scalar("int main(int n){var a=0;{for(var i=0;i<n;i++){{a=a+1;}}}return a;}").Write()==prior.Write(),
            "braces changed the scalar model");
        Console.WriteLine("PASS block profile, cyclic calls, forged layouts and projections, transitive old-step rejection");
    }

    private static void DeepScopes()
    {
        const int count = 4096;
        string Nest(string body) => new string('{', count) + body + new string('}', count);
        string Main(string body) => "int main(int n){" + body + "}";

        var direct = Scalar(Main(Nest("return n;")));
        Check(ScalarRunner.Run(direct, 11).Equals(11), "deep lexical return");
        var scoped = Scalar(Main("var total=n;" + Nest(
            "var delta=1;if(n>0){total=total+delta;}else{total=total-delta;}") +
            "var delta=2;return total+delta;"));
        Check(ScalarRunner.RunChecked(scoped, 3).Equals(6) && ScalarRunner.Run(scoped, -3).Equals(-2),
            "deep scope lost a write or leaked a declaration");
        var loop = Scalar(Main("var total=0;for(var i=0;i<n;i++){" +
            Nest("total=total+1;") + "}return total;"));
        Check(ScalarRunner.RunChecked(loop, 4).Equals(4), "deep loop body");

        foreach (var (body, code, token) in new[] {
            (Nest("var hidden=1;") + "return hidden;", "MS5105", "hidden"),
            (Nest("var n=1;") + "return n;", "MS5104", "n="),
            (Nest("n=1;") + "return n;", "GV2043", "n="),
            (Nest("break;") + "return n;", "GV2042", "break"),
            (Nest("return n;") + "return 1;", "GV2041", "return")
        })
        {
            string source = Main(body);
            var analysis = DataCompiler.BindGive(Parse(source));
            Check(analysis.Diagnostics.Any(d => d.Code == code &&
                d.Span.Start == source.LastIndexOf(token, StringComparison.Ordinal)), "deep scope " + code);
        }
        Console.WriteLine($"PASS 3 executions and 5 refusals at {count} lexical scopes");
    }

    private static void Source()
    {
        foreach (var (body, code) in new[] {
            ("{break;}return n;","GV2042"), ("{continue;}return n;","GV2042"),
            ("var x=1;{var x=2;}return n;","MS5104"), ("{var x=1;}return x;","MS5105"),
            ("if(n>0){return 1;}","GV2040"), ("if(n>0){return 1;}else{return 2;}return 3;","GV2041"),
            ("var x=1;{x=false;}return x;","MS5109"), ("{n=2;}return n;","GV2043"),
            ("for(var i=0;i<n;i++){if(false){var q=missing;}break;}return n;","MS5105"),
            ("for(var i=0;i<n;i++){{i=2;}}return n;","GV2043"),
            ("for(var i=0;i<n;i++){{return false;}}return n;","MS5109")
        })
        {
            var result = DataCompiler.BindGive(Parse("int main(int n){"+body+"}"));
            Check(result.Diagnostics.Any(d=>d.Code==code),body+" "+string.Join(" ",result.Diagnostics));
        }
        string guardChain = "int main(int n){" + string.Concat(Enumerable.Repeat("if(n==0){return 1;}",16384)) + "return n;}";
        var exhausted = DataCompiler.BindGive(Parse(guardChain));
        Check(exhausted.Diagnostics.Any(d=>d.Code=="MS5113"), "unbounded sequence of partial exits");
        DeepScopes();
        string nested = "int main(int n){"+new string('{',16384)+"return n;"+new string('}',16385)+" int Next(){return 1;}";
        var tree = Parse(nested);
        Check(tree.Diagnostics.IsEmpty && tree.Root.Functions.Last().Name.Text=="Next" &&
            tree.Root.DescendantNodes().OfType<BlockSyntax>().Count()==16385, "lost nested block or declaration");
        string source = "int main(int n){"+Mixed+"} int Next(){return 1;}";
        int edits=0;
        for (int i=0;i<source.Length;i++)
        foreach (var edit in new[]{source[..i],source.Remove(i,1),source.Insert(i,"}")})
        {
            tree=Parse(edit);
            Check(tree.ToFullString()==edit && tree.Root.DescendantNodes().All(s =>
                s.Span.Start >= 0 && s.Span.End <= edit.Length),$"lost text at {i}");
            _=EditorModel.Create(tree);
            _=DataCompiler.BindGive(tree);
            edits++;
        }
        Console.WriteLine($"PASS {edits} partial edits, sibling recovery, lexical scope and destination diagnostics");
    }
}
