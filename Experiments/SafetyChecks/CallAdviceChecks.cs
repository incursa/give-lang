// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using Monad.Compiler;
using Monad.MapExecution;

internal static class CallAdviceChecks
{
    private static readonly SafetyRange All = new(int.MinValue, int.MaxValue);
    private static readonly SafetyRange Bit = new(0, 1);

    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    private static GivePackage Build(string text, GivePackage? prior = null) =>
        new([new("namespace Advice;" + text, "Advice.gv")], prior);

    private static void Unknown(GivePackage package, string entry, int budget = 50000)
    {
        var report = GiveCallSafety.AdviseSource(package, entry, budget);
        Check(report is { Verdict: SafetyVerdict.Unknown, UnknownReason: not null } && report.Budget == budget &&
            !report.TryGetAdvice(package, out var value) && value == null, "partial advice " + entry);
    }

    private static BigInteger Volume(ImmutableArray<SafetyRange> box) =>
        box.Aggregate(BigInteger.One, (n, r) => n * ((long)r.High - r.Low + 1));

    private static CallAdvice Verify(GivePackage package, string entry, params SafetyRange[] domain)
    {
        byte[] before = package.Model.Write();
        var report = GiveCallSafety.AdviseSource(package, entry);
        if (!report.TryGetAdvice(package, out var advice)) throw new Exception(entry + " " + report.UnknownReason);
        var actual = advice.Actual;
        Check(actual.Entry == entry && actual.Domain.SequenceEqual(domain) && actual.Verdict == report.Verdict &&
            advice.InputTypes.SequenceEqual(package.Model.Analyze(entry).Inputs) && report.UnknownReason == null,
            "changed public domain");
        var success = new List<int>();
        BigInteger volume = 0;
        var runner = new EntryRunner(package.Model.Link([entry], [])[entry], (_, _) => throw new Exception("provider"));
        for (int i = 0; i < actual.Cover.Length; i++)
        {
            var leaf = actual.Cover[i];
            volume += Volume(leaf.Box);
            Check(domain.Length == leaf.Box.Length && leaf.Box.Zip(domain).All(t => t.Second.Low <= t.First.Low &&
                t.First.Low <= t.First.High && t.First.High <= t.Second.High), "out of domain");
            Check(actual.Cover.Take(i).All(other => other.Box.Zip(leaf.Box).Any(t =>
                t.First.Low > t.Second.High || t.Second.Low > t.First.High)), "overlap");
            var frame = actual.Cases[leaf.RootCase];
            if (leaf.Witness is not { } witness)
            {
                Check(frame.Result != null && frame.Fault == null, "unproved candidate");
                success.Add(i);
                continue;
            }
            var site = advice.Suggestions.Single(s => s.Partition == i);
            var args = witness.Inputs.Select((x, j) => advice.InputTypes[j] == "bool" ? (object)(x != 0) : x).ToArray();
            var replay = runner.CheckFailure(args, new(new(500000, 0, 0)));
            Check(replay?.Failure == witness.Failure && witness.Inputs.SequenceEqual(leaf.Box.Select(b => b.Low)) &&
                replay.Path.SequenceEqual(site.Path.Select(p => new EntryFaultSite(p.Method, p.Slot))) &&
                frame.Fault is { } fault && actual.Cases[fault.Case].Checks.Contains(site.Operation) &&
                site.Operation.Failure == witness.Failure && site.Operation.Slot == site.Path[^1].Slot, "unverified advice");
            foreach (var decision in site.Context)
            {
                int owner = leaf.RootCase;
                foreach (var edge in decision.Occurrence)
                {
                    Check(actual.Cases[owner].Calls.Contains(edge), "broken occurrence");
                    owner = edge.Case;
                }
                Check(owner == decision.Case && decision.Check.Outcome != null &&
                    actual.Cases[owner].Checks.Contains(decision.Check), "detached context");
            }
        }
        Check(volume == Volume(actual.Domain) && success.Count + advice.Suggestions.Length == actual.Cover.Length,
            "incomplete cover");
        Check(report.Verdict == (advice.Suggestions.IsEmpty ? SafetyVerdict.Proved : SafetyVerdict.Witness),
            "candidate changed verdict");
        Check(success.Count > 0 && !advice.Suggestions.IsEmpty
            ? advice.Candidate is { RequiresExplicitOptIn: true } candidate && candidate.SuccessfulPartitions.SequenceEqual(success)
            : advice.Candidate == null, "candidate did not match successful union");
        Check(before.SequenceEqual(package.Model.Write()), "advice changed executable");
        return advice;
    }

