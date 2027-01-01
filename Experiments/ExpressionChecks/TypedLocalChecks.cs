// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class TypedLocalChecks
{
    private static SyntaxTree Parse(string code) => SyntaxTree.ParseGiveText(new(code, "Locals.gv"));

    private static void Check(bool holds, string issue)
    {
        if (!holds) throw new Exception("Typed locals " + issue);
    }

    private static GiveBinding Bind(string code)
    {
        var tree = Parse(code);
        Check(tree.ToFullString() == code && tree.Root.UsesTypedLocals, code);
        var binding = DataCompiler.BindGive(tree);
        Check(binding.Diagnostics.IsEmpty, code + "\n" + string.Join("\n", binding.Diagnostics));
        return binding;
    }

    private static void Reject(string code, string id, string? part = null)
    {
        var tree = Parse(code);
        var result = DataCompiler.BindGive(tree);
        Check(result.Diagnostics.Any(d => d.Code == id && (part == null ||
            code.AsSpan(d.Span.Start, d.Span.Length).SequenceEqual(part))), code + "\n" + string.Join("\n", result.Diagnostics));
        Check(result.LocalTypes.IsEmpty && result.Plan().Scalar == null && result.Plan().Entries == null, "invalid binding leaked");
    }

    public static void Run()
    {
        // BlockChecks re-reads both wire formats and executes each in
        // checked and guided mode against an independent expected result.
        int[] rows = [-3, 0, 1, 2, 5];
        BlockChecks.Compare("int x=5; int y=n; x=x+10; return x+y;", rows, n => n+15);
        BlockChecks.Compare("var a=n; {int t=a+2; a=t;} int t=3; return a+t;", rows, n => n+5);
        BlockChecks.Compare("if(n<0){int a=n-2;return a;} else {int a=n+2;return a;}", rows, n => n<0 ? n-2 : n+2);
        BlockChecks.Compare("if(n<0){return n;} long cost=n;if(n>0){int fee=5;cost=cost+fee;}return cost;",
            rows, n => (long)(n>0 ? n+5 : n), "long");
        BlockChecks.Compare("long y=1;for(var i=0;i<n;i++){long twice=i*2;y=y+twice;}return y;",
            rows, n => n<=0 ? 1L : 1L+n*(n-1), "long");
        BlockChecks.Compare("""
            int sum=0;
            for(var i=0;i<n;i++){
                int t=i+1;
                if(t==2){continue;}
                {int next=sum+t; sum=next;}
                if(t==3){break;}
            }
            return sum;
            """, rows, n => n<=0 ? 0 : n<=2 ? 1 : 4);
        BlockChecks.Compare("int initial=n;var f=(int k)=>{int t=k+initial;return t;};initial=42;return f(3);",
            rows, n => n+3);
        BlockChecks.Compare("serial section{int x=n;int t=12/x;}return n;", rows,
            n => n==0 ? typeof(DivideByZeroException) : n);
        BlockChecks.Compare("par section{int a=n+1;int b=n+2;}return a+b;", rows, n => n+n+3);
        BlockChecks.Compare("int hidden=12/n;return if(n==0){8}else{hidden};", rows, n => n==0 ? 8 : 12/n);
        BlockChecks.Compare("byte small=255; long wide=small; return wide+n;", rows, n => 255L+n, "long");
        BlockChecks.Compare("int[] a=Append(int[](),n);int[] copy=a;a=ReplaceAt(a,0,2);return copy[0]+a[0];", rows, n => n+2);
        BlockChecks.Compare("string title=\"value=\";text result=title+FormatInt(n);return result;", rows,
            n => FormattableString.Invariant($"value={n}"), "string");
        BlockChecks.Compare("int x=(int)Wide(n);return x;", rows, n => n, definitions: "long Wide(int x){return x;}");
        BlockChecks.Compare("long x=n;return x+1;", [int.MinValue, int.MaxValue], n => (long)n+1, "long");
        BlockChecks.Compare("int x=n;return x+1;", [0, int.MaxValue], n => n==int.MaxValue ? typeof(OverflowException) : n+1);

        const string product = """
            record Order{int qty; int hidden; requires Valid;
                operation int Next(){int next=self.qty+1;return next;}
            }
            bool Valid(int qty,int hidden){bool ok=qty>0;return ok;}
            int main(int n){Order item=Order(n,1/0);return if(n==0){9}else{item.Next()};}
            """;
        // Selecting one field leaves its sibling dormant. An operation
        // receives the whole record on this scalar call boundary.
        var projected = Bind(product.Replace("item.Next()", "item.qty+1")).Plan().Scalar!;
        var order = Bind(product.Replace(",1/0)", ",0)")).Plan().Scalar!;
        var complete = Bind(product).Plan().Scalar!;
        foreach (bool guided in new[] { true, false })
        {
            object RunOrder(int n) => guided ? ScalarRunner.Run(order,n) : ScalarRunner.RunChecked(order,n);
            Check(RunOrder(0).Equals(9) && RunOrder(4).Equals(5), "typed local inside a method");
            Check((guided ? ScalarRunner.Run(projected,4) : ScalarRunner.RunChecked(projected,4)).Equals(5), "dormant field");
            try
            {
                _ = guided ? ScalarRunner.Run(complete,4) : ScalarRunner.RunChecked(complete,4);
                throw new Exception("Lost demanded receiver field");
            }
            catch (DivideByZeroException) { }
            try { RunOrder(-2); throw new Exception("Lost validation"); } catch (ContractException) { }
        }
        var editor = EditorModel.Create(Parse(product));
        Check(editor.GetSymbolInfo(product.IndexOf("Order item", StringComparison.Ordinal))?.Definition.Start ==
              product.IndexOf("Order", StringComparison.Ordinal), "explicit type navigation");
        var facts = "long main(int n){long p=n;int q=3;return p+q;}";
        var checkedFacts = Bind(facts).LocalTypes;
        foreach (var decl in Parse(facts).Root.DescendantNodes().OfType<LetSyntax>())
            Check(checkedFacts.GetValueOrDefault(decl.Name.Span)==decl.DeclaredType?.Text, "resolved local type");
        const string helpers = """
            int main(int n){int a=Adjust(n);return a+Price;}
            int Adjust(int n){int raw=n+1;return raw;}
            int Square(int n){int squared=n*n; return squared;}
            const int Price=Square(5);
            """;
        Check(ScalarRunner.RunChecked(Bind(helpers).Plan().Scalar!, 4).Equals(30), "helper in a required initializer");
        const string app = """
            namespace Learn;
            import Give.Console;
            public int main(){
                Console.WriteLine("Starting program...");
                Console.WriteLine("Hello!");
                int x = 5;
                Console.WriteLine($"Value of x: {x}");
                x = x + 10;
                Console.WriteLine($"New value of x: {x}");
                return 0;
            }
            """;
        var inferred = DataCompiler.AnalyzeGive(Parse(app.Replace("int x =", "var x =")));
        Check(Bind(app).Plan().Entries!.Write().SequenceEqual(inferred.Entries!.Write()), "console model changed");

        foreach (var (body, id, part) in new[] {
            ("int x;return n;", "GV2120", "x"),
            ("int x=;return n;", "GV2120", "x"),
            ("Money x=n;return n;", "GV2003", "Money"),
            ("int f=(int x)=>x;return n;", "GV2120", "int"),
            ("int x=x;return n;", "MS5105", "x"),
            ("bool x=1;return n;", "MS5109", "1"),
            ("int x=true;return n;", "MS5109", "true"),
            ("byte x=256;return n;", "MS5109", "256"),
            ("long p=n;int x=p;return n;", "MS5109", "p"),
            ("int x=n;x=false;return x;", "MS5109", "false"),
            ("if(false){int x=false;}return n;", "MS5109", "false"),
            ("for(var i=0;i<0;i++){int z=true;}return n;", "MS5109", "true"),
            ("var x=1;int x=2;return n;", "MS5104", "x"),
            ("int x=n;{var x=n;}return n;", "MS5104", "x"),
            ("{int x=1;}return x;", "MS5105", "x"),
            ("int n=1;return n;", "MS5104", "n"),
            ("int[] a=bool[]();return n;", "MS3058", "bool[]()")
        }) Reject("int main(int n){"+body+"}",id,part);
        Reject("record A{int x;}record B{int x;}int main(){A a=B(2);return a.x;}", "MS3058", "B(2)");
        Reject("const int Cost=Build(); int Build(){int x=1/0;return x;} int main(){return Cost;}", "GV2015");
        Reject("int main(){return 1;}int Dormant(){int x=false;return x;}", "MS5109", "false");
        Reject("int main(){int z=1;return z;} X Bad<X,Y>(X a,Y b){X x=b;return a;}", "GV2082");
        const string fix = "int main(){int name; int safe=42;return safe;} int Next(){return 2;}";
        var invalid = Parse(fix);
        Check(invalid.Diagnostics is [{Code:"GV2120"}] && invalid.Root.Functions.Last().Name.Text=="Next" &&
            invalid.Root.DescendantNodes().OfType<LetSyntax>().Single().Name.Text=="safe", "sibling recovery");
        Check(!SyntaxTree.ParseText("int main(){int x=5;return x;}").Diagnostics.IsEmpty, "legacy parser accepted typed local");
        foreach (string source in new[]{product,helpers,app})
        {
            var original = Parse(source);
            foreach (var local in original.Root.DescendantNodes().OfType<LetSyntax>())
            {
                if (local.DeclaredType == null) continue;
                var changed = original.WithChanges([new(local.DeclaredType.Span, "var")]);
                var fresh = Parse(changed.ToFullString());
                Check(changed.Diagnostics.SequenceEqual(fresh.Diagnostics) &&
                    changed.Root.UsesTypedLocals == fresh.Root.UsesTypedLocals &&
                    changed.Root.DescendantNodes().OfType<LetSyntax>().Select(t => t.DeclaredType?.Text)
                        .SequenceEqual(fresh.Root.DescendantNodes().OfType<LetSyntax>().Select(t => t.DeclaredType?.Text)), "incremental edit");
            }
        }
        Console.WriteLine("PASS initialized locals, ordinary conversion, scope, demand, recovery and current application models");
    }
}
