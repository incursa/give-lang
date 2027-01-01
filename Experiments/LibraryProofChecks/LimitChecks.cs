// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

public static class LimitChecks
{
    public static int Run()
    {
        int checks = 0;
        void Check(bool ok, string context)
        {
            if (!ok) throw new Exception(context);
            checks++;
        }

        // An allowed equation can be larger than the read it replaces. Use
        // enough bounded arithmetic to distinguish raw and compacted sizes.
        var predicates = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "predicates", "Predicates.gv"));
        string offset = string.Concat(Enumerable.Repeat("+1", 10));
        var law = new GiveTheorems([new SourceText(predicates, "Predicates.gv"), new SourceText($$"""
            namespace Limit.Laws;
            import Give.Predicates;
            public theorem Rate(int[] a, int k) proves a[k] == k{{offset}} {
                requires ForAll<int>(a, (int i) => a[i] == i{{offset}});
                requires InBounds<int>(a, k);
                rewrite forward;
            }
            """, "Laws.gv")]).Model;

        static EntryPackage Build(int additions, bool spare, bool trap)
        {
            string body = string.Concat(Enumerable.Repeat("r=r+1;", additions));
            string fallback = trap ? "if(n<0){1/0}else{2147483647+n}" : "0";
            var source = new SourceText($$"""
                namespace Limit;
                private const int[] Data=Append(Append(int[](),10),11);
                public int Main(int n{{(spare ? ", int spare" : "")}}) {
                    var r=if(n>=0 && n<2){Data[n]}else{ {{fallback}} };
                    {{body}}
                    return r;
                }
                """, "Limit.gv");
            return new GivePackage([source]).Model;
        }

        static int Size(EntryPackage model) => model.Definitions.Sum(d => d.Plan.Steps.Length);
        void Verify(int additions, bool spare = false, bool trap = false, int? expected = null)
        {
            string label = $"additions={additions}, spare={spare}, trap={trap}";
            var original = EntryPackage.Read(Build(additions, spare, trap).Write());
            var baseline = GiveSpecialization.Apply(original);
            var wire = GiveSpecialization.Apply(original, law).Write();
            var candidate = EntryPackage.Read(wire);
            Check(wire.SequenceEqual(GiveSpecialization.Apply(candidate, law).Write()), "Repeated rewrite " + label);
            if (expected != null)
            {
                Check(Size(candidate) == expected && !candidate.UsesColumns, "Compact candidate " + label);
            }
            if (!trap && additions is 113 or 120)
            {
                Check(Size(baseline) == 16 + 2 * additions && baseline.UsesColumns, "Original read " + label);
                Check(!candidate.UsesColumns && Size(candidate) == 31 + 2 * additions, "Wide rewrite " + label);
            }
            if (additions >= 122) Check(original.Definitions.Length > 1, "Expected a continuation " + label);
            foreach (var version in new[] { original, EntryPackage.Read(baseline.Write()), candidate })
            {
                var runner = new EntryRunner(version.Link(["Limit.Main"], [])["Limit.Main"],
                    (_, _) => throw new Exception("Unexpected provider"));
                foreach (int n in new[] { int.MinValue, -1, 0, 1, 2, int.MaxValue })
                {
                    object want = n is 0 or 1 ? additions + 10 + n :
                        !trap ? additions : n < 0 ? ScalarFailure.DivisionByZero : ScalarFailure.Overflow;
                    foreach (bool prepared in new[] { false, true })
                    {
                        object[] args = spare ? [n, 0] : [n];
                        object got;
                        try { got = prepared ? runner.Run(args) : runner.RunChecked(args); }
                        catch (Exception e) when (ScalarRunner.Classify(e) is { } failure) { got = failure; }
                        Check(want.Equals(got), $"{label}, {n}, prepared={prepared}, expected {want}, got {got}");
                    }
                }
            }
        }

        Verify(112, expected: 255);
        Verify(112, spare: true, expected: Plan.MaxActivities);
        Verify(113);
        Verify(120);
        // Shift the natural split across both arms of the short-circuit
        // condition and the result, including a second continuation.
        foreach (int n in new[] { 121, 122, 123, 124, 125, 126, 127, 248, 251, 252 })
        {
            Verify(n);
            Verify(n, trap: true);
        }
        // Account for the entire package, including exports and escaping.
        // Three unrelated text entries leave the ordinary model just enough
        // space. Every individual body remains well below the activity limit.
        var small = GiveSpecialization.Apply(Build(0, false, false));
        EntryPackage Padded(int padding)
        {
            var definitions = small.Definitions.ToBuilder();
            for (int i = 0; i < 3; i++)
            {
                int zeros = Math.Min(padding / 6, TextConstants.MaxBodyBytes);
                padding -= zeros * 6;
                var text = new string('\0', zeros);
                if (i == 2) text += new string('x', padding);
                var literal = new Activity(1, Form.Constant, "Text", "text", [], [], []) { Text = text };
                definitions.Add(new NamedPlan($"Limit.Label{i}", Plan.Create([literal], 1)));
            }
            return new EntryPackage(definitions.ToImmutable(), [.. small.Exports, "Limit.Label0", "Limit.Label1", "Limit.Label2"]);
        }

        const int budget = 16 << 20;
        int space = budget - Padded(0).Write().Length;
        var exact = Padded(space);
        Check(exact.TryWrite(out var originalWire, budget) && originalWire.Length == budget, "exact host budget");
        var reloaded = EntryPackage.Read(originalWire!, budget);
        int growth = GiveSpecialization.Apply(small, law).Write().Length - small.Write().Length;
        Check(growth > 0, "This proof must exercise growth");
        var expanded = GiveSpecialization.Apply(reloaded, law);
        Check(!expanded.UsesColumns && expanded.Write().Length == budget + growth, "rewrite above former limit");
        Check(!expanded.TryWrite(out var rejected, budget) && rejected == null, "host rejected larger rewrite");
        var larger = Padded(space + 1);
        var bytes = larger.Write();
        Check(bytes.Length == budget + 1 && EntryPackage.Read(bytes).Write().SequenceEqual(bytes),
            "one byte above former limit");
        try
        {
            EntryPackage.Read(bytes, budget);
            throw new Exception("Ignored explicit reader budget");
        }
        catch (InvalidDataException e) when (e.Message.Contains("16777217 bytes", StringComparison.Ordinal))
        {
            checks++;
        }
        var fit = GiveSpecialization.Apply(Padded(space - growth), law);
        Check(!fit.UsesColumns && fit.TryWrite(out var full, budget) && full.Length == budget,
            "A whole-package rewrite fitting exactly should still apply");
        return checks;
    }
}
