// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using Monad.Compiler;
using Monad.MapExecution;

int reports = 0, points = 0, unknowns = 0;
SafetyRange all = new(int.MinValue, int.MaxValue);
SafetyRange bit = new(0, 1);
const string pair = "record Q{int x; int y;} ";
const string raw = pair + "int main(Q q){return q.x / q.y;}";
const string exact = "y!=0 && (x!=(-2147483647-1) || y!=-1)";
const string helper = "int Safe(int x,int y) requires (" + exact + "){return x / y;}";
const string demand = """
    record Q{int x; int y; bool used;}
    int Raw(int a,int b){return a / b;}
    int Choose(bool used,int risky){return if(used){risky}else{7};}
    int main(Q q){return Choose(q.used, Raw(q.x,q.y));}
    """;

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}

static GiveAnalysis Compile(string source)
{
    var main = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new(source, "Safety.gv")));
    if (main.Scalar == null) throw new Exception(source + " " + string.Join(" ", main.Diagnostics));
    return main;
}

static string At(string source, TextSpan span) => source.Substring(span.Start, span.Length);

static BigInteger Volume(ImmutableArray<SafetyRange> box) =>
    box.Aggregate(BigInteger.One, (volume, range) => volume * ((long)range.High - range.Low + 1));

static bool Contains(SafetyRange range, int x) => range.Low <= x && x <= range.High;

DivisionReport Analyze(string source, params SafetyRange[] ranges)
{
    var main = Compile(source);
    var plan = main.Scalar!;
    var original = plan.Write();
    var report = GiveSafety.Divisions(main, [.. ranges]);
    Check(report.UnknownReason == null && !report.Sites.IsEmpty, source + " " + report.UnknownReason);
    Check(report.Domain.SequenceEqual(ranges) && original == plan.Write(), "changed domain or plan");
    BigInteger total = 0;
    for (int i = 0; i < report.Cover.Length; i++)
    {
        var leaf = report.Cover[i];
        Check(leaf.Box.Length == ranges.Length, "arity");
        for (int j = 0; j < ranges.Length; j++)
            Check(leaf.Box[j].Low <= leaf.Box[j].High && Contains(ranges[j], leaf.Box[j].Low) &&
                Contains(ranges[j], leaf.Box[j].High), "containment");
        for (int j = 0; j < i; j++)
            Check(leaf.Box.Zip(report.Cover[j].Box).Any(p =>
                p.First.High < p.Second.Low || p.Second.High < p.First.Low), "overlap");
        total += Volume(leaf.Box);
        if (leaf.FirstFailure is { } failure)
        {
            Check(failure.Partition == i && failure.Inputs.SequenceEqual(leaf.Box.Select(x => x.Low)), "witness box");
            Compare([.. failure.Inputs]);
        }
        foreach (var visit in leaf.Visits)
        {
            Check(visit.GuardCount <= leaf.Guards.Length, "guard prefix");
            if (leaf.FirstFailure?.Slot == visit.Slot) continue;
            Check(!Contains(visit.Divisor, 0) &&
                !(Contains(visit.Dividend, int.MinValue) && Contains(visit.Divisor, -1)), "missing discharge");
        }
    }
    Check(total == Volume(report.Domain), "incomplete domain");
    foreach (var site in report.Sites)
    {
        Check(At(source, site.Span).Contains('/'), "source expression");
        Check(site.Demanded == report.Cover.Any(p => p.Visits.Any(v => v.Slot == site.Slot)), "demand");
        foreach (var condition in new[] { site.Zero, site.Overflow })
        {
            var first = report.Cover.Select(p => p.FirstFailure)
                .FirstOrDefault(f => f?.Slot == site.Slot && f.Failure == condition.Hazard);
            Check(condition.Witness == first && condition.Verdict == (first == null ?
                SafetyVerdict.Proved : SafetyVerdict.Witness), "hazard evidence");
        }
    }
    Sample(0, new int[ranges.Length]);
    reports++;
    return report;

    void Sample(int axis, int[] input)
    {
        if (axis == ranges.Length) { Compare(input); return; }
        foreach (var n in new[] { int.MinValue, -3, -2, -1, 0, 1, 2, 3, int.MaxValue })
            if (Contains(ranges[axis], n)) { input[axis] = n; Sample(axis + 1, input); }
    }

    void Compare(int[] input)
    {
        var leaf = report.Cover.Single(p => p.Box.Zip(input).All(pair => Contains(pair.First, pair.Second)));
        object? value = plan.InputLayout is { } layout
            ? new PublishedRecord(layout.Name, layout.Fields.ToDictionary(f => f.Name, f =>
                f.Type == "bool" ? (object)(input[f.Offset] == 1) : input[f.Offset]))
            : input.Length == 0 ? null : plan.Input == "bool" ? input[0] != 0 : input[0];
        ScalarFailure? error = null;
        try { ScalarRunner.RunChecked(plan, value); }
        catch (Exception e) when (ScalarRunner.Classify(e) is { } kind) { error = kind; }
        var trace = ScalarRunner.TraceChecked(plan, value);
        var guided = ScalarRunner.Trace(plan, value);
        Check(trace.Events.All(e => !e.Proven) && guided.Failure == error && !guided.Truncated &&
            guided.Events.Select(e => (e.Slot, e.Phase, e.Value)).SequenceEqual(
                trace.Events.Select(e => (e.Slot, e.Phase, e.Value))), "guided path disagreement " + source);
        var origin = trace.Events.FirstOrDefault(e => e.Phase == "fault")?.Slot;
        Check(!trace.Truncated && trace.Failure == error && error == leaf.FirstFailure?.Failure &&
            origin == leaf.FirstFailure?.Slot, "checked first failure " + source);
        Check(trace.Events.Where(e => e.Operation == "Div" && (e.Phase == "value" || e.Slot == origin))
            .Select(e => e.Slot).SequenceEqual(leaf.Visits.Select(v => v.Slot)), "demand mismatch " + source);
        var values = trace.Events.Where(e => e.Phase == "value").ToDictionary(e => e.Slot, e => e.Value);
        foreach (var guard in leaf.Guards)
            Check((values[guard.Test] is not ("false" or "0")) == guard.Outcome, "wrong path fact " + source);
        foreach (var visit in leaf.Visits)
        {
            var site = report.Sites.Single(s => s.Slot == visit.Slot);
            Check(Contains(visit.Dividend, int.Parse(values[site.DividendSlot])) &&
                Contains(visit.Divisor, int.Parse(values[site.DivisorSlot])), "operand enclosure " + source);
        }
        points++;
    }
}

