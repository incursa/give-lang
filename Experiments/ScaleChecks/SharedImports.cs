// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// Keep the dependency topology but replace each tariff with a small consumer
// to isolate binding and summary reuse inside one ordinary package.
internal static class SharedImports
{
    private static void Require(bool condition, string detail)
    {
        if (!condition) throw new InvalidOperationException(detail);
    }

    private static GiveModule Pin(int factor, bool edited)
    {
        var signature = edited ? "int n,int extra" : "int n";
        var expression = edited ? "Cost(n)+extra" : "Cost(n)";
        string source = $$"""
            namespace Common;
            private int Cost(int n){return n*{{factor}};}
            public int Rate({{signature}}){return {{expression}};}
            public int Bonus(int n){return n+30;}
            """;
        var bytes = GiveModule.Create("Common", [new(source, "Common.gv")]).Write();
        return GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    private static EntryRunner Link(EntryPackage app, string route) =>
        new(app.Link([route], [])[route], (_, _) => throw new InvalidOperationException("Unexpected host"));

    internal static void Effects()
    {
        const string text = """
            namespace App;
            import Common;
            ordered ledger(a) int Send(int n);
            public int Main(int n) {
                var ignored = Send(Rate(n));
                return Send(Rate(n+1));
            }
            """;
        var app = new GivePackage([new(text)], modules: [Pin(3, false)]).Model;
        var binding = new HostBinding(app.Analyze("App.Main").Requirements.Single(), "ledger");
        var route = app.Link(["App.Main"], [binding])["App.Main"];
        foreach (bool strict in new[] { false, true })
        {
            var observations = new List<int>();
            object Send(HostBinding binding, object[] values)
            {
                observations.Add((int)values[0]);
                return values[0];
            }
            var runner = new EntryRunner(route, Send);
            object Run(int n) => strict ? runner.RunChecked([n]) : runner.Run([n]);
            Require((int)Run(4) == 15 && observations is [12, 15], "ordered calls");
            observations.Clear();
            try { Run(int.MaxValue / 3); throw new InvalidOperationException("Missing overflow."); }
            catch (OverflowException) { Require(observations is [2147483646], "lost earlier observation"); }
        }
    }

    internal static void Check(int regions)
    {
        var budget = new GiveBuildBudget(Units: regions + 1);
        var original = Pin(3, false);
        var bodyEdit = Pin(4, false);
        var signatureEdit = Pin(3, true);
        GivePackage Build(GiveModule module, bool live, bool edited, GivePackage? previous = null)
        {
            string call = edited ? "Rate(n,7)+Rate(n+1,7)" : "Rate(n)+Rate(n+1)";
            string method = live ? call : "n";
            ImmutableArray<SourceText> sources = [.. Enumerable.Range(0, regions).Select(i =>
                new SourceText($"namespace C.Z{i}; import Common; public int Ask(int n){{return {method};}}" +
                    "public int Other(int n){return n;}", $"Client{i}.gv"))];
            return new(sources, previous, modules: [module], budget: budget);
        }
        var unused = Build(original, false, false);
        var unusedEdit = Build(bodyEdit, false, false, unused);
        Require(unused.Model.Definitions.Length == regions * 2 &&
            unused.Model.Write().SequenceEqual(unusedEdit.Model.Write()), "unused module leaked");
        var live = Build(original, true, false);
        var changed = Build(bodyEdit, true, false, live);
        Require(changed.Rebound is ["Common"] && unusedEdit.Rebound is ["Common"], "body edit rebound a client");
        Require(changed.Model.Write().SequenceEqual(Build(bodyEdit, true, false).Model.Write()), "private rebuild");
        try
        {
            Build(signatureEdit, true, false, live);
            throw new InvalidOperationException("Accepted stale clients.");
        }
        catch (InvalidDataException e) when (e.Message.Contains("MS5107", StringComparison.Ordinal)) { }
        var fixedClients = Build(signatureEdit, true, true, live);
        Require(fixedClients.Rebound.Length == regions + 1, "stale import");
        Require(fixedClients.Model.Write().SequenceEqual(Build(signatureEdit, true, true).Model.Write()), "signature rebuild");
        foreach (var (build, expected) in new[] { (live, 27), (changed, 36), (fixedClients, 41) })
        {
            Require(build.Model.Definitions.Length == regions * 2 + 2, "duplicated helper");
            for (int i = 0; i < regions; i++)
            {
                string other = $"C.Z{i}.Other", ask = $"C.Z{i}.Ask";
                Require(ReferenceEquals(live.Model.Analyze(other), build.Model.Analyze(other)), "unrelated route");
                Require(ReferenceEquals(live.Model.Analyze(ask), build.Model.Analyze(ask)) == (build == live), "stale summary");
                var runner = Link(build.Model, ask);
                Require((int)runner.Run([4]) == expected && (int)runner.RunChecked([4]) == expected, ask);
            }
        }
        Console.WriteLine($"PASS {regions} pinned consumers, {regions*2} independent calls, " +
            $"private edit rebound {changed.Rebound.Length}, signature repair rebound {fixedClients.Rebound.Length}");
    }
}
