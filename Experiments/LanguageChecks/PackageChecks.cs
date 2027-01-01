// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class PackageChecks
{
    internal static void Test()
    {
        static void Check(bool yes) { if (!yes) throw new Exception("Incorrect package behavior."); }
        static void Reject(Action work)
        {
            try { work(); } catch (InvalidDataException) { return; }
            throw new Exception("Expected package rejection");
        }
        static GivePackage Build(params string[] units) => new([.. units.Select(source => new SourceText(source))]);
        const string math = """
            namespace Math.Orders;
            int Add(int n){return n + 1;}
            public int Step(int value, int ignored){return Add(value);}
            """;
        const string api = """
            namespace Api;
            import Math.Orders;
            int Add(int n){return n + 100;}
            public int Total(int n){return Step(n,1/0);}
            public int Other(int n){return Add(n);}
            """;
        var first = Build(api, math);
        var wire = first.Model.Write();
        var roundtrip = EntryPackage.Read(wire);
        Check(wire.SequenceEqual(roundtrip.Write()));
        Check(wire.SequenceEqual(Build(math,api).Model.Write()));
        Reject(() => roundtrip.Analyze("Math.Orders.Add"));
        Reject(() => roundtrip.Link(["Api.Add"], []));
        Check(roundtrip.Analyze("Math.Orders.Step").RequiredArguments is [0]);
        Check(roundtrip.Analyze("Api.Total").Dependencies.Length == 2);
        static int Call(EntryPackage app, string entry, int value) =>
            (int)new EntryRunner(app.Link([entry], [])[entry], (_,_) => throw new Exception()).Run([value]);
        Check(Call(roundtrip, "Api.Total", 42) == 43);
        Check(Call(roundtrip, "Api.Other", 42) == 142);
        var changed = new GivePackage([new(api), new(math.Replace("+ 1", "+ 4"))], first);
        Check(changed.Rebound is ["Math.Orders"]);
        Check(ReferenceEquals(first.Model.Analyze("Api.Other"), changed.Model.Analyze("Api.Other")));
        Check(!ReferenceEquals(first.Model.Analyze("Api.Total"), changed.Model.Analyze("Api.Total")));
        Check(Call(changed.Model, "Api.Total", 42) == 46 && Call(first.Model, "Api.Total", 42) == 43);
        Reject(() => new GivePackage([new(api), new(math.Replace("int ignored", "text ignored"))], first));
        Reject(() => Build(api, math.Replace("public ", "")));
        Reject(() => Build(api, math, math));
        Reject(() => Build(api.Replace("import Math.Orders;", ""), math));
        Reject(() => Build("namespace A; import B; public int F(){return 1;}",
            "namespace B; import A; public int H(){return 2;}"));
        Reject(() => Build("namespace A; public int F(){return F();}"));
        const string reader = "namespace A; read int Fetch(int n); int H(int n){return Fetch(n);} public int F(){return H(1);}";
        var read = EntryPackage.Read(Build(reader).Model.Write());
        Reject(() => read.Link(["A.F"], []));
        var grant = new HostBinding(new("host.A.Fetch", ["int"], "int", Effect.Read));
        var link = read.Link(["A.F"], [grant])["A.F"];
        int calls = 0;
        var runner = new EntryRunner(link, (_, args) => { calls++; return (int)args.Single() + 1; });
        Check(runner.Run([]).Equals(2) && calls == 1);
        Check(runner.RunChecked([]).Equals(2) && calls == 2);
        Reject(() => Build(reader.Replace("int H(", "ordered service int Save(int n); int H(")
            .Replace("return Fetch(n)", "return Save(Fetch(n))")));
        Reject(() => Build("namespace A; import B; import C; public int F(){return H();}",
            "namespace B; public int H(){return 0;}", "namespace C; public int H(){return 1;}"));
        Reject(() => EntryPackage.Read(wire[..^1]));

        // An ordinary call site is one activity. Flattening this chain would
        // exceed the scalar budget even though every definition is small.
        string library = "namespace Ladder; public int Advance(int n){return n" +
            string.Concat(Enumerable.Repeat("+1", 40)) + ";}";
        string caller = "namespace Batch; import Ladder; public int Repeat(int n){return " +
            string.Concat(Enumerable.Repeat("Advance(", 12)) + "n" + new string(')', 12) + ";}";
        var large = Build(library, caller).Model;
        Check(large.Analyze("Batch.Repeat").Plan.Steps.Length == 13);
        Check(Call(large, "Batch.Repeat", 0) == 480);

        // An imported serial helper owes completion even if its result is ignored.
        var serial = Build("namespace Calc; public serial int Exact(int n){var x=1/n;return 5;}",
            "namespace Api; import Calc; public int Ignore(int n){var v=Exact(n);return 7;}").Model;
        bool failed = false;
        try { Call(serial, "Api.Ignore", 0); } catch (DivideByZeroException) { failed = true; }
        Check(failed && Call(serial, "Api.Ignore", 1) == 7);

        // One changed library only invalidates routes that depend on its edited definition.
        var routes = "namespace Site; import Math.Orders; " + string.Join(" ", Enumerable.Range(0,100)
            .Select(i => $"public int Page{i}(int n){{return {(i < 50 ? "Step(n,0)" : "n")};}}"));
        var old = Build(routes, math);
        var updated = new GivePackage([new(routes), new(math.Replace("+ 1","+ 2"))], old);
        Check(updated.Rebound is ["Math.Orders"]);
        for (int i=0; i<100; i++)
        {
            var route = $"Site.Page{i}";
            Check(ReferenceEquals(old.Model.Analyze(route), updated.Model.Analyze(route)) == (i >= 50));
        }
        Console.WriteLine("PASS Give packages, retained calls, serial obligations, 100 routes and selective invalidation");
    }
}