    private static void Permutations()
    {
        string[] formals = ["bool used", "int x", "int y"];
        int samples = 0;
        foreach (var order in new int[][] { [0,1,2], [0,2,1], [1,0,2], [1,2,0], [2,0,1], [2,1,0] })
        {
            string inputs = string.Join(',', order.Select(i => formals[i]));
            var package = Build("private int Choose(bool active,int risky){return if(active){risky}else{7};}" +
                "private int Raw(int left,int right){return left/right;}" +
                $"public int Run({inputs}){{return Choose(used,Raw(x,y));}}");
            var advice = Verify(package, "Advice.Run", [.. order.Select(i => i == 0 ? Bit : All)]);
            var cover = advice.Actual.Cover;
            Check(advice.Suggestions.Select(s => s.Obligation).ToHashSet().SetEquals(
                [CallObligation.NonzeroDivisor, CallObligation.AvoidSignedDivisionOverflow]), "division hazards");
            foreach (var suggestion in advice.Suggestions)
            {
                Check(suggestion.Path.Select(s => s.Method).SequenceEqual(["Advice.Run", "Advice.Raw"]) &&
                    suggestion.Context.Any(d => advice.Actual.Cases[d.Case].Method == "Advice.Choose" &&
                        d.Check is { Operation: "Select", Outcome: true }), "lazy consumer or producer missing");
                Check(suggestion.Obligation == CallObligation.NonzeroDivisor
                    ? suggestion.Operation.Right == new SafetyRange(0,0)
                    : suggestion.Operation.Right == new SafetyRange(-1,-1) &&
                        suggestion.Operation.Left == new SafetyRange(int.MinValue,int.MinValue), "wrong condition");
            }
            // The safe union is not a product of independent ranges. Exactly
            // 2^32 active zero-divisor pairs and one active overflow pair fail.
            var indices = advice.Candidate!.SuccessfulPartitions;
            var total = indices.Aggregate(BigInteger.Zero, (sum, i) => sum + Volume(cover[i].Box));
            Check(total == (BigInteger.One << 65) - (BigInteger.One << 32) - 1, "lost correlation");
            foreach (int use in new[] { 0, 1 })
            foreach (int x in new[] { int.MinValue, int.MinValue + 1, -1, 0, 1, int.MaxValue })
            foreach (int y in new[] { int.MinValue, -2, -1, 0, 1, int.MaxValue })
            {
                int[] point = [use, x, y];
                bool candidate = indices.Any(i => cover[i].Box.Zip(order).All(t =>
                    t.First.Low <= point[t.Second] && point[t.Second] <= t.First.High));
                Check(candidate == (use == 0 || y != 0 && !(x == int.MinValue && y == -1)), "permuted unsafe box");
                samples++;
            }
        }
        Console.WriteLine($"PASS six advice permutations, {samples} points, full correlated safe volume and lazy context");
    }