void Unknown(GiveAnalysis main, ImmutableArray<SafetyRange> domain, string reason, int budget = 50000)
{
    var result = GiveSafety.Divisions(main, domain, budget);
    Check(result.UnknownReason?.Contains(reason, StringComparison.OrdinalIgnoreCase) == true &&
        result.Cover.IsEmpty && result.Sites.IsEmpty, "missing unknown " + reason + " " + result.UnknownReason);
    unknowns++;
}

var proven = Compile("int main(){return (3+4)/0;}").Scalar!;
Check(ScalarRunner.Trace(proven).Events.Any(e => e.Proven) &&
    ScalarRunner.TraceChecked(proven).Events.All(e => !e.Proven), "independent checked trace");
var both = Analyze(raw, all, all).Sites.Single();
Check(At(raw, both.Span) == "q.x / q.y" && both.Zero.Witness?.Inputs is [_, 0] &&
    both.Overflow.Witness?.Inputs is [int.MinValue, -1] && both.Zero.Hazard == ScalarFailure.DivisionByZero &&
    both.Overflow.Hazard == ScalarFailure.Overflow && both.Zero.Suggestion != both.Overflow.Suggestion, "both hazards");
Check(Analyze(raw, all, new(1, int.MaxValue)).Sites.Single().Zero.Verdict == SafetyVerdict.Proved, "positive");
Check(Analyze(raw, all, new(-1, -1)).Sites.Single().Overflow.Witness != null, "negative one");
var almost = Analyze(pair + "int main(Q q){return if(q.y==0){0}else{q.x/q.y};}", all, all);
Check(almost.Sites.Single() is { Zero.Witness: null, Overflow.Witness: not null }, "nonzero insufficient");
var called = Analyze(pair + helper + "int main(Q q){return Safe(q.x,q.y);}", all, all);
Check(called.Sites.Single() is { Demanded: true, Zero.Witness: null, Overflow.Witness: null } &&
    called.Cover.Any(p => p.FirstFailure?.Failure == ScalarFailure.Contract && p.Visits.IsEmpty &&
        p.Guards[^1] is { Operation: "Require", Outcome: false }), "call requirement retained");
var guarded = Analyze(pair + helper + "int main(Q q){var x=q.x;var y=q.y;return if(" + exact +
    "){Safe(x,y)}else{0};}", all, all);
Check(guarded.Cover.All(p => p.FirstFailure == null) && guarded.Cover.Any(p => !p.Visits.IsEmpty &&
    p.Guards.Take(p.Visits[0].GuardCount).Any(g => g is { Operation: "Require", Outcome: true })), "guarded call");
