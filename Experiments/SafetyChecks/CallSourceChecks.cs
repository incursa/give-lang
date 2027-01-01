// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class CallSourceChecks
{
    private const string Entry = "Api.Main";
    private static readonly SafetyRange All = new(int.MinValue, int.MaxValue);

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private static string Text(CallSourceSite site) => site.Source.Text.Substring(site.Span.Start, site.Span.Length);

    private static GivePackage Build(string code) => new([new("namespace Api; " + code, "Only.gv")]);

    private static ImmutableArray<CallSourceSite> Expect(GivePackage package, params string[] expected)
    {
        var prior = package.Model.Write();
        var source = GiveCallSafety.AnalyzeSource(package, Entry, [All]);
        var report = source.Report;
        Check(report.Verdict == SafetyVerdict.Witness, report.UnknownReason ?? "expected witness");
        var selected = ImmutableArray<CallSourceSite>.Empty;
        for (int i = 0; i < report.Cover.Length; i++)
        {
            var leaf = report.Cover[i];
            bool mapped = source.TryGetPath(package, i, out var path);
            Check(mapped == (leaf.Witness != null), "mapped a successful leaf");
            if (!mapped) continue;
            Check(path.Select(Text).SequenceEqual(expected), string.Join(" -> ", path.Select(Text)));
            var fault = report.Cases[leaf.RootCase].Fault!;
            Check(path[^1].Method == report.Cases[fault.Case].Method && path[^1].Slot == fault.Slot,
                "wrong producer");
            foreach (var site in path)
            {
                var (line, column) = site.Source.GetLinePosition(site.Span.Start);
                Check(site.Source.GetOffset(line, column) == site.Span.Start, "UTF-16 round trip");
            }
            selected = path;
        }
        Check(!source.TryGetPath(package, -1, out _) && !source.TryGetPath(package, report.Cover.Length, out _),
            "partition bounds");
        Check(package.Model.Write().SequenceEqual(prior), "mutated model");
        return selected;
    }

    private static void Unavailable(GivePackage package)
    {
        Check(GiveCallSafety.Analyze(package.Model, Entry, [All]).Verdict == SafetyVerdict.Witness,
            "expected real model witness");
        var result = GiveCallSafety.AnalyzeSource(package, Entry, [All]);
        Check(result.Report is { Verdict: SafetyVerdict.Unknown, Cases.IsEmpty: true, Cover.IsEmpty: true,
            UnknownReason: not null } && !result.TryGetPath(package, 0, out _), "untrusted source mapping");
    }

    private static void Templates()
    {
        var fixture = Path.Combine(AppContext.BaseDirectory, "../../../../../examples/collections/Page.gv");
        var page = new SourceText(File.ReadAllText(fixture), "Page.gv");
        var peer = new SourceText("// peer\nnamespace Api;import Give.Collections;public int Main(int n){return Read(n);}", "Api.gv");
        var helper = new SourceText("""
            namespace Api;
            private const int K=At<int>(Page<int>(0,1,2,3,4,5,6,7),0,8);
            private T Choose<T>(bool test,T x,T y){return if(test){x}else{y};}
            private int Read(int n){return Choose<int>(K==0,(-2147483647-1)/n,7);}
            """, "Give.Collections[0].gv");
        var second = new SourceText("""
            namespace Other;import Give.Collections;
            public int Lookup(int n){return At<int>(Page<int>(1,2,3,4,5,6,7,8),n,1/0);}
            """, "Other.gv");
        static GiveModule Seal(SourceText source)
        {
            byte[] bytes = GiveModule.Create("Give.Collections", [source]).Write();
            return GiveModule.Read(bytes, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)));
        }

        void Verify(GivePackage snapshot, SourceText current)
        {
            var path = Expect(snapshot, "Read(n)", "(-2147483647-1)/n");
            Check(ReferenceEquals(path[^1].Source, current) &&
                ReferenceEquals(snapshot.SourceTree(current.Path)?.SourceText, current), "synthetic source substitution");
            var result = GiveCallSafety.AnalyzeSource(snapshot, Entry, [All]);
            Check(result.Report.Cover.Where(c => c.Witness != null).Select(c => c.Witness!.Failure)
                .ToHashSet().SetEquals([ScalarFailure.DivisionByZero, ScalarFailure.Overflow]), "missing imported hazard");
            // The runtime Page representation is outside the checked evidence fragment.
            var other = GiveCallSafety.AnalyzeSource(snapshot, "Other.Lookup", [All]);
            Check(other.Report is { Verdict: SafetyVerdict.Unknown, Cover.IsEmpty: true, Cases.IsEmpty: true } &&
                !other.TryGetPath(snapshot, 0, out _), "generated Page body acquired source evidence");
            var runner = new EntryRunner(snapshot.Model.Link(["Other.Lookup"], [])["Other.Lookup"], (_, _) => throw new Exception());
            Check((int)runner.RunChecked([0]) == 1, "dormant fallback");
            try { runner.RunChecked([8]); throw new Exception("missing Page failure"); }
            catch (DivideByZeroException) { }
        }

        var first = new GivePackage([helper, peer, second, page]);
        Verify(first, helper);
        var report = GiveCallSafety.AnalyzeSource(first, Entry, [All]);
        int index = Enumerable.Range(0, report.Report.Cover.Length).First(i => report.Report.Cover[i].Witness != null);
        var reversed = new GivePackage([page, second, peer, helper], first);
        Verify(reversed, helper);
        Check(!report.TryGetPath(reversed, index, out _) && reversed.Rebound.IsEmpty, "reordered snapshot");
        // Move the helper ahead of its peer in the merged syntax. Its
        // label collides with the restored module's diagnostic path.
        var moved = new SourceText("// a🎯\r\n" + helper.Text, helper.Path);
        var pinned = new GivePackage([peer, moved, second], reversed, modules: [Seal(page)]);
        Check(pinned.VisibleFrom(peer.Path).Any(d => d.Source.Path == moved.Path && d.Source.Text == page.Text),
            "missing synthetic collision");
        Verify(pinned, moved);
        Check(!report.TryGetPath(pinned, index, out _) && first.Model.Write().SequenceEqual(pinned.Model.Write()),
            "source to sealed transition");
        var edit = new SourceText(page.Text.Replace("{ items.a }", "{ items.b }"), page.Path);
        var changed = new GivePackage([second, moved, peer, edit], pinned);
        Check(GiveCallSafety.AnalyzeSource(changed, Entry, [All]).Report.Verdict == SafetyVerdict.Proved &&
            !report.TryGetPath(changed, index, out _), "stale imported constant");
        Verify(new GivePackage([second, page, peer, helper], changed), helper);
        Verify(first, helper);
        Console.WriteLine("PASS shared Page, private template argument, source order, sealed path collision and changed demand");
    }

    internal static void Test()
    {
        Templates();
        var fixture = Path.Combine(AppContext.BaseDirectory, "../../../../TotalityCases/Division.gv");
        var division = new GivePackage([new(File.ReadAllText(fixture), fixture)]);
        var demand = GiveCallSafety.AnalyzeSource(division, "Division.Demand", [new(0, 1), All, All]);
        Check(demand.Report.Verdict == SafetyVerdict.Witness, "division example");
        for (int i = 0; i < demand.Report.Cover.Length; i++)
        {
            if (!demand.TryGetPath(division, i, out var steps)) continue;
            Check(steps.Select(Text).SequenceEqual(["Raw(x, y)", "x / y"]) &&
                demand.Report.Cover[i].Witness?.Inputs[0] == 1, "checked lazy producer");
        }

        var main = new SourceText("namespace Api; import Math; public int Main(int n){return Wrap(n);}", "Api.gv");
        var outer = new SourceText("namespace Math; public int Wrap(int n){return Inner(n);}", "Wrap.gv");
        var inner = new SourceText("// 🎯\r\nnamespace Math; private int Inner(int n){return 7 / n;}", "Inner.gv");
        var package = new GivePackage([inner, main, outer]);
        string[] expected = ["Wrap(n)", "Inner(n)", "7 / n"];
        var path = Expect(package, expected);
        Check(path.Select(s => s.Source).SequenceEqual([main, outer, inner]) &&
            path[^1].Span.Start == inner.Text.IndexOf("7 / n", StringComparison.Ordinal), "file identity");
        var prior = GiveCallSafety.AnalyzeSource(package, Entry, [All]);
        int failed = Enumerable.Range(0, prior.Report.Cover.Length).Single(i => prior.Report.Cover[i].Witness != null);
        var duplicate = new GivePackage([main, outer, inner], package);
        Check(!prior.TryGetPath(duplicate, failed, out _), "accepted a distinct build of identical text");
        var moved = new SourceText("/* 🐝 */\r\n" + inner.Text, "Moved.gv");
        var changed = new GivePackage([outer, moved, main], package);
        Check(ReferenceEquals(changed.Model.Analyze(Entry).Plan, package.Model.Analyze(Entry).Plan) &&
            ReferenceEquals(changed.Model.Analyze(Entry).Dependencies.Single(d => d.Name == "Math.Inner").Plan,
                package.Model.Analyze(Entry).Dependencies.Single(d => d.Name == "Math.Inner").Plan),
            "fixture must reuse the old executable");
        Check(!prior.TryGetPath(changed, failed, out _), "stale advice after file move");
        var current = Expect(changed, expected);
        Check(ReferenceEquals(current[^1].Source, moved) &&
            current[^1].Span.Start == moved.Text.IndexOf("7 / n", StringComparison.Ordinal), "stale executable spans");
        var edited = new GivePackage([main, outer, new(inner.Text.Replace("7 / n", "7 / 1"), inner.Path)], changed);
        Check(!prior.TryGetPath(edited, failed, out _) &&
            GiveCallSafety.AnalyzeSource(edited, Entry, [All]).Report.Verdict == SafetyVerdict.Proved,
            "stale dependency");
        var restored = EntryPackage.Read(package.Model.Write());
        Check(GiveCallSafety.Analyze(restored, Entry, [All]).Verdict == SafetyVerdict.Witness &&
            typeof(GiveCallSafety).GetMethods().Where(m => m.Name == "AnalyzeSource").All(m =>
                m.GetParameters()[0].ParameterType == typeof(GivePackage)) &&
            typeof(CallSourceReport).GetConstructors().Length == 0, "unbound package source authority");

        Expect(Build("int F(int n) requires (n != 0){return 2/n;} public int Main(int x){return F(x);}"),
            "F(x)", "n != 0");
        Expect(Build("public int Main(int x){return Require(x!=0,2/x);}"), "Require(x!=0,2/x)");
        Expect(Build("public int Main(int x){return x+1;}"), "x+1");
        Expect(Build("public int Main(int x){return -x;}"), "-x");
        Expect(Build("public int Main(int x){return x-1;}"), "x-1");
        Expect(Build("int Divide(int x){return 1/x;} int Consumer(int v,int n){return if(n==0){v}else{7};}" +
            "public int Main(int x){return Consumer(Divide(x),x);}"), "Divide(x)", "1/x");
        var both = Build("public int Main(int x){return (-2147483647-1)/x;}");
        var hazards = GiveCallSafety.AnalyzeSource(both, Entry, [All]);
        var kinds = new HashSet<ScalarFailure>();
        for (int i = 0; i < hazards.Report.Cover.Length; i++)
        {
            if (hazards.Report.Cover[i].Witness is not { } witness) continue;
            Check(hazards.TryGetPath(both, i, out var sites) && Text(sites.Single()) == "(-2147483647-1)/x",
                "distinct witnesses at one expression");
            kinds.Add(witness.Failure);
        }
        Check(kinds.SetEquals([ScalarFailure.DivisionByZero, ScalarFailure.Overflow]), "lost hazard");
        var twins = Build("int D(int n){return 1/n;} public int Main(int x){return D(x)+D(x);}");
        var first = Expect(twins, "D(x)", "1/n")[0];
        Check(first.Span.Start == first.Source.Text.IndexOf("D(x)", StringComparison.Ordinal), "same-kind sibling");
        Expect(Build("public serial int Main(int x){var a=if(x==0){1/0}else{1};return 5/x;}"), "1/0");
        var dormant = Build("int D(int n){return 1/n;} public int Main(int x){return if(x==0){2}else{D(x)};}");
        Check(GiveCallSafety.AnalyzeSource(dormant, Entry, [All]).Report.Verdict == SafetyVerdict.Proved, "dormant");
        Unavailable(new([main, outer, new(inner.Text, outer.Path)]));
        Unavailable(new([main, outer, new(inner.Text)]));
        var library = GiveModule.Create("Math", [outer, inner]);
        Unavailable(new([main], modules: [library]));
        Unavailable(new([new(main.Text, inner.Path)], modules: [library]));
        Unavailable(Build("public int Main(int x){var f=(int n)=>7/n;return f(x);}"));
        string chain = string.Concat(Enumerable.Range(1, 150).Select(i => $"var a{i}=a{i-1}+1;"));
        Unavailable(Build("int First(int x,int y){return x;} public int Main(int x){var a0=x;" +
            chain + "return First(1/x,a150);}"));
        var longPath = new GivePackage([main, outer, new(inner.Text, new string('n', 2048))]);
        Check(GiveCallSafety.Analyze(longPath.Model, Entry, [All], 1000).Verdict == SafetyVerdict.Witness &&
            GiveCallSafety.AnalyzeSource(longPath, Entry, [All], 1000).Report is
                { Verdict: SafetyVerdict.Unknown, Cover.IsEmpty: true, Cases.IsEmpty: true }, "partial mapping");
        Parallel.For(0, 32, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
        {
            var same = new GivePackage([inner, main, outer], i % 2 == 0 ? package : null);
            Check(Expect(same, expected).SequenceEqual(path) && Expect(package, expected).SequenceEqual(path) &&
                !prior.TryGetPath(same, failed, out _), "concurrent identical builds");
            var file = new SourceText(new string(' ', i) + inner.Text, inner.Path);
            var build = new GivePackage([outer, main, file], package);
            var site = Expect(build, expected)[^1];
            Check(ReferenceEquals(site.Source, i == 0 ? inner : file) && site.Span.Start == path[^1].Span.Start + i &&
                !prior.TryGetPath(build, failed, out _), "cross-snapshot leakage");
            Check(prior.TryGetPath(package, failed, out var original) && original.SequenceEqual(path), "lost old snapshot");
        });
        Console.WriteLine("PASS checked source paths, moved and reused plans, UTF-16, pinned and synthetic exclusions, 32 concurrent edits");
    }
}