    internal static void Test()
    {
        Permutations();
        const string code = """
            private int Positive(int x) requires (x>0){return x;}
            public int Forward(int x){return 1/Positive(x);}
            public int Guard(int x){return if(x>0){Forward(x)}else{0};}
            public int Reject(int x){return Positive(x)/Positive(x);}
            public int Post(int x) ensures (result>0){return x;}
            public int Explicit(int x){return Require(x!=0,1/x);}
            public int Gate(int x) requires (x!=0){return 1/x;}
            public int AddOne(int x){return x+1;}
            public int Negate(int x){return -x;}
            public int Both(int x){return 1/x+Positive(x);}
            public serial int Ordered(int x){var a=if(x==0){1/0}else{1};return 1/x;}
            public int Never(){return 1/0;}
            public int Square(int x){return x*x;}
            public long Wide(long x){return x;}
            """;
        var app = Build(code);
        var forwarded = Verify(app, "Advice.Forward", All);
        Check(forwarded.Suggestions.Length > 0 && forwarded.Suggestions.All(s =>
            s.Path[^1].Method == "Advice.Positive" && s.Obligation == CallObligation.CalleeRequirement &&
            s.RejectedCall?.Method == "Advice.Forward" && s.Operation.Failure == ScalarFailure.Contract &&
            forwarded.Actual.Cases[forwarded.Actual.Cover[s.Partition].RootCase].Checks.All(c => c.Operation != "Div")),
            "promoted private gate");
        Check(Verify(app, "Advice.Guard", All).Actual.Verdict == SafetyVerdict.Proved, "guarded obligation");
        Check(Verify(app, "Advice.Gate", All).Suggestions.Single() is
            { Obligation: CallObligation.EntryRequirement, RejectedCall: null }, "assumed public gate");
        var post = Verify(app, "Advice.Post", All);
        Check(!post.Suggestions.IsEmpty && post.Suggestions.All(s => s is
            { Obligation: CallObligation.Postcondition, RejectedCall: null }), "misattributed postcondition");
        Check(Verify(app, "Advice.Explicit", All).Suggestions.Single() is
            { Obligation: CallObligation.ExplicitRequire, RejectedCall: null }, "misattributed explicit gate");
        var reject = Verify(app, "Advice.Reject", All);
        var rejected = reject.Suggestions.Single(s => reject.Actual.Cover[s.Partition].Witness!.Inputs is [0]);
        Check(rejected.RejectedCall is { } owner && owner.Span.Start ==
            owner.Source.Text.IndexOf("Positive(x)/", StringComparison.Ordinal), "wrong rejected occurrence");
        Check(Verify(app, "Advice.AddOne", All).Suggestions.Single().Obligation == CallObligation.SumFitsInt32 &&
            Verify(app, "Advice.Negate", All).Suggestions.Single().Obligation == CallObligation.DifferenceFitsInt32,
            "overflow obligations");
        var both = Verify(app, "Advice.Both", All);
        Check(both.Suggestions.Single(s => both.Actual.Cover[s.Partition].Witness!.Inputs is [0]).Obligation ==
            CallObligation.NonzeroDivisor, "secondary strict failure");
        var ordered = Verify(app, "Advice.Ordered", All).Suggestions.Single().Path.Single();
        Check(ordered.Source.Text.Substring(ordered.Span.Start, ordered.Span.Length) == "1/0", "failed predecessor");
        Check(Verify(app, "Advice.Never").Actual.Verdict == SafetyVerdict.Witness, "nullary failure");
        Unknown(app, "Advice.Positive");
        Unknown(app, "Advice.Square");
        Unknown(app, "Advice.Wide");
        Unknown(Build("read int Read();public int Run(int x){return if(x==0){1/x}else{Read()};}"), "Advice.Run");
        Unknown(Build("public int Run(int x){var f=(int n)=>1/n;return f(x);}"), "Advice.Run");
        var report = GiveCallSafety.AdviseSource(app, "Advice.Forward");
        var identical = Build(code, app);
        var edited = Build(code.Replace("x>0){return x;", "x!=0){return x;"), identical);
        Check(!report.TryGetAdvice(identical, out _) && !report.TryGetAdvice(edited, out _) &&
            report.TryGetAdvice(app, out _) && Verify(edited, "Advice.Forward", All).Suggestions.Length == 1 &&
            forwarded.Suggestions.Length > 1, "stale dependency");
        var client = new SourceText("namespace Api;import Lib;public int Run(int n){return Wrap(n);}", "Api.gv");
        var library = new SourceText("""
            namespace Lib;
            public int Wrap(int x){return Check(x);}
            private int Check(int x) requires (x!=0){return 1/x;}
            """, "Lib.gv");
        var first = new GivePackage([client, library]);
        var moved = new SourceText("// 🎯\r\n" + library.Text, "Moved.gv");
        var next = new GivePackage([moved, client], first);
        Check(!GiveCallSafety.AdviseSource(first, "Api.Run").TryGetAdvice(next, out _), "stale moved gate");
        var gate = Verify(next, "Api.Run", All).Suggestions.Single();
        Check(gate.Path.Select(s => s.Method).SequenceEqual(["Api.Run", "Lib.Wrap", "Lib.Check"]) &&
            gate.RejectedCall is { Method: "Lib.Wrap" } call && ReferenceEquals(call.Source, moved) &&
            call.Span.Start == moved.Text.IndexOf("Check(x)", StringComparison.Ordinal), "nested gate owner");
        Limits(app);
        Console.WriteLine("PASS actual vs candidate, gates, ordered failures, edits, unsupported inputs and advice budgets");
    }

