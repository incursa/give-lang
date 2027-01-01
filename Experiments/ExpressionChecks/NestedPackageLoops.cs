// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class NestedPackageLoops
{
    private const string Loop = "for(var i=0;i<2;i++)";
    private const string Inner = "namespace A; public int Next(int x){var n=x;" + Loop + "{n=n+1;}return n;}";
    private const string Outer = "namespace B; import A; public int Roll(int x){var n=x;" + Loop + "{n=Next(n);}return n;}";
    private const string Plain = "namespace A; public int Next(int x){return x+2;}";
    private const string Root = "B.Roll";

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception("Nested package loops: " + detail);
    }

    private static string Terminal(EntryPackage model, string name)
    {
        var plan = model.Definitions.Single(p => p.Name == name).Plan;
        return plan.Steps[plan.Result - 1].Activity.Name;
    }

    private static void Expect(EntryPackage model, int x, object expected, int visits, int limit = 100)
    {
        var bytes = model.Write();
        var copy = EntryPackage.Read(bytes);
        Check(bytes.SequenceEqual(copy.Write()), "retained package round trip");
        var runner = new EntryRunner(copy.Link([Root], [])[Root], (_, _) => throw new Exception("unexpected host call"));
        foreach (bool guided in new[] { true, false })
        {
            int count = 0;
            var options = new IterationOptions(limit, e => { if (e.Phase == IterationPhase.Visit) count++; });
            object result;
            try { result = guided ? runner.Run([x], default, options) : runner.RunChecked([x], default, options); }
            catch (Exception e) when (expected is Type) { result = e.GetType(); }
            Check(expected.Equals(result) && count == visits,
                $"guided={guided}, input={x}, budget={limit}: expected {expected}/{visits}, got {result}/{count}");
        }
    }

    public static void Run()
    {
        SourceText a = new(Inner, "A.gv"), b = new(Outer, "B.gv");
        var direct = new GivePackage([b, a], entries: [Root]);
        Check(Terminal(direct.Model, "A.Loop0") == "IterationResult" &&
              Terminal(direct.Model, "B.Loop0") == "BlockResult", "qualified step names");
        Expect(direct.Model, 3, 7, 6, 6);
        foreach (int budget in new[] { 0, 1, 3, 5 })
            Expect(direct.Model, 3, typeof(IterationLimitException), budget, budget);
        Expect(direct.Model, int.MaxValue, typeof(OverflowException), 2);
        var outerFault = new GivePackage([a, new(Outer.Replace("Next(n)", "Next(n)+1"), "B.gv")]);
        Expect(outerFault.Model, int.MaxValue - 2, typeof(OverflowException), 3);

        // Only the compiler may choose the terminal. Forging the old simple
        // result must still fail verification when the linked call iterates.
        var forged = Encoding.UTF8.GetString(direct.Model.Write()).Replace("BlockResult", "IterationResult");
        try { EntryPackage.Read(Encoding.UTF8.GetBytes(forged)); throw new Exception("accepted invalid step"); }
        catch (InvalidDataException) { }

        try { _ = new GivePackage([b]); throw new Exception("accepted missing import"); }
        catch (InvalidDataException) { }
        var archive = GiveModule.Create("A", SyntaxTree.ParseGiveText(a)).Write();
        var module = GiveModule.Read(archive, Convert.ToHexStringLower(SHA256.HashData(archive)));
        var pinned = new GivePackage([b], modules: [module], entries: [Root]);
        Check(direct.Model.Write().SequenceEqual(pinned.Model.Write()), "pinned and source disagree");
        Expect(pinned.Model, -4, 0, 6);

        // A public Loop0 forces fresh synthetic names. Follow calls through
        // a third namespace and a private helper, even in a dormant arm.
        SourceText collision = new(Inner + " public int Loop0(int x){return 99;}", "A.gv");
        SourceText relay = new("namespace C; import A; int Relay(int n){return Next(n);}" +
            " public int Forward(int n){if(n<0){return n;}else{return Relay(n);}}", "C.gv");
        SourceText caller = new(Outer.Replace("import A", "import C").Replace("Next(n)", "Forward(n)"), "B.gv");
        var chained = new GivePackage([caller, relay, collision], entries: [Root]);
        Expect(chained.Model, -1, -1, 2, 2);
        Expect(chained.Model, 0, 4, 6);
        foreach (string header in new[] { "foreach(int i in Utf8(\"ab\"))", "foreach(var i in \"a🎸\")" })
        {
            var iterated = new GivePackage([new(Inner.Replace(Loop, header), "A.gv"), b], entries: [Root]);
            Expect(iterated.Model, 3, 7, 6);
        }
        var legacy = new GivePackage(GiveTextMode.LegacyExpansion, [collision, b]);
        Expect(legacy.Model, 0, 4, 6);

        // The caller is retained across both changes to the imported body.
        SourceText plain = new(Plain, "A.gv");
        var flat = new GivePackage([plain, b], direct, entries: [Root]);
        var again = new GivePackage([a, b], flat, entries: [Root]);
        Check(!flat.Rebound.Contains("B") && !again.Rebound.Contains("B"), "caller unexpectedly rebound");
        Check(Terminal(flat.Model, "B.Loop0") == "IterationResult" &&
            flat.Model.Write().SequenceEqual(new GivePackage([plain, b], entries: [Root]).Model.Write()) &&
            again.Model.Write().SequenceEqual(direct.Model.Write()), "stale loop marker after edit");
        Expect(flat.Model, 3, 7, 2);
        Expect(again.Model, 3, 7, 6);

        // A scalar route can reach a loop beyond its first part.
        static ScalarPlan Part(string body)
        {
            var analysis = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(body, "Part.gv")));
            return analysis.Scalar ?? throw new Exception(string.Join(" ", analysis.Diagnostics));
        }
        var first = Part("int main(int x){return x;}");
        var last = Part(Inner.Replace("namespace A; public int Next", "int main"));
        var library = ScalarComposition.Create([new("A.Id", first), new("A.Part", last)],
            [new("A.Next", ["A.Id", "A.Part"])]);
        var imported = new GivePackage([b], library: library, entries: [Root]);
        Expect(imported.Model, 3, 7, 6);
        Expect(imported.Model, 3, typeof(IterationLimitException), 5, 5);

        var unrelated = ScalarComposition.Create([new("A.Id", first), new("A.Part", last)],
            [new("A.Next", ["A.Id"]), new("A.Unused", ["A.Part"])]);
        var separate = new GivePackage(GiveTextMode.LegacyExpansion, [b], library: unrelated);
        Check(Terminal(separate.Model, "B.Loop0") == "IterationResult", "unrelated scalar route");
        Expect(separate.Model, 3, 3, 2);

        var constant = new GivePackage([a, new(Outer + " public const int Four=Roll(0);" +
            " public int Constant(int x){return Four+x;}", "B.gv")], entries: ["B.Constant"]);
        var folded = new EntryRunner(constant.Model.Link(["B.Constant"], [])["B.Constant"], (_, _) => throw new Exception());
        Check(folded.Run([3], default, new(0)).Equals(7), "nested build-time call");
        Console.WriteLine("PASS nested package loops, module pins, scalar imports, edit reuse, faults and visit budgets");
    }
}