var selected = Analyze(demand, all, all, bit);
var selectedSite = selected.Sites.Single();
Check(At(demand, selectedSite.Span) == "a / b" && selectedSite.Overflow.Witness?.Inputs is [int.MinValue, -1, 1] &&
    selectedSite.Zero.Witness?.Inputs is [_, 0, 1], "helper span");
var path = selected.Cover[selectedSite.Zero.Witness!.Partition];
Check(path.Guards.Take(path.Visits.Single().GuardCount).Any(g => g is { Operation: "Select", Outcome: true }
    && At(demand, g.TestSpan) == "used"), "caller selection");
var unused = Analyze(demand, all, all, new(0, 0));
Check(!unused.Sites.Single().Demanded && unused.Cover.All(p => p.Visits.IsEmpty && p.FirstFailure == null &&
    p.Guards is [{ Operation: "Select", Outcome: false }, ..]), "unselected producer");
const string local = "// UTF-16 🎯\r\nint main(int x){var f=(int a)=>7 / a;return f(x);}";
var lambda = Analyze(local, all).Sites.Single();
Check(lambda.Span.Start == local.IndexOf("7 / a", StringComparison.Ordinal) && At(local, lambda.Span) == "7 / a" &&
    At(local, lambda.DividendSpan) == "7" && At(local, lambda.DivisorSpan) == "x", "local source and operand origins");
var alias = Analyze("int main(int x){var z=x;return if(z!=0){x/z}else{0};}", all);
Check(alias.Cover.All(p => p.FirstFailure == null), "alias");
var same = Analyze("int main(int x){var z=x;return if(z!=x){x/0}else{1};}", all);
Check(!same.Sites.Single().Demanded, "same identity");
var prior = Analyze("int main(int x){return (x+1)/0;}", new SafetyRange(int.MaxValue, int.MaxValue));
Check(!prior.Sites.Single().Demanded && prior.Cover.Single().FirstFailure?.Failure == ScalarFailure.Overflow,
    "operand failed before division");
var ordered = Analyze(pair + "int main(Q q){return 9/q.y+q.x/0;}", new(0, 1), new(0, 1));
Check(ordered.Sites is [{ Zero.Witness.Inputs: [_, 0] }, { Zero.Witness.Inputs: [_, 1] }], "distinct failures");
Check(Analyze("int main(){return 1/0;}").Sites.Single().Zero.Witness?.Inputs.IsEmpty == true, "nullary");
Analyze("int main(int x){return 5/(x-1);}", new SafetyRange(-3, 3));
Analyze("int main(int x){return 5/(x-1);}", all);
Analyze("int main(int x){return Require(x!=0,1/x);}", all);
Analyze(pair + "int main(Q q){return if(q.y>0){q.x/q.y}else{7};}", all, all);
Analyze(pair + "int main(Q q){return 5/(q.x/q.y);}", new(-3, 3), new(-3, 3));
Analyze("record Q{int x;int y;requires Ok;}bool Ok(int x,int y){return y!=0;}int main(Q q){return q.x/q.y;}", all, all);

// Completion edges can cross both arms. A skipped sibling contributes no value or failure.
var serial = Analyze("serial int main(int x){var a=if(x==0){1}else{1/x};return 5/x;}", all);
Check(serial.Sites is [{ Zero.Witness: null }, { Zero.Witness.Inputs: [0] }] &&
    serial.Cover.Any(p => p.Guards.Any(g => g.Operation == "Guard" && !g.Outcome)), "skipped predecessor");
var blocked = Analyze("serial int main(int x){var a=if(x==0){1/0}else{1};return 5/x;}", all);
Check(blocked.Sites is [{ Zero.Witness.Inputs: [0] }, { Demanded: true, Zero.Witness: null }], "prior zero");
var gate = Analyze("serial int main(int x){var a=Require(x!=0,1);return 5/x;}", all);
Check(gate.Cover.Single(p => p.Box[0].Low == 0).FirstFailure?.Failure == ScalarFailure.Contract &&
    gate.Sites.Single().Zero.Witness == null, "failed predecessor");
var overflowFirst = Analyze("serial int main(int x){var a=x+1;return 1/0;}",
    new SafetyRange(int.MaxValue - 1, int.MaxValue));
Check(overflowFirst.Sites.Single().Zero.Witness?.Inputs is [int.MaxValue-1] &&
    overflowFirst.Cover.Single(p => p.Box[0].Low == int.MaxValue).FirstFailure?.Failure == ScalarFailure.Overflow,
    "earlier overflow");