    private static void Limits(GivePackage app)
    {
        static GivePackage Many(int n) => Build("public int Run(" +
            string.Join(',', Enumerable.Range(0,n).Select(i => $"int x{i}")) + "){return 1/x15;}");
        var wide = Verify(Many(16), "Advice.Run", [.. Enumerable.Repeat(All, 16)]);
        Check(wide.Suggestions.Single().Operation.Right == new SafetyRange(0,0) &&
            wide.Actual.Cover.All(p => p.Box.Take(15).All(r => r == All)), "unused input narrowed");
        Unknown(Many(17), "Advice.Run");

        static GivePackage Diamond(int levels) => Build("private int F0(bool b){return if(b){1}else{0};}" +
            string.Concat(Enumerable.Range(1, levels).Select(i =>
                $"private int F{i}(bool b){{return F{i-1}(b)+F{i-1}(b);}}")) +
            $"public int Good(bool b){{return F{levels}(b);}} public int Bad(bool b){{return F{levels}(b)/0;}}");
        var dag = Diamond(18);
        var good = GiveCallSafety.AdviseSource(dag, "Advice.Good", 2000);
        Check(good.TryGetAdvice(dag, out var shared) && shared.Actual.Cases.Length == 40 &&
            shared.Actual.Verdict == SafetyVerdict.Proved, "expanded shared cases");
        Unknown(dag, "Advice.Bad", 500000);
        var small = Verify(Diamond(6), "Advice.Bad", Bit);
        foreach (var suggestion in small.Suggestions)
        {
            var uses = suggestion.Context.Where(c => small.Actual.Cases[c.Case].Method == "Advice.F0" &&
                c.Check.Operation == "Select").ToArray();
            Check(uses.Select(d => d.Case).Distinct().Count() == 1 && uses.Length == 64 &&
                uses.Select(d => string.Join(',', d.Occurrence.Select(e => e.Slot))).Distinct().Count() == 64,
                "lost shared occurrence");
        }

        const string entry = "Advice.Forward";
        Unknown(app, entry, -1);
        Unknown(app, entry, 500001);
        int low = 0, high = 50000;
        while (high - low > 1)
        {
            int mid = (high + low) / 2;
            if (GiveCallSafety.AdviseSource(app, entry, mid).Verdict == SafetyVerdict.Unknown) low = mid;
            else high = mid;
        }
        Check(GiveCallSafety.AnalyzeSource(app, entry, [All], low).Report.Verdict == SafetyVerdict.Witness,
            "expected late exhaustion after source mapping");
        Unknown(app, entry, low);
        Check(GiveCallSafety.AdviseSource(app, entry, high).TryGetAdvice(app, out var complete) &&
            complete.Suggestions.Length == 2, "truncated advice");
        var runner = new EntryRunner(app.Model.Link([entry], [])[entry], (_, _) => throw new Exception("provider"));
        Check((int)runner.RunChecked([1]) == 1 &&
            runner.CheckFailure([0], new(new(50000, 0, 0)))?.Failure == ScalarFailure.Contract, "runtime quota leaked");
    }
}
