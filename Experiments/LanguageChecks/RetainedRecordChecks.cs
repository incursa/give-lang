// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class RetainedRecordChecks
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception("Retained product: " + reason);
    }

    static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Expected retained product rejection.");
    }

    static void Fails<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    internal static void Test()
    {
        const string value = """
            namespace Shop.Print;
            public record Page { int number; requires Positive; }
            private bool Positive(int number) { return number > 0; }
            """;
        const string range = """
            namespace Shop.Print;
            public record Section {
                Page first; Page last;
                requires Ascending;
                operation int Count() { return self.last.number - self.first.number + 1; }
            }
            private bool Ascending(Page first, Page last) { return first.number <= last.number; }
            public Section Make(int a, int b) { return Section(Page(a),Page(b)); }
            public int Size(Section section) { return section.Count(); }
            """;
        const string header = "namespace Print.Api; import Shop.Print; ";
        const string api = header + """
            private bool Positive(int ignored) { return true; }
            public int Total(int a, int b) { return Size(Make(a,b)); }
            public int Direct(int a, int b) { return Section(Page(a),Page(b)).Count(); }
            public int Selected(bool pick, int a, int b) {
                var first = Make(a,b);
                var second = Make(1,1);
                var chosen = if (pick) { first } else { second };
                return chosen.Count();
            }
            """;
        const string other = "namespace Print.Api; public int Other(int a){ return a + 100; }";
        var lib = GiveModule.Create("Shop.Print", [new(value), new(range)]);
        var library = lib.Write();
        var packed = GiveModule.Read(library, Convert.ToHexStringLower(SHA256.HashData(library)));
        var original = new GivePackage([new(api), new(other)], modules: [packed]);
        var bytes = original.Model.Write();
        var model = EntryPackage.Read(bytes);
        Check(model.Version == "give.entries.v3" && bytes.SequenceEqual(model.Write()), "wire");
        Check(bytes.SequenceEqual(new GivePackage([new(other, "moved.gv"), new(api, "app.gv")],
            modules: [lib]).Model.Write()), "stable moves");
        Check(model.Exports.Length == 4 && model.Analyze("Print.Api.Total").Plan.Steps.Length == 4, "retention");
        Reject(() => model.Analyze("Shop.Print.Positive"));
        Reject(() => model.Analyze("Shop.Print.Size"));
        Reject(() => new GivePackage([new(api), new(value)], modules: [packed]));
        Reject(() => new GivePackage([new(api)], modules: [packed, packed]));
        foreach (var invalid in new[]
        {
            "public int Bad(){ return Ascending(Page(1),Page(2)); }",
            "public int Bad(){ return Count(Make(1,2)); }",
            "record Page{ int number; } public int Bad(){ return 0; }",
            "record Other{ int number; } public int Bad(){ return Section(Other(1), Page(2)).Count(); }",
            "record Secret{ int x; } public Secret Leak(){ return Secret(1); }",
            "public int Bad(){ return Page(1).Count(); }"
        }) Reject(() => new GivePackage([new(header + invalid)], modules: [lib]));
        var second = GiveModule.Create("Catalog", [new("namespace Catalog; public record Page { long number; }")]);
        Reject(() => new GivePackage([new(header + "import Catalog; public int F(){ return 1; }")], modules: [lib, second]));
        Reject(() => EntryPackage.Read(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes).Replace("entries.v3","entries.v1"))));
        Reject(() => EntryPackage.Read(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes).Replace(
            "Page.number.int", "Page.number.bool"))));
        Reject(() => EntryPackage.Read(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes).Replace(
            "@unit.Shop.Print", "@" + new string('a', 64)))));
        var linked = model.Link(model.Exports, []);
        EntryRunner Runner(string name) => new(linked["Print.Api." + name], (_, _) => throw new Exception());
        foreach (string entry in new[] { "Total", "Direct" })
        {
            var run = Runner(entry);
            Check(run.Run([3, 6]) is 4 && run.RunChecked([3, 6]) is 4, entry);
            foreach (var bad in new[] { (4, 2), (0, 1), (1, -3) })
            {
                Fails<ContractException>(() => run.Run([bad.Item1, bad.Item2]));
                Fails<ContractException>(() => run.RunChecked([bad.Item1, bad.Item2]));
            }
        }
        var choose = Runner("Selected");
        Check(choose.Run([false, -10, 0]) is 1 && choose.RunChecked([true, 1, 99]) is 99, "branch");
        Fails<ContractException>(() => choose.Run([true, -10, 0]));
        Parallel.For(1, 501, i => Check(choose.Run([true, i, 2*i]) is int n && n == i+1, "separate frames"));

        // Make a private edit in a split namespace. A new predicate must reach
        // both the imported constructor and the direct consumer construction.
        var first = new GivePackage([new(value), new(range), new(api), new(other)]);
        var updated = new GivePackage([new(value.Replace("> 0", "> 2")), new(range), new(api), new(other)], first);
        Check(updated.Rebound is ["Shop.Print"], "selective binding");
        Check(ReferenceEquals(first.Model.Analyze("Print.Api.Other"), updated.Model.Analyze("Print.Api.Other")), "retained summary");
        foreach (string name in new[] {"Print.Api.Direct", "Print.Api.Total"})
        {
            Check(!ReferenceEquals(first.Model.Analyze(name), updated.Model.Analyze(name)), "changed validator");
            var fresh = new EntryRunner(updated.Model.Link([name], [])[name], (_, _) => throw new Exception());
            Fails<ContractException>(() => fresh.Run([2, 6]));
        }

        const string pairs = """
            namespace Choices;
            public record Pair { int first; int last; }
            public record Container { Pair inner; int spare; }
            public Container Make(int a, int b, int c) { return Container(Pair(a,b), c); }
            public int Pick(Container box){ return box.inner.first; }
            public serial int Wait(Container box){ var all=box; return box.inner.first; }
            """;
        const string receiver = """
            namespace Request;
            import Choices;
            read int External();
            public int Only(int a){return Pick(Make(a,External(),1/0));}
            public int All(int a){return Wait(Make(a,External(),1/0));}
            public int Last(int a,int b,int c){var box=Make(a,b,c);return box.spare;}
            """;
        var tuple = new GivePackage([new(pairs), new(receiver)]).Model;
        string only = "Request.Only", all = "Request.All";
        int providerSlot = tuple.Analyze(only).Plan.Steps.Single(s => s.Activity.Name == "host.Request.External").Activity.Id;
        Check(!tuple.Analyze(only).Slots.Contains(providerSlot) && tuple.Analyze(all).Slots.Contains(providerSlot),
            "projected demand");
        Check(tuple.Analyze("Request.Last").RequiredArguments is [2], "nested offsets");
        Reject(() => tuple.Link([only], [])); // preflight even a statically dormant read
        var routes = tuple.Link([only, all], [new(tuple.Analyze(only).Requirements.Single())]);
        int calls = 0;
        object Provider(HostBinding _, object[] args) { calls++; return 42; }
        var lazy = new EntryRunner(routes[only], Provider);
        Check(lazy.Run([17]) is 17 && lazy.RunChecked([19]) is 19 && calls == 0, "unused provider");
        var strict = new EntryRunner(routes[all], Provider);
        Fails<DivideByZeroException>(() => strict.Run([23]));
        Fails<DivideByZeroException>(() => strict.RunChecked([23]));
        Check(calls == 2, "strict product completion");
        Console.WriteLine("PASS retained record ports, named validators, moves, 500 calls, lazy projections and strict joins");
    }
}
