// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class PrivateShapeChecks
{
    private const string Main = "Client.main";
    private const ScalarFailure Contract = ScalarFailure.Contract;
    private const ScalarFailure Divide = ScalarFailure.DivisionByZero;
    private const string Layout = """
        private shape Base { int x; }
        private shape View extends Base { int y; }
        private record Row { int y; int spare; int x; }
        private int Get(Base b){return b.x;}
        private int Read(View v){return 10*Get(v)+v.y;}
        """;
    private const string Claims = """
        private interface Pair extends Positive { long y; requires Smaller; }
        private interface Positive { int x; requires Valid; }
        private record Both implements Pair { long y; int x; }
        private bool Valid(int x){return x>0;}
        private bool Smaller(int x,long y){return x<y;}
        private int First(Positive p){return p.x;}
        private int Read(Pair p){return First(p);}
        """;
    private const string Refinement = """
        private shape Nonzero { int value; requires Check; operation Inverse; }
        private record Item { int value; int spare; }
        private int Check(int value){return value;}
        private int Inverse(Nonzero item){return 12/item.value;}
        private Item Make(int n){return Item(n,1/0);}
        """;
    private const string Pricing = """
        private interface Cost { int x; operation int Price(int y) default Add; }
        private record Plain implements Cost { int x; }
        private record Special implements Cost { int x; override Price=Mul; }
        private int Add(Cost c,int y){return c.x+y;}
        private int Mul(Cost c,int y){return c.x*y;}
        private int Read(Cost c){return c.Price(5);}
        """;

    public static void Run()
    {
        // Each list of outcomes corresponds to n = 0, 1, 2, ... in order.
        Expect(Layout, "return Read(Row(3,1/0,n));", 3, 13, 23);
        Expect(Layout, "return Get(Row(1/0,1/0,n));", 0, 1, 2);
        Expect("private shape Base{int x;requires Valid;}private record R extends Base{int y;}" +
            "private bool Valid(int x){return x>0;}", "return R(n,2).y;", Contract, 2);

        // A parent view owes only its own requirements. Projection to Pair
        // checks both, including y even though Read ultimately returns x.
        Expect(Claims, "return First(Both(3,n));", Contract, 1, 2, 3);
        Expect(Claims, "return Read(Both(3,n));", Contract, 1, 2, Contract);
        Expect(Claims, "return First(Both(1/0,n));", Contract, 1);
        Expect(Claims, "return Read(Both(1/0,n));", Contract, Divide);
        Expect(Claims, "var r=Both(3,n);return if(r is Pair){Read(r)}else{9};", 9, 1, 2, 9);
        Expect(Claims, "var r=Both(3,n);return if(r is Positive){Read(r)}else{9};", 9, 1, 2, Contract);
        ArrayRows();
        Refinements();
        Dispatch();
        Libraries();
        ChangedValidator();
        Invalid();
    }

    private static void ArrayRows()
    {
        const string parent = "shape P{int x;}";
        const string child = "record Row extends P{int y;}";
        const string count = "return Count(Row[]());";
        Expect(parent + child, count, 0);
        Compare(Client("import Lib;" + parent + child +
            "public int main(int n){return Echo(Append(Row[](),Row(n,8))[0].x);}"),
            Library("private record Row{bool ok;}public int Echo(int n){return n;}"), [0, 1, 2]);
        Expect(parent + "record Only extends P{}", "return Append(Only[](),Only(n))[0].x;", 0, 1, 2);

        // The inherited columns precede the local field even when declared last.
        const string middle = "private shape Active extends P{bool enabled;}";
        const string row = "private record Reading extends Active{long y;}";
        foreach (string types in new[] { parent + middle + row, row + middle + parent })
            Expect(types, "var a=Append(Reading[](),Reading(n,true,7));" +
                "var b=ReplaceAt(a,0,Reading(3,false,9));" +
                "return if(a[0].enabled && !b[0].enabled){10*a[0].x+Narrow(b[0].y)}else{1/0};", 9, 19, 29);

        const string guarded = "private shape Key{int x;requires Valid;}private bool Valid(int x){return x>0;}";
        Expect(guarded + "private record Row extends Key{int y;}",
            "var a=Append(Row[](),Row(n,1/0));return Count(a)+a[0].x;", Contract, 2, 3);
        Expect(guarded + "private record Row extends Key{int y;requires Accept;}" +
            "private bool Accept(int x,int y){return 10/y>0;}",
            "return Count(Append(Row[](),Row(n,n/2)));", Contract, Divide, 1);
        Expect("private shape Range{int low;int high;requires Ordered;}" +
            "private bool Ordered(int low,int high){return low<high;}" +
            "private record Meter extends Range{int scale;requires Fits;}" +
            "private bool Fits(int low,int high,int scale){return (high-low)/scale>0;}",
            "return Count(Append(Meter[](),Meter(1,n,n-2)));", Contract, Contract, Divide, 1);
        // A nested concrete child can inherit its own constructor gate.
        Expect(guarded + "private record Cell extends Key{}private record Pair{Cell first;int other;}",
            "var rows=Append(Pair[](),Pair(Cell(n),1/0));return Count(Append(Cell[](),rows[0].first));",
            Contract, 1, 1);

        // A scalar link must still reject a foreign leaf whose owner has
        // already declared storage for it.
        var owner = Pin(Library("public record Token{int value;}" +
            "public int Size(int n){return Count(Append(Token[](),Token(n)));}"));
        var client = Client("import Lib;" + parent + "private record Box extends P{Token item;}" +
            "public int main(int n){return Count(Box[]());}");
        var linked = owner.Link(SyntaxTree.ParseGiveText(client));
        if (!linked.Diagnostics.Any(d => d.Code == "GV2087"))
            throw new Exception("An inherited array row imported a foreign layout.");

        var library = Pin(Library(parent + child + "public int Size(int n){" + count + "}"));
        var archived = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(library.Write())
            .Replace("give.module.v21", "give.module.v14", StringComparison.Ordinal));
        RejectBuild(() => GiveModule.Read(archived, Convert.ToHexStringLower(SHA256.HashData(archived))), "GV2121");

        var tree = SyntaxTree.ParseGiveText(Client(parent + child + "public int main(int n){" + count + "}"));
        foreach (var old in new[] { DataCompiler.BindGive(tree, GiveTextMode.LegacyExpansion),
            DataCompiler.BindGive(tree, GiveTextMode.Inline, replay: true) })
            if (!old.Diagnostics.Any(d => d.Code == "GV2085"))
                throw new Exception("Inherited array accepted under an original layout.");
    }

    private static void Refinements()
    {
        const string setup = "var a=Make(n);";
        Expect(Refinement, setup + "if(a is Nonzero){return a.Inverse();}return 8;", 8, 12, 6);
        Expect(Refinement, setup + "return if(a is Nonzero){8}else{a.Inverse()};", Contract, 8);
        Expect(Refinement, setup + "if(a is Nonzero){return Make(0).Inverse();}return 8;", 8, Contract);
        Expect(Refinement, setup + "if(a is Nonzero){a=Make(0);return a.Inverse();}return 8;", 8, Contract);
        Expect(Refinement, setup + "var old=a;if(a is Nonzero){a=Make(0);return old.Inverse();}return 8;", 8, 12);
        var fault = Refinement.Replace("return value;", "return 1/value;");
        Expect(fault, setup + "return if(a is Nonzero){1}else{2};", Divide, 1, 2);
        Expect(fault, setup + "return if(n!=0 && a is Nonzero){1}else{2};", 2, 1, 2);
    }

    private static void Dispatch()
    {
        Expect(Pricing, "return if(n==0){Read(Plain(3))}else{Read(Special(3))};", 8, 15);
        Expect(Pricing.Replace("return c.x*y;", "return c.x/0;"),
            "return if(n==0){Read(Plain(3))}else{Read(Special(3))};", 8, Divide);
        Expect(Pricing, "Cost a=Plain(3);var old=a;if(n!=0){a=Special(3);}return Read(a)*10+Read(old);", 88, 158);
        const string rates = """
            private shape Rate { int n; operation int Amount(int x) default Plus; }
            private shape Tax extends Rate { int y; }
            private record R { int n; int y; override Amount=Times; }
            private int Plus(Rate r,int x){return r.n+x;}
            private int Times(Rate r,int x){return r.n*x;}
            private int Cost(Tax t){return t.Amount(5);}
            """;
        Expect(rates, "return Cost(R(n,1));", 0, 5, 10);
        Expect(rates.Replace("override Amount=Times;", ""), "return Cost(R(n,1));", 5, 6, 7);
        const string rule = """
            private interface Rule { operation int Apply(int n) requires (0<n) ensures (result<6); }
            private record R implements Rule { int x; override Apply=Twice; }
            private int Twice(Rule r,int n){return n*2;}
            """;
        Expect(rule, "var r=R(1);return r.Apply(n);", Contract, 2, 4, Contract);
        const string self = """
            private interface Money { int x; operation Self Plus(Self rhs) requires (rhs.x<3) ensures (result.x<4); }
            private record Amt implements Money { int x; override Plus=Increase; }
            private Amt Increase(Amt a,Amt b){return Amt(a.x+b.x);}
            """;
        Expect(self, "var r=Amt(2);return r.Plus(Amt(n)).x;", 2, 3, Contract, Contract);
    }

    private static void Expect(string declarations, string body, params object[] expected)
    {
        SourceText Unit(string owner, string name) =>
            new($"namespace {owner};{declarations}\npublic int {name}(int n){{{body}}}", owner + ".gv");
        var local = Unit("Client", "main");
        Scalar(DataCompiler.BindGive(SyntaxTree.ParseGiveText(local)), local.Text, expected);
        Retained(new GivePackage([local], entries: [Main]).Model.Write(), local.Text, expected);
        Compare(Client("import Lib;public int main(int n){return Run(n);}"), Unit("Lib", "Run"), expected);
    }

    private static void Libraries()
    {
        // This shape is consumer-owned. Reordering and dropping fields cannot
        // grant an interface claim or force the unused field in the library.
        SourceText concrete = new("namespace Lib;public record Ticket{int other;int x;}" +
            "public Ticket Issue(int n){return Ticket(1/0,n);}", "Lib.gv");
        var client = Client("import Lib;private shape Sized{int x;}private int Read(Sized s){return s.x;}" +
            "public int main(int n){return Read(Issue(n));}");
        Compare(client, concrete, [0, 1, 2]);
        Inaccessible(new SourceText(client.Text.Replace("shape Sized", "interface Sized"), client.Path), concrete, "MS3058");

        // Coinciding operation spellings in a client cannot redirect a call
        // from the pinned helper to the client's structurally compatible view.
        const string call = "private record R{int x;}public int Run(int n){var r=R(n);return r.Price();}";
        var named = Library("private shape V{int x;operation Price;}private int Price(V r){return r.x+1;}" + call);
        var local = Client("import Lib;private shape V2{int x;operation Price;}private int Price(V2 r){return 99;}" +
            "public int main(int n){return Run(n);}");
        Compare(local, named, [1, 2]);
        var dispatch = Library("private shape V{int x;operation int Price() default Cost;}" +
            "private int Cost(V r){return r.x+1;}" + call);
        var other = Client("import Lib;private record Other{int x;}" +
            "public int main(int n){var item=Other(n);return item.Price();}");
        Inaccessible(other, named, "GV2011");
        Inaccessible(other, dispatch, "GV2011");
    }

    private static SourceText Library(string code) => new("namespace Lib;" + code, "Lib.gv");

    private static void Inaccessible(SourceText client, SourceText lib, string code)
    {
        var pin = Pin(lib);
        var analysis = pin.Link(SyntaxTree.ParseGiveText(client)).Plan();
        if (analysis.Scalar != null || !analysis.Diagnostics.Any(d => d.Code == code))
            throw new Exception($"Expected {code} when linking {client.Text}");
        RejectBuild(() => new GivePackage([client, lib], entries: [Main]), code);
        RejectBuild(() => new GivePackage([client], modules: [pin], entries: [Main]), code);
    }

    private static void Compare(SourceText client, SourceText lib, object[] expected)
    {
        var pin = Pin(lib);
        Scalar(pin.Link(SyntaxTree.ParseGiveText(client)), lib.Text, expected);
        var source = new GivePackage([client, lib], entries: [Main]).Model.Write();
        var linked = new GivePackage([client], modules: [pin], entries: [Main]).Model.Write();
        if (!source.SequenceEqual(linked)) throw new Exception("Pinned shape plan changed for " + lib.Text);
        Retained(linked, lib.Text, expected);
    }

    private static void Retained(byte[] wire, string source, object[] expected)
    {
        var package = EntryPackage.Read(wire);
        if (!wire.SequenceEqual(package.Write())) throw new Exception("Package replay changed for " + source);
        var runner = new EntryRunner(package.Link([Main], [])[Main], (_, _) => throw new Exception("Unexpected host"));
        Check(source, expected, (n, guided) => guided ? runner.Run([n]) : runner.RunChecked([n]));
    }

    private static void ChangedValidator()
    {
        var client = Client("import Lib;public int main(int n){return Run(n);}");
        var initial = Library(Refinement + "public int Run(int n){var a=Make(n);return if(a is Nonzero){a.Inverse()}else{8};}");
        SourceText changed = new(initial.Text.Replace("return value;", "return if(value==2){0}else{value};"), initial.Path);
        var original = new GivePackage([client, initial], entries: [Main]);
        var update = new GivePackage([client, changed], original, entries: [Main]);
        var clean = new GivePackage([client, changed], entries: [Main]);
        if (!update.Model.Write().SequenceEqual(clean.Model.Write())) throw new Exception("Stale shape validator");
        Retained(update.Model.Write(), changed.Text, [8, 12, 8]);
        Retained(original.Model.Write(), initial.Text, [8, 12, 6]);
    }

    private static void RejectBuild(Action build, string code)
    {
        try { build(); }
        catch (InvalidDataException e) when (e.Message.Contains(code, StringComparison.Ordinal)) { return; }
        throw new Exception("Expected rejection " + code);
    }

    private static GiveModule Pin(SourceText lib)
    {
        var wire = GiveModule.Create("Lib", [lib]).Write();
        return GiveModule.Read(wire, Convert.ToHexStringLower(SHA256.HashData(wire)));
    }

    private static SourceText Client(string text) => new("namespace Client;" + text, "Client.gv");

    private static void Scalar(GiveBinding binding, string source, object[] expected)
    {
        var analysis = binding.Plan();
        if (analysis.Scalar == null) throw new Exception(source + "\n" + string.Join("\n", analysis.Diagnostics));
        var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(analysis.Scalar.Write()));
        Check(source, expected, (n, guided) => guided ? ScalarRunner.Run(plan, n) : ScalarRunner.RunChecked(plan, n));
    }

    private static void Check(string source, object[] expected, Func<int, bool, object> run)
    {
        foreach (bool guided in new[] { false, true })
        for (int n = 0; n < expected.Length; n++)
        {
            object actual;
            try { actual = run(n, guided); }
            catch (Exception e) when (ScalarRunner.Classify(e) is { } failure) { actual = failure; }
            if (!expected[n].Equals(actual))
                throw new Exception($"At {n}, guided={guided} expected {expected[n]}, got {actual} for {source}");
        }
    }

    private static void Invalid()
    {
        Reject(Layout, "return Get(Base(n));", "GV2004");
        Reject(Claims, "return First(Positive(n));", "GV2004");
        Reject(Layout.Replace("int spare; int x;", "int spare; long x;"), "return Read(Row(3,1,n));", "MS3058");
        Reject(Layout.Replace("shape View", "interface View"), "return n;", "GV2006");
        Reject(Layout.Replace("extends Base", "extends View"), "return n;", "GV2006");
        var unmarked = Claims.Replace(" implements Pair", "");
        Reject(unmarked, "return Read(Both(3,n));", "MS3058");
        Reject(unmarked, "var x=Both(3,n);return if(x is Pair){1}else{0};", "GV2011");
        Reject(Pricing.Replace(" default Add", ""), "return Read(Plain(n));", "GV2012");

        const string types = "private shape P{int x;}private record Row extends P{int y;}";
        const string count = "return Count(Row[]());";
        Reject(types + "private record Other{int x;int y;}", "return Count(Append(Row[](),Other(n,n)));", "MS5108");
        Reject(types, "return Count(P[]());", "GV2084");
        Reject(types.Replace("int y;", "int x;"), count, "GV2006");
        Reject(types.Replace("extends P", "extends Missing"), count, "GV2006");
        Reject(types.Replace("shape P", "interface P"), count, "GV2006");
        Reject(types.Replace("int x;", "Row x;"), count, "GV2087");
        Reject("private record Cell{int x;}" + types.Replace("int x;", "Cell first;"), count, "GV2004");
        var echo = Library("public int Echo(int n){return n;}");
        // Neither an earlier private use nor declaration order makes the row public.
        const string privateUse = "private int Size(){return Count(Row[]());}";
        const string port = "public int Read(Row[] rows){return Count(rows);}";
        foreach (string body in new[] { privateUse + port, port + privateUse })
            RejectBuild(() => Pin(Library(types + body)), "GV4011");
        foreach (string access in new[] { "public", "internal" })
        {
            string names = types.Replace("private record", access + " record");
            Reject(names, count, "GV2087");
            Inaccessible(Client("import Lib;" + names + "public int main(int n){" + count + "}"), echo, "GV2087");
            RejectBuild(() => Pin(Library(names + "public int Run(int n){" + count + "}")), "GV4004");
        }

        var leak = Client(Layout.Replace("private int Get", "public int Get") + "public int main(int n){return n;}");
        RejectBuild(() => new GivePackage([leak], entries: [Main]), "GV4011");
        RejectBuild(() => Pin(Library(Layout + "public int Run(View v){return v.x;}")), "GV4011");
        RejectBuild(() => Pin(Library(Layout + "public int main(int n){return n;}")), "GV2010");

        static void Reject(string definitions, string body, string code)
        {
            var file = Client(definitions + "public int main(int n){" + body + "}");
            var analysis = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(file));
            if (analysis.Scalar != null || !analysis.Diagnostics.Any(d => d.Code == code))
                throw new Exception($"Expected {code} for {file.Text}\n" + string.Join("\n", analysis.Diagnostics));
            RejectBuild(() => new GivePackage([file], entries: [Main]), code);
        }
    }
}
