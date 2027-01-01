// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// Source validity, visibility, emitted definitions and runtime demand are
// distinct. These controls exercise the boundaries together.
internal static class SelectionChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("Selection: " + message);
    }

    private static void Invalid(Action action, string reason)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Accepted " + reason);
    }

    public static void Run()
    {
        var source = new SourceText("""
            namespace Ledger;
            read int Load();
            ordered log int Write(int n);
            public int main(int n) {
                var discard = 1 / n;
                var pending = Load();
                var sum = 0;
                var first = Write(-1);
                for (var i = 0; i < n; i++) {
                    if (i == 3) { break; }
                    var receipt = Write(i);
                    sum = sum + 1;
                }
                var last = Write(-2);
                return n;
            }
            private int Other(int n) { return n + 1; }
            public int Extra(int n) { return Other(n); }
            """, "Ledger.gv");
        const string main = "Ledger.main", extra = "Ledger.Extra";
        var all = new GivePackage([source]);
        var only = new GivePackage([source], all, entries: [main]);
        var alternate = new GivePackage([source], only, entries: [extra]);
        var restored = new GivePackage([source], alternate);
        Check(only.Rebound.IsEmpty && alternate.Rebound.IsEmpty && restored.Rebound.IsEmpty, "root-only change rebound source");
        Check(all.Model.Write().SequenceEqual(restored.Model.Write()), "selection lost a bound definition");
        Check(only.Model.Definitions.Length == 2 && only.Model.Exports.SequenceEqual([main]), "extra entry or omitted step");
        Check(alternate.Model.Definitions.Select(d => d.Name).Order().SequenceEqual([extra, "Ledger.Other"]), "alternate dependencies");
        Invalid(() => new GivePackage([source], entries: ["Ledger.Other"]), "private route");
        Invalid(() => new GivePackage([source], entries: [main, main]), "duplicate route");
        var write = new HostBinding(new("host.Ledger.Write", ["int"], "int", Effect.Ordered, "log"), "log");
        var read = new HostBinding(new("host.Ledger.Load", [], "int", Effect.Read));
        var package = EntryPackage.Read(only.Model.Write());
        Invalid(() => package.Link([main], [write]), "lost read permission");
        var route = package.Link([main], [write, read])[main];
        Check(!route.Entry.Plan.Steps.Any(s => s.Activity.Name == "Div"), "unused fault remained");
        foreach (bool guided in new[] { false, true })
        foreach (int n in new[] { 0, 1, 2, 3, 65_537 })
        {
            var log = new List<int>();
            var runner = new EntryRunner(route, (binding, args) =>
            {
                Check(binding.Contract.Name == "host.Ledger.Write", "forced unused read");
                log.Add((int)args.Single());
                return 0;
            });
            int value = (int)(guided ? runner.Run([n]) : runner.RunChecked([n]));
            Check(value == n && log.SequenceEqual([-1, .. Enumerable.Range(0, Math.Min(n, 3)), -2]),
                "unused loop result lost mandatory writes");
        }
        foreach (string invalid in new[] {
            "read int Fee(); bool Valid(int x){return Fee()>0;} record Price{int x; requires Valid;}",
            "read int Fee(); record Price{int x;operation int Get(){return Fee();}}",
            "read int Load(); int Helper(){return Load();} int Never(){return Recover(Helper(),0);}"
        })
        {
            var unit = new SourceText("namespace Ledger; " + invalid + " public int main(){return 1;}", "Unused.gv");
            try { _ = new GivePackage([unit], entries: [main]); throw new Exception("unchecked host: " + invalid); }
            catch (InvalidDataException e) when (e.Message.Contains("GV4003")) { }
        }
        var uncalled = new SourceText("""
            namespace Ledger;
            ordered log int Save(int x);
            int Helper(){return Save(3);}
            int Never(){return Helper();}
            public int main(){return 1;}
            """, "Unused.gv");
        var unused = new GivePackage([uncalled], entries: [main]).Model;
        Check(unused.Definitions.Length == 1 && unused.Analyze(main).Requirements.IsEmpty,
            "an unselected ordered helper granted or required a hook");
        var reader = new SourceText(uncalled.Text.Replace("ordered log int Save(int x)", "read int Load()")
            .Replace("Save(3)", "Load()"), "Unused.gv");
        var dormant = new GivePackage([reader], entries: [main]).Model;
        Check(dormant.Write().SequenceEqual(unused.Write()) && dormant.Analyze(main).Requirements.IsEmpty,
            "an unselected read helper escaped into a pure application");
        CompareLayouts();
        Split();
        Console.WriteLine("PASS incremental root selection, required permissions, ordered unused loops and original layout parity");
    }

    private static void Split()
    {
        // Cross several continuation cuts. A dormant producer on either
        // side can fail. The private step also references a carried cell.
        string chain = string.Concat(Enumerable.Range(0, 1000).Select(i =>
            $"var v{i} = {(i == 0 ? "n" : $"v{i - 1}")} + 1;\n"));
        var tree = SyntaxTree.ParseGiveText(new SourceText($$"""
            int main(int n) {
                var reciprocal = 100 / n;
                {{chain}}
                var sum = v999;
                for (var i = 0; i < 2; i++) { sum = sum + reciprocal; }
                return if(n == 0 || n == 2147483647){123}else{sum};
            }
            """, "Split.gv"));
        var result = DataCompiler.AnalyzeGive(tree);
        var data = result.Transform ?? throw new Exception(string.Join("\n", result.Diagnostics));
        var transform = TransformPlan.Read(data.Write());
        Check(transform.Write().SequenceEqual(data.Write()) &&
            transform.Package.Definitions is { Length: > 8 } definitions &&
            definitions.All(d => d.Plan.Steps.Length <= 256), "unbounded or unstable continuation");
        var linked = transform.Package.Link([transform.Name], [])[transform.Name];
        var runner = new EntryRunner(linked, (_, _) => throw new Exception("unexpected authority"));
        foreach (bool guided in new[] { false, true })
        {
            int Invoke(int n, CancellationToken token = default) =>
                (int)(guided ? runner.Run([n], token) : runner.RunChecked([n], token));
            foreach (var (n, expected) in new[] { (0, 123), (int.MaxValue, 123), (1, 1201), (-1, 799),
                (4, 1054), (int.MinValue, int.MinValue + 1000) })
                Check(Invoke(n) == expected, $"split body at {n}");
            try { Invoke(int.MaxValue - 1); throw new Exception("Lost overflow in continuation."); }
            catch (OverflowException) { }
            try { Invoke(1, new CancellationToken(true)); throw new Exception("Lost cancellation."); }
            catch (OperationCanceledException) { }
            Check(Invoke(-1) == 799, "invocation state leaked");
        }
        Console.WriteLine("PASS long pure continuations, shared lazy capture, dormant division and overflow, cancellation and reuse");
    }

    private static void CompareLayouts()
    {
        string[] cases =
        [
            "int main(int n){ var unused=1/n; return if(n==0){9}else{100/n}; }",
            "int main(int n){ var unused=1/n; var x=Recover(3/n, 7); return x + n; }",
            "serial int Work(int n){ var x=1/n; return n; } int main(int n){ var unused=1/n; var job=Work(n); return 8; }",
            "record Price{int amount; requires Valid;} bool Valid(int amount){return amount>=0;} " +
                "int main(int n){var unused=1/n; var x=Price(n);return if(n==0){2}else{x.amount};}",
            "int main(int n){var unused=1/n; var amount=0; var x=8/n; " +
                "for(var i=0;i<n;i++){if(i==3){break;} amount=amount+x;} return amount;}"
        ];
        foreach (string code in cases)
        {
            var tree = SyntaxTree.ParseGiveText(new SourceText(code, "Compare.gv"));
            ScalarPlan Plan(bool original)
            {
                var result = DataCompiler.BindGive(tree, GiveTextMode.Inline, original).Plan();
                return result.Scalar ?? throw new Exception(code + "\n" + string.Join("\n", result.Diagnostics));
            }
            var original = Plan(true);
            var compact = Plan(false);
            Check(compact.Body.Steps.Length < original.Body.Steps.Length, "unchanged dead slots " + code);
            foreach (int n in new[] { int.MinValue, -2, -1, 0, 1, 4, 100, int.MaxValue })
            {
                object Observe(ScalarPlan plan, bool guided)
                {
                    try { return guided ? ScalarRunner.Run(plan, n) : ScalarRunner.RunChecked(plan, n); }
                    catch (Exception error) when (ScalarRunner.Classify(error) is { } fault) { return fault; }
                }
                object expected = Observe(original, false);
                Check(Equals(expected, Observe(original, true)) && Equals(expected, Observe(compact, false)) &&
                    Equals(expected, Observe(compact, true)), $"value or failure changed at {n}: {code}");
            }
        }
    }
}
