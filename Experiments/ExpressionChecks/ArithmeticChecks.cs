// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// Keep the unmarked Plus / interface controls in OperatorChecks unchanged.
// The checks below concern only explicit operator declarations.
internal static class ArithmeticChecks
{
    private const string Sum = """
        record Cents {
            int units;
            public static Cents operator +(Cents a, Cents b) { return Cents(a.units + b.units); }
        }
        """;
    private const string Other = "record Millis { int micros; }";
    private static string Program(string types, string body) =>
        $"namespace Rates;\n{types}\npublic int main(int n){{{body}}}";

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception("Arithmetic: " + message);
    }

    private static GiveBinding Bind(string program) =>
        DataCompiler.BindGive(SyntaxTree.ParseGiveText(new SourceText(program, "Rates.gv")));

    private static void Verify(string program, params (int Input, object Expected)[] cases)
    {
        var bound = Bind(program);
        var result = bound.Plan();
        if (!result.Diagnostics.IsEmpty || result.Scalar == null)
            throw new Exception(program + "\n" + string.Join("\n", result.Diagnostics));
        var scalar = ScalarPlan.Read(Encoding.UTF8.GetBytes(result.Scalar.Write()));
        var model = new GivePackage([new SourceText(program, "Rates.gv")]).Model;
        var package = EntryPackage.Read(model.Write());
        Check(model.Write().SequenceEqual(package.Write()), "unstable package");
        Check(package.Exports.SequenceEqual(["Rates.main"]), "operator exposed as an entry");
        var service = new EntryRunner(package.Link(["Rates.main"], [])["Rates.main"],
            (_, _) => throw new Exception("Unexpected host callback"));
        foreach (var (n, expected) in cases)
        foreach (Func<object> run in new Func<object>[] {
            () => ScalarRunner.Run(scalar, n), () => ScalarRunner.RunChecked(scalar, n),
            () => service.Run([n]), () => service.RunChecked([n]) })
        {
            object actual;
            try { actual = run(); }
            catch (Exception e) when (e.GetType().Equals(expected)) { continue; }
            Check(expected.Equals(actual), $"{n} got {actual}, expected {expected} in {program}");
        }
    }

    private static void Reject(string source, string code)
    {
        var bound = Bind(source);
        Check(bound.Diagnostics.Any(d => d.Code == code), source + "\nExpected " + code +
            " but got " + string.Join(" ", bound.Diagnostics));
        try { _ = new GivePackage([new SourceText(source, "Reject.gv")]).Model; }
        catch (InvalidDataException e) when (e.Message.Contains(code)) { return; }
        throw new Exception("Package accepted " + source);
    }

    public static void Run()
    {
        string forwards = Sum.Replace("Cents(a.units + b.units)", "a");
        const string left = "(Cents(3) + Cents(n+1)).units";
        Verify(Program(Sum, $"return {left};"), (2,6), (int.MaxValue, typeof(OverflowException)));
        foreach (string implementation in new[] {
            forwards, forwards.Replace("return a;", "return Cents(3);"),
            forwards.Replace("return a;", "var choose=(Cents x)=>x;return choose(a);") })
        {
            Verify(Program(implementation, $"return {left};"), (0,3), (int.MaxValue,typeof(OverflowException)));
            Verify(Program(implementation, $"return if(n==0){{{left}}}else{{8}};"), (0,3), (int.MaxValue,8));
            Verify(Program(implementation, $"var unused={left};return n;"), (int.MaxValue,int.MaxValue));
            Verify(Program(implementation, "return (Cents(3) + Cents(1/n)).units;"), (1,3), (0,typeof(DivideByZeroException)));
        }
        Verify(Program(forwards.Replace("return a;", "return b;"),
            "return (Cents(n+1) + Cents(2)).units;"), (0,2), (int.MaxValue,typeof(OverflowException)));
        Verify(Program(forwards + " record Order {Cents due;int ignored;}", """
            var order=Order(Cents(n),1/0);
            var other=Order(Cents(6),n+1);
            return (order.due + other.due).units;
            """), (6,6), (int.MaxValue,int.MaxValue));
        Verify(Program(Sum, "return (Cents(n)+Cents(1)+Cents(-1)).units;"), (4,4), (int.MaxValue,typeof(OverflowException)));
        Verify(Program(Sum, "return (Cents(n)+(Cents(1)+Cents(-1))).units;"), (int.MaxValue,int.MaxValue));
        Verify(Program(Sum, """
            var inc=(Cents x)=>x+Cents(1);
            var cost=0;
            for(var i=0;i<n;i++){cost=inc(Cents(cost)).units;}
            return cost;
            """), (0,0), (5,5));
        Verify(Program(Sum, "if(n==0 || (Cents(1)+Cents(1/n)).units==2){return 8;}return 9;"), (0,8), (1,8), (2,9));
        Verify(Program(forwards.Replace("int units;", "int units;requires Positive;") +
            " bool Positive(int x){return x>0;}", "return (Cents(3)+Cents(n)).units;"), (2,3), (0,typeof(ContractException)));
        Verify(Program(Sum.Replace("Cents b) {", "Cents b) requires (b.units>0) ensures (result.units<10) {"),
            "return (Cents(3)+Cents(n)).units;"), (2,5), (0,typeof(ContractException)), (7,typeof(ContractException)));
        Negative();
        Mixed();
        Imports();
        Host();
        Edits();
        Console.WriteLine("PASS checked arithmetic, independent obligations across providers, contracts, lazy siblings and grouping");
    }

    private static void Mixed()
    {
        const string mix = """
            record Cents {
                int units;
                public static Cents operator checked +(Cents a, Millis b) {
                    return Cents(a.units + b.micros / 10);
                }
            }
            """;
        const string second = """
            record Millis {
                int micros;
                public static Millis operator +(Cents a, Millis b) {return b;}
            }
            """;
        const string amount = "return (Cents(n)+Millis(20)).units;";
        Verify(Program(mix + Other, amount), (2,4), (int.MaxValue, typeof(OverflowException)));
        Reject(Program(mix + Other, "return (Millis(20)+Cents(n)).units;"), "MS5108");
        Reject(Program(mix + second, amount), "GV2052");
        Reject(Program(second + mix, amount), "GV2052");
        Verify(Program("record Name{int operator; operation int Get(){return self.operator;}}",
            "return Name(n).Get();"), (3,3));
        var wide = Sum.Replace("int units;", "long units;");
        Verify(Program(wide, "return if((Cents(n)+Cents(1)).units>Widen(n)){1}else{0};"),
            (int.MaxValue,1));
    }

    private static void Imports()
    {
        const string calc = "namespace Calc; import Prices; public int Total(int n){var p=Cents(n);return (p+Cents(4)).units;}";
        string declarations = "namespace Prices; " + Sum.Replace("record Cents", "public record Cents");
        var library = new SourceText(declarations, "Prices.gv");
        var consumer = new SourceText(calc, "Calc.gv");
        var packed = GiveModule.Create("Prices", [library]).Write();
        var digest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(packed));
        var module = GiveModule.Read(packed, digest);
        Check(module.Write().SequenceEqual(packed), "operator module pin changed");
        var edited = new SourceText(declarations.Replace("a.units + b.units", "a.units - b.units"), "Prices.gv");
        var revision = GiveModule.Create("Prices", [edited]).Write();
        try { GiveModule.Read(revision, digest); throw new Exception("accepted a stale operator pin"); }
        catch (InvalidDataException) { }
        var client = SyntaxTree.ParseGiveText(new SourceText(calc.Replace("Total", "main"), "Main.gv"));
        var standalone = module.Link(client).Plan();
        var scalar = standalone.Scalar ?? throw new Exception(string.Join("\n", standalone.Diagnostics));
        Check(ScalarRunner.Run(scalar, 2).Equals(6) && ScalarRunner.RunChecked(scalar, 2).Equals(6), "linked operator");
        var first = new GivePackage([library, consumer]);
        var second = new GivePackage([consumer, edited], first);
        Check(second.Rebound.SequenceEqual(["Prices"]), "body-only edit rebound consumers");
        foreach (var (source, expected) in new[] {
            (first, 6), (new GivePackage([consumer, library]), 6),
            (new GivePackage([consumer], modules: [module]), 6), (second, -2) })
        {
            var package = EntryPackage.Read(source.Model.Write());
            Check(package.Exports.SequenceEqual(["Calc.Total"]), "private package helper escaped");
            var runner = new EntryRunner(package.Link(["Calc.Total"], [])["Calc.Total"], (_, _) => throw new Exception());
            Check(runner.Run([2]).Equals(expected) && runner.RunChecked([2]).Equals(expected), "imported pick");
            int index = calc.IndexOf('+');
            Check(source.OperatorAt(consumer.Path, new(index,1)) is { Owner: "Cents", Symbol: "+" }, "source binding");
        }
        // Same helper name, parameter and result types in the ordinary ABI.
        // Removing operator permission must invalidate the caller.
        var ordinary = new SourceText(declarations.Replace("public static Cents operator +(Cents a, Cents b)",
            "public operation Cents op_Addition(Cents b)").Replace("a.units", "self.units"), library.Path);
        try { _ = new GivePackage([ordinary, consumer], first); throw new Exception("stale operator choice"); }
        catch (InvalidDataException e) when (e.Message.Contains("MS5108")) { }
        Console.WriteLine("PASS pinned and live checked operators, exact lookup, private edit, invalidated opt-out");
    }

    private static void Host()
    {
        string header = "namespace Fractions; read int Rate(); ";
        string all = header + Sum + """
            public int Shared(int n) {var p=Cents(Rate());return (p+p).units;}
            public int Fresh(int n) {return (Cents(Rate())+Cents(Rate())).units;}
            public int Skip(int n) {if(n==0){return 0;}return (Cents(Rate())+Cents(n)).units;}
            """;
        HostBinding read = new(new("host.Fractions.Rate", [], "int", Effect.Read));
        foreach (bool guided in new[] {false, true})
        foreach (string op in new[]{"Cents(a.units + b.units)", "a"})
        {
            var package = new GivePackage([new SourceText(all.Replace("Cents(a.units + b.units)", op), "Host.gv")]).Model;
            var linked = package.Link(package.Exports, [read]);
            void Count(string name, int n, int expected)
            {
                int calls = 0;
                var runner = new EntryRunner(linked["Fractions."+name], (_,_)=>++calls);
                _ = guided ? runner.Run([n]) : runner.RunChecked([n]);
                Check(calls==expected, $"{name} read {calls} times");
            }
            Count("Shared",1,1);
            Count("Fresh",1,2);
            Count("Skip",0,0);
            Count("Skip",2,1);
        }
        // An unused pure result does not remove independent ordered calls.
        string writes = "namespace Log; ordered audit int Write(int n); " + Sum + """
            public int Send(int n) {
                if(n==0){return 0;}
                var unused=Cents(Write(n))+Cents(Write(n+1));
                return n;
            }
            """;
        var logged = new GivePackage([new SourceText(writes,"Log.gv")]).Model;
        HostBinding output = new(new("host.Log.Write", ["int"], "int", Effect.Ordered, "audit"), "audit");
        var link = logged.Link(["Log.Send"], [output])["Log.Send"];
        foreach (bool guided in new[]{false,true})
        {
            var log = new List<int>();
            var service = new EntryRunner(link, (_,args)=> { log.Add((int)args[0]); return args[0]; });
            object Execute(int input) => guided ? service.Run([input]) : service.RunChecked([input]);
            Check(Execute(0).Equals(0) && log.Count==0, "unselected ordered operand");
            Check(Execute(3).Equals(3) && log.SequenceEqual([3,4]), "ordered operand drain");
            log.Clear();
            try { _=Execute(int.MaxValue); throw new Exception("lost successor fault"); }
            catch (OverflowException) { Check(log.SequenceEqual([int.MaxValue]), "lost ordered prefix"); }
        }
        string bad = all.Replace("a.units + b.units", "a.units + Rate()");
        try { _ = new GivePackage([new SourceText(bad,"Host.gv")]); throw new Exception("effectful operator"); }
        catch (InvalidDataException e) when (e.Message.Contains("GV4003")) { }
    }

    private static void Edits()
    {
        var code = Program(Sum, "return (Cents(n)+Cents(3)).units;") + "\nint Sibling(int x){return x;}";
        int count=0;
        for (int i=0; i<code.Length; i++)
        foreach (string edit in new[]{code[..i],code.Remove(i,1),code.Insert(i,"/"),code.Insert(i,"checked ")})
        {
            var tree=SyntaxTree.ParseGiveText(new SourceText(edit,"Edit.gv"));
            Check(tree.ToFullString()==edit && tree.Root.DescendantNodes().All(node =>
                node.Span.Start>=0 && node.Span.End<=edit.Length), "lost text or source span");
            _ = EditorModel.Create(tree);
            _ = DataCompiler.BindGive(tree);
            count++;
        }
        var older=SyntaxTree.ParseText(new SourceText(Sum+"\nint main(int n){return n;}","Legacy.msf"));
        Check(!older.Diagnostics.IsEmpty, "legacy profile accepted an operator");
        Console.WriteLine($"PASS {count} arithmetic edits through syntax, editor and binder, old grammar rejection");
    }

    private static void Negative()
    {
        const string add = "return (Cents(n)+Cents(1)).units;";
        Reject(Program("record Cents{int units; operation Cents Add(Cents b){return self;}}", add), "MS5108");
        Reject(Program(Sum+Other, "return (Cents(3)+Millis(5)).units;"), "MS5108");
        Reject(Program(Sum, "return (Cents(n)+1).units;"), "MS5108");
        Reject(Program(Sum, "return (1+Cents(n)).units;"), "MS5108");
        Reject(Program(Sum.Replace("operator +","operator unchecked +"), "return n;"), "GV2050");
        Reject(Program(Sum.Replace("operator +","operator &&"), "return n;"), "GV2050");
        Reject(Program(Sum.Replace("operator +","operator =="), "return n;"), "GV2050");
        Reject(Program(Sum.Replace("public static","private static"), "return n;"), "GV2050");
        Reject(Program(Sum.Replace("int units;", "int units;int other;"), "return n;"), "GV2051");
        Reject(Program(Sum.Replace("Cents b", "int b"), "return n;"), "GV2051");
        Reject(Program(Sum.Replace("Cents a, Cents b", "Cents a"), "return n;"), "GV2051");
        Reject(Program(Sum.Replace("return Cents(a.units + b.units);","serial force {var x=b.units;}return a;"),
            "return n;"), "GV2006");
        Reject(Program(Sum, "return Cents(n).op_Addition(Cents(1)).units;"), "GV2011");
    }
}
