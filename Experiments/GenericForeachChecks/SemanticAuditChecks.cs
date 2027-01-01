// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class SemanticAuditChecks
{
    private const string Identity = "private T Id<T>(T x){return x;}";
    private const string Main = "public int main(int n)";
    private const string Row = "private record Row{int value;operation int Get(){return self.value;}}";
    private static int checks;

    internal static void Run()
    {
        OpenExpressions();
        OpenCallConversions();
        OpenCasts();
        OpenRanges();
        Dependencies();
        Producers();
        LayoutDependencies();
        Blocks();
        GroupedOperands();
        OpenChoices();
        Console.WriteLine($"PASS {checks} semantic audit checks");
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
        ++checks;
    }

    private static SyntaxTree Parse(string body, string path = "Demo.gv", string owner = "Demo")
    {
        var tree = SyntaxTree.ParseGiveText(new SourceText($"namespace {owner};" + body, path));
        Check(tree.Diagnostics.IsEmpty && tree.ToFullString() == tree.SourceText.Text,
            tree.SourceText.Text + "\n" + string.Join("\n", tree.Diagnostics));
        return tree;
    }

    private static string Return(string expression) => Main + "{return " + expression + ";}";

    private static void Execute(GiveCompilation compilation, int expected, int input = 7)
    {
        Check(compilation.Diagnostics.IsEmpty && compilation.Model != null, string.Join("\n", compilation.Diagnostics));
        Execute(compilation.Model!, expected, input);
    }

    private static void Execute(EntryPackage model, int expected, int input = 7)
    {
        var bytes = model.Write();
        var reopened = EntryPackage.Read(bytes);
        Check(bytes.SequenceEqual(reopened.Write()), "Model changed on reload");
        var runner = new EntryRunner(reopened.Link(["Demo.main"], [])["Demo.main"],
            (_, _) => throw new Exception("Unexpected host call"));
        Check(runner.RunChecked([input]).Equals(expected) && runner.Run([input]).Equals(expected),
            $"Expected {expected} for {input}");
    }

    private static GiveCompilation Run(string body, int expected = 7, int input = 7)
    {
        var tree = Parse(body);
        var direct = DataCompiler.BindGive(tree);
        Check(direct.Diagnostics.IsEmpty, body + "\n" + string.Join("\n", direct.Diagnostics));
        var compilation = new GiveCompilation([tree]);
        Execute(compilation, expected, input);
        return compilation;
    }

    private static void Refuse(string body, string code, string? token = null)
    {
        var tree = Parse(body);
        bool Matches(Diagnostic d) => d.Code == code && (token == null ||
            tree.SourceText.Text.Substring(d.Span.Start, d.Span.Length) == token);
        var binding = DataCompiler.BindGive(tree);
        Check(binding.Diagnostics.Any(Matches) && binding.InferredArguments.IsEmpty,
            $"{body}\nExpected {code} at {token}, got {string.Join(" ", binding.Diagnostics)}");
        var compilation = new GiveCompilation([tree]);
        Check(compilation.Model == null && compilation.Package == null &&
            compilation.Diagnostics.Any(d => d.Document == tree.SourceText && Matches(d.Diagnostic)),
            $"{body}\nExpected {code}, got {string.Join(" ", compilation.Diagnostics)}");
    }

    private static void OpenExpressions()
    {
        const string pick = "private T Pick<T>(T x,T y,int n){";
        foreach (var guard in new[] { "true", "!false", "true!=false", "n>0 && n<8", "n*n==49", "n/7==1",
            "n%7==0", "-n<0", "false || ((n&7)==7)", "true || 1/(n-n)>0" })
        foreach (var local in new[] { "", "var extra=x;" })
            Run(Row + pick + local + $"return if({guard}){{x}}else{{y}};}}" +
                Return("Pick(Row(n),Row(0),n).value"));
        Run(pick + "return if(n>0 && n<8){x}else{y};}" + Return("Pick(n,0,n)"), 0, 9);
        Run("private A Pick<A,B>(A x,B y,int n){return if(!false && n*n>0){x}else{x};}" + Return("Pick(n,true,n)"));
        foreach (var wrong in new[] { "x*x>0", "n&&true", "true+1>0", "false || x", "x==n", "!n", "y<n" })
            Refuse(pick + $"return if({wrong}){{x}}else{{y}};}}" + Return("n"), "GV2082");
    }

    private static void OpenChoices()
    {
        const string unary = "private T Pick<T>(T x,T y,int n){";
        const string pair = "private A Pick<A,B>(A x,A y,B key,int n){";
        const string tail = ";return if(k+1>2147483647){x}else{y};}";
        foreach (string expression in new[]
        {
            "if(n>0){n}else{0L}",
            "if(n<=0){0L}else{n}",
            "if(n==0){0}else{(if(n>0){n}else{1L})}",
            "if(n>0){if(n==1){1L}else{n}}else{0}"
        })
        {
            string body = "var k=" + expression + tail;
            Run(unary + body + Return("n"));
            var simple = Run(Row + unary + body + Return("Pick(Row(7),Row(9),n).value"), 7, int.MaxValue);
            Execute(simple, 9, 0);
            var paired = Run(pair + body + Return("Pick<int,bool>(13,17,true,n)"), 13, int.MaxValue);
            Execute(paired, 17, -1);
            Compare(Identity + Return("if(Id@(" + expression + ")==7){7}else{0}"), "long");
        }

        // A fitting literal can use the width of a computed operand.
        const string pickTag = "private T Pick<T>(T x,T y,byte tag,int n){byte k=if(n>0){tag}else{255};" +
            "return if(k==255){x}else{y};}";
        var tag = Run(pickTag + Return("Pick<int>(7,9,4,n)"), 7, 0);
        Execute(tag, 9, 1);
        Refuse(pickTag.Replace("{255}", "{256}") + Return("n"), "GV2082", "byte");

        // Only a concrete common width can reconcile different arms.
        foreach (var prefix in new[] { unary, pair })
        {
            foreach (string other in new[] { "true", "x" })
                Refuse(prefix + "var k=if(n>0){n}else{" + other + "};return x;}" + Return("n"), "GV2082", other);
            Refuse(prefix.Replace("int n", "long n,ulong m") +
                "var k=if(n>0){n}else{m};return x;}" + Return("n"), "GV2082", "m");
        }
        Refuse(pair + "var k=if(n>0){x}else{key};return x;}" +
            Return("Pick<int,int>(7,9,11,n)"), "GV2082", "key");
    }

    private static void OpenCallConversions()
    {
        const string select = "private T Select<T>(T x,T y,long count){return if(count>0){x}else{y};}";
        const string relay = "private U Route<U>(U x,U y,int n){return Select@(x,y,n);}";
        const string route = "Route(Row(31),Row(47),n).value";
        foreach (string argument in new[] { "", "<U>" })
        {
            string source = Row + select + relay.Replace("@", argument) + Return(route);
            Run(source, 31, 1);
            Run(source, 47, -1);
            Refuse(select + relay.Replace("@", argument).Replace("int n", "ulong n") + Return("n"), "GV2082", "n");
            Refuse(select + relay.Replace("@", argument).Replace("x,y,n", "x,true,n") + Return("n"), "GV2082", "true");
        }

        const string readTag = "private A ReadTag<A,B>(A data,A fallback,B key,byte tag){return if(tag==255){data}else{fallback};}";
        const string packet = "private X Packet<X,Y>(X a,X b,Y k){return ReadTag@(a,b,k,#);}";
        foreach (string argument in new[] { "", "<X,Y>" })
        {
            string source = readTag + packet.Replace("@", argument);
            Run(source.Replace("#", "((255))") + Return("Packet(83,19,true)"), 83);
            Run(source.Replace("#", "0") + Return("Packet(83,19,true)"), 19);
            foreach (string bad in new[] { "256", "true", "k" })
                Refuse(source.Replace("#", bad) + Return("n"), "GV2082", bad);
            Refuse(source.Replace("Y k)", "Y k,int tag)").Replace("#", "tag") + Return("n"), "GV2082", "tag");
        }
    }

    private static void OpenCasts()
    {
        const string pick = "private T Pick<T>(T x,T y,int n){return if((byte)n==7){x}else{y};}";
        const string choice = "Pick(Row(31),Row(47),n).value";
        var program = Run(Row + pick + Return(choice), 31);
        Execute(program, 47, 255);
        Run(Row + pick + Return("if(n<0){0}else{" + choice + "}"), 0, -1);
        var model = EntryPackage.Read(program.Model!.Write());
        var runner = new EntryRunner(model.Link(["Demo.main"], [])["Demo.main"],
            (_, _) => throw new Exception("Unexpected host call"));
        foreach (int n in new[] { -1, 256 })
        foreach (bool verify in new[] { false, true })
        {
            try
            {
                _ = verify ? runner.RunChecked([n]) : runner.Run([n]);
                throw new Exception($"Dropped byte overflow at {n}");
            }
            catch (OverflowException) { ++checks; }
        }

        const string packet = "private A Packet<A,B>(A data,A fallback,B key,byte tag){" +
            "return if((int)tag==255){data}else{fallback};}";
        foreach (string types in new[] { "", "<int,bool>" })
            Run(packet + Return($"Packet{types}(83,19,true,(byte)n)"), 83, 255);
        Run(pick.Replace("(byte)n", "(int)(char)((long)n)") + Return("Pick(n,0,n)"));
        Run(pick.Replace("(byte)n", "(int)(bit)1+6") + Return("Pick(n,0,n)"));

        // Invalid casts fail even when the helper has no caller.
        foreach (string bad in new[] { "(byte)x", "(int)x", "(byte)true", "(int)\"7\"", "(byte)(256)",
            "(byte)(long)256", "(byte)'Ā'", "(bit)2", "(char)55296", "(bit)'a'" })
            Refuse(pick.Replace("(byte)n", bad) + Return("n"), "GV2082", bad);
        Refuse("private record byte{int value;}" + pick + Return("n"), "GV2082", "(byte)n");
        Refuse(packet.Replace("(int)tag", "(byte)key") + Return("n"), "GV2082", "(byte)key");
        Refuse(packet.Replace("(int)tag", "(int)key") + Return("Packet<int,long>(83,19,7L,255)"), "GV2091");
    }

    private static void OpenRanges()
    {
        const string read = "private T ReadTag<T>(T yes,T no,byte tag){return if(tag==255){yes}else{no};}";
        const string route = "private U Route<U>(U x,U y,int n){return ReadTag<U>(x,y,#);}";
        const string call = "Route(Row(7),Row(9),n).value";
        const string range = "if(n>0){255}else{0}";
        foreach (string argument in new[]
        {
            range, "((" + range + "))", "if(n<=0){0}else{255}",
            "if(n>0){255}else{if(n==0){1}else{0}}", "if(n>0){(if(n==1){255}else{255})}else{0}",
            "(long)(" + range + ")", "if(n>0){(long)255}else{0L}"
        })
        {
            var ordinary = Run("private int ReadTag(byte tag){return if(tag==255){7}else{9};}" +
                Return("ReadTag(" + argument + ")"), 7, 1);
            Execute(ordinary, 9, 0);
            var program = read + route.Replace("#", argument);
            Run(program + Return("n"));
            var open = Run(Row + program + Return(call), 7, 1);
            Execute(open, 9, 0);
        }
        foreach (string argument in new[]
        {
            "if(n>0){256}else{0}", "if(n>0){255}else{-1}", "if(n>0){n}else{0}",
            "if(n>0){0}else{if(n==0){256}else{255}}", "(long)(if(n>0){0}else{256})"
        })
            Refuse(read + route.Replace("#", argument) + Return("n"), "GV2082", argument);

        // Narrowing a choice explicitly checks only the selected value at run time.
        string cast = "(byte)(if(n>0){255}else{-1})";
        var model = Run(Row + read + route.Replace("#", cast) + Return(call), 7, 1).Model!;
        var runner = new EntryRunner(EntryPackage.Read(model.Write()).Link(["Demo.main"], [])["Demo.main"],
            (_, _) => throw new Exception("Unexpected host call"));
        foreach (bool guided in new[] { false, true })
        {
            try
            {
                _ = guided ? runner.Run([0]) : runner.RunChecked([0]);
                throw new Exception("Dropped conditional cast overflow");
            }
            catch (OverflowException) { ++checks; }
        }

        const string pair = "private A ReadTag<A,B>(A yes,A no,B key,byte tag){return if(tag==255){yes}else{no};}" +
            "public X SelectTag<X,Y>(X x,X y,Y key,int n){return ReadTag(x,y,key,#);}";
        var library = new SourceText("namespace Tags;" + pair.Replace("#", range), "Tags.gv");
        var bytes = GiveModule.Create("Tags", [library]).Write();
        var module = GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        var client = new SourceText("namespace Demo;import Tags;" + Return("SelectTag<int,bool>(7,9,true,n)"), "Demo.gv");
        foreach (var package in new[] { new GivePackage([client, library]), new GivePackage([client], modules: [module]) })
        {
            Execute(package.Model, 7, 1);
            Execute(package.Model, 9, 0);
        }
    }

    private static void Dependencies()
    {
        const string forward = "private U Pass<U>(U a){return Id(a);}";
        const string outer = "private V Relay<V>(V b){return Pass((b));}";
        var unsubstituted = Parse(forward + Identity + Return("n"));
        Check(DataCompiler.UsesInferredCalls(unsubstituted.Root) &&
            DataCompiler.BindGive(unsubstituted, GiveTextMode.LegacyExpansion).Diagnostics is [{ Code: "GV2127" }],
            "An uncalled open inference lost its source requirement");
        string main = Return("Relay(Row(n)).value");
        foreach (var source in new[] { main + outer + forward + Identity + Row, Row + Identity + forward + outer + main })
            Run(source);
        var uses = Run(Identity + forward + Return("if(Pass(true)){Pass(n)}else{0}"));
        var document = uses.Documents.Single();
        var inner = document.Root.DescendantNodes().OfType<InvocationSyntax>().Single(call => call.Name.Text == "Id");
        Check(uses.Package!.InferredArgumentAt(document.SourceText.Path, inner.Name.Span) == "U" &&
            uses.GetSemanticModel(document).GetCall(inner) == null, "Published the last closed substitution for an open use");
        Run(Identity + "private U Pass<U>(U[] a){return Id(a[0]);}" + Return("Pass(Append(int[](),n))"));
        Run("private K First<K,V>(K a,V b){return a;}private A Other<A,B>(A x,B y){return First(x,y);}" +
            Return("Other(n,true)"));
        Run("private K First<K,V>(K a,V b){return a;}private A Other<A>(A x){return First(x,1);}" +
            Return("Other(n)"));

        var caller = Parse(Return("Relay(n)"), "Caller.gv");
        var relay = Parse(outer, "Relay.gv");
        var pass = Parse(forward, "Pass.gv");
        var dependency = Parse(Identity, "Identity.gv");
        var missing = new GiveCompilation([caller, relay, pass]);
        Check(missing.Model == null && missing.Diagnostics.Any(d => d.Document == pass.SourceText &&
            d.Diagnostic.Code == "GV2082"), "A missing helper supplied evidence");
        var complete = new GiveCompilation([caller, relay, pass, dependency], previous: missing);
        Execute(complete, 7);
        var reversed = new GiveCompilation([dependency, pass, relay, caller]);
        Execute(reversed, 7);
        Check(complete.Model!.Write().SequenceEqual(reversed.Model!.Write()) && missing.Model == null,
            "A dependency changed a previous snapshot or depended on file order");

        var library = new SourceText("namespace Utility;" + (Identity + forward).Replace("private ", "public "), "Utility.gv");
        var bytes = GiveModule.Create("Utility", [library]).Write();
        var pin = GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        var app = Parse("import Utility;" + Row + Return("Pass(Row(n)).value"));
        Execute(new GivePackage([app.SourceText, library]).Model, 7);
        Execute(new GiveCompilation([app], modules: [pin]), 7);

        const string cycle = "private T Left<T>(T x){return Right(x);}private U Right<U>(U y){return Left(y);}";
        Refuse(cycle + Return("n"), "GV2083", "Left");
        Refuse("private T Loop<T>(T x){return Loop(x);}" + Return("n"), "GV2083", "Loop");
        Refuse("private T Broken<T>(T x){return Id(x,x);}" + Identity + Return("n"), "GV2082", "Id");
        Refuse("private T Same<T>(T x,T y){return x;}private U Mixed<U>(U x){return Same(x,0);}" +
            Return("n"), "GV2082");
        Refuse("private T[] Empty<T>(){return T[]();}private U[] Make<U>(){return Empty();}" + Return("n"),
            "GV2082", "Empty");
        Refuse("private bool Same<T>(T x,T y){return x==y;}private bool Test<U>(U x,U y){return Same(x,y);}" +
            Row + Return("if(Test(Row(n),Row(n))){n}else{0}"), "GV2089");
        Refuse("private int Left(int x){return Right(x);}private int Right(int y){return Left(y);}" +
            Return("n"), "MS5110", "Left");
        Refuse(Main + "{var a=b;var b=n;return a;}", "MS5105", "b");
    }
}