Analyze("int main(bool use){return if(use){1/0}else{0};}", bit);
var nested = Analyze(pair + """
    int Raw(int a,int b){return a/b;}
    int WhenUsed(bool yes,int z){return if(yes){z}else{9};}
    int Outer(int x,int y){return WhenUsed(y!=0,WhenUsed(x!=0, Raw(x,y)));}
    int main(Q q){return if(q.y<1){Outer(q.x,q.y)}else{0};}
    """, all, all);
Check(nested.Sites.Single() is { Zero.Witness: null, Overflow.Witness.Inputs: [int.MinValue, -1] },
    "nested demand");
var unreachable = Analyze("int main(int x){return if(x>0){if(x<=0){1/0}else{2}}else{3};}", all);
Check(!unreachable.Sites.Single().Demanded, "contradictory guards");
var shared = Analyze("int main(int x){var d=1/x;return if(x==0){d}else{d+d};}", all);
Check(shared.Cover.All(p => p.Visits.Length == 1), "one shared demand");
var exhausted = Compile("int main(int x){return if(x==0){1/0}else{(-2147483647-1)/x};}");
var before = exhausted.Scalar!.Write();
foreach (int fuel in new[] { 0, 5, 30, 75 })
{
    Unknown(exhausted, [all], "budget", fuel);
    Check(before == exhausted.Scalar.Write() &&
        ScalarRunner.TraceChecked(exhausted.Scalar, 0).Failure == ScalarFailure.DivisionByZero &&
        ScalarRunner.TraceChecked(exhausted.Scalar, -1).Failure == ScalarFailure.Overflow &&
        (int)ScalarRunner.RunChecked(exhausted.Scalar, 1) == int.MinValue, "budget changed execution");
}

// Reuse one immutable analysis concurrently under different caller assumptions.
var valid = Compile(raw);
Parallel.For(0, 16, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
{
    var report = GiveSafety.Divisions(valid, [all, new(i % 2, 1)]);
    Check(report.UnknownReason == null && (report.Sites.Single().Zero.Witness != null) == (i % 2 == 0),
        "cross-query assumptions");
});
Unknown(valid with { Scalar = null }, [all, all], "checked scalar");
Unknown(valid, [all, all], "budget", 0);
// Enough fuel to encounter zero, insufficient to cover the other boxes.
Unknown(valid, [all, all], "budget", 60);
Unknown(valid, [all, all], "budget", 500001);
Unknown(valid, default, "range");
Unknown(valid, [all], "range");
Unknown(valid, [all, new(2, 1)], "domain");
Unknown(Compile(demand), [all, all, all], "domain");
Unknown(valid with { Locations = valid.Locations.Clear() }, [all, all], "locations");
Unknown(valid with { Locations = valid.Locations.SetItem("main", valid.Locations["main"].SetItem(3, default)) },
    [all, all], "span");
Unknown(Compile("int D(int a,int b){return a/b;} int main(int x){return D(1,x)+D(2,x);}"), [all], "ambiguous");
Unknown(Compile("int main(int x){return x*x/2;}"), [all], "unsupported");
Unknown(Compile("int main(int x){return Recover(1/x,0);}"), [all], "unsupported");
Unknown(Compile("int main(int x){var s=0;for(var i=0;i<x;i++){s=s+i;}return s/x;}"), [all], "loops");
Unknown(Compile("long main(long x){return x/x;}"), [all], "domain");
Unknown(Compile(pair + "int main(Q q){return if(q.x==q.y){1/q.y}else{0};}"), [all, all], "budget", 500);
Check(GiveSafety.Divisions(Compile("int main(int x){return x;}"), [all]) is
    { UnknownReason: null, Sites.IsEmpty: true }, "no retained divisions");
var translated = Analyze("int main(int x){return if(x!=x+1){1/x}else{3};}", all);
Check(translated.Sites.Single().Zero.Witness?.Inputs is [0], "translated alias");
Analyze("int main(int x){return 5/(x-(-2147483647-1));}", all);
Analyze("int main(int x){return 5/((x-2147483647)-1);}", all);
Console.WriteLine($"PASS {reports} division reports, {points} checked inputs, {unknowns} unknown controls");
CallSafetyChecks.Test();
CountedLoopStudy.Test();
ByteLoopStudy.Test();
CallbackControls.Test();
EntryFailureChecks.Test();
CallSourceChecks.Test();
CallAdviceChecks.Test();
Console.WriteLine($"PASS {ColumnStudyChecks.Run()} immutable column evidence checks");
Console.WriteLine($"PASS {FrozenLookupStudy.Run()} frozen FastId coverage and replay checks");
