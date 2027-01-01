// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using System.Text.Json;
using Monad.Computation;
using Monad.MapExecution;

if (args.Length != 1) throw new ArgumentException("Expected one checked entry package path.");
var package = EntryPackage.Read(File.ReadAllBytes(args[0]));
var json = new JsonSerializerOptions(JsonSerializerDefaults.General)
{
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
    AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true,
    RespectNullableAnnotations = true
};
while (Console.ReadLine() is string line)
{
    try
    {
        var request = JsonSerializer.Deserialize<Query>(line, json) ?? throw new JsonException();
        var study = new Study(package, request.Entry, request.Budget);
        var answer = study.Check(request.Domain);
        Console.WriteLine(JsonSerializer.Serialize(new { request.Entry, request.Domain, answer }, json));
    }
    catch (Exception e) when (e is JsonException or InvalidDataException or Inconclusive)
    {
        Console.WriteLine(JsonSerializer.Serialize(new { answer = new { status = "unknown", reason = e.Message } }));
    }
}

record Query(string Entry, int[][][] Domain, int Budget = 50000);
sealed class Inconclusive(string message) : Exception(message);

// A successful derivation partitions each caller box independently. A leaf is
// valid only when all demanded checked operations succeed throughout its box.
sealed class Study
{
    readonly EntryPackage package;
    readonly EntrySummary root;
    readonly Dictionary<string, Plan> bodies = new(StringComparer.Ordinal);
    int remaining;
    readonly HashSet<string> checks = [];

    public Study(EntryPackage package, string entry, int budget)
    {
        this.package = package;
        remaining = budget is >= 0 and <= 500000 ? budget : throw new Inconclusive("invalid budget");
        root = package.Analyze(entry);
        if (package.Library != null || root.Inputs.Length > 16) throw new Inconclusive("unsupported signature");
        foreach (var body in root.Dependencies.Append(root))
        {
            var plan = body.Plan;
            if (plan.Roots.Length != 1 || plan.Roots[0] != plan.Result)
                throw new Inconclusive("multiple completion roots");
            foreach (var step in plan.Steps)
            {
                Spend();
                var a = step.Activity;
                if (a.Type is not ("int" or "bool") || a.Effect != Effect.Pure ||
                    step.Previous != null || !step.Predecessors.IsDefault ||
                    !(a.Name is "Parameter" or "Const" or "Copy" or "Flag" or "Not" or "Truth" or
                        "Nonzero" or "Select" or "Require" or "Same" or "Different" or "Less" or
                        "AtLeast" or "AtMost" or "Greater" or "Add" or "Sub" or "Div" ||
                        a.Name.StartsWith("call.", StringComparison.Ordinal)))
                    throw new Inconclusive($"unsupported {body.Name} %{a.Id} {a.Name}");
            }
            bodies.Add(body.Name, plan);
        }
    }

    void Spend()
    {
        if (--remaining < 0) throw new Inconclusive("analysis budget exhausted");
    }

    // Input is present only for an unchanged argument, including aliases.
    readonly record struct Range(int Lo, int Hi, int Input = -1)
    {
        public bool Single => Lo == Hi;
        public bool Contains(int n) => Lo <= n && n <= Hi;
        public static Range Point(int n) => new(n, n);
    }

    sealed class Split(int input, int at) : Exception
    {
        public int Input => input;
        public int At => at;
    }
    sealed class Refuted(string reason, string site) : Exception(reason)
    {
        public string Site => site;
    }

    public object Check(int[][][] domain)
    {
        if (domain is not { Length: > 0 and <= 64 }) throw new Inconclusive("expected 1..64 boxes");
        // Validate the complete domain before accepting even one counterexample.
        foreach (var box in domain)
        {
            if (box == null || box.Length != root.Inputs.Length) throw new Inconclusive("invalid arity");
            for (int i = 0; i < box.Length; i++)
                if (box[i] is not [int lo, int hi] || lo > hi ||
                    root.Inputs[i] == "bool" && (lo < 0 || hi > 1))
                    throw new Inconclusive("invalid input interval");
        }

        // Each cut replaces one box with disjoint children. Keep a separate
        // ledger per original box, including when caller alternatives overlap.
        static BigInteger Volume(Range[] box) =>
            box.Aggregate(BigInteger.One, (v, x) => v * ((long)x.Hi - x.Lo + 1));
        var pending = new Stack<(int Source, Range[] Box)>();
        var uncovered = new BigInteger[domain.Length];
        var cover = new List<object>();
        for (int k = domain.Length - 1; k >= 0; k--)
        {
            var initial = domain[k].Select((pair, i) => new Range(pair[0], pair[1], i)).ToArray();
            uncovered[k] = Volume(initial);
            pending.Push((k, initial));
        }
        while (pending.TryPop(out var item))
        {
            Spend();
            var (source, box) = item;
            checks.Clear();
            try
            {
                var result = Demand(new(root.Name, root.Plan), root.Plan.Result, box, 0);
                uncovered[source] -= Volume(box);
                cover.Add(new { source, inputs = box.Select(x => new[] { x.Lo, x.Hi }).ToArray(),
                    output = new[] { result.Lo, result.Hi }, checks = checks.Order(StringComparer.Ordinal).ToArray() });
            }
            catch (Split cut)
            {
                int i = cut.Input;
                // When a derived value has lost its origin, bisect the widest input.
                if (i < 0 && box.Length > 0) i = box.MaxBy(x => (long)x.Hi - x.Lo).Input;
                if (i < 0 || box[i].Single) throw new Inconclusive("unresolved predicate");
                var axis = box[i];
                int pivot = cut.Input < 0 || !axis.Contains(cut.At) ? (int)(axis.Lo + ((long)axis.Hi - axis.Lo) / 2) : cut.At;
                void Push(int lo, int hi)
                {
                    var part = (Range[])box.Clone();
                    part[i] = new(lo, hi, i);
                    pending.Push((source, part));
                }
                if (axis.Lo < pivot) Push(axis.Lo, pivot - 1);
                if (axis.Hi > pivot) Push(pivot + 1, axis.Hi);
                Push(pivot, pivot);
            }
            catch (Refuted fault)
            {
                object[] args = box.Select((x, i) => root.Inputs[i] == "bool" ? (object)(x.Lo == 1) : x.Lo).ToArray();
                var linked = package.Link([root.Name], [])[root.Name];
                var runner = new EntryRunner(linked, (_, _) => throw new Inconclusive("unexpected provider"));
                var meter = new CheckedWorkMeter(new(remaining, 0, 0));
                try { runner.RunChecked(args, default, null, meter); }
                catch (CheckedWorkLimitException) { throw new Inconclusive("replay budget exhausted"); }
                catch (Exception e) when (ScalarRunner.Classify(e)?.ToString() == fault.Message)
                {
                    return new { status = "witness", args, failure = fault.Message, site = fault.Site };
                }
                catch (Exception e) when (ScalarRunner.Classify(e) != null) { }
                throw new Inconclusive("checked replay disagreed");
            }
        }
        if (uncovered.Any(n => n != 0)) throw new Inconclusive("incomplete cover");
        return new { status = "proved", cover };
    }

    sealed class Frame(string name, Plan plan, Frame? caller = null, Activity? call = null)
    {
        public string Name => name;
        public Plan Plan => plan;
        public Frame? Caller => caller;
        public Activity? Call => call;
        public Dictionary<int, Range> Values { get; } = [];
    }

    Range Demand(Frame frame, int slot, Range[] box, int depth)
    {
        Spend();
        if (depth > 128) throw new Inconclusive("demand depth exceeded");
        if (frame.Values.TryGetValue(slot, out var cached)) return cached;
        var a = frame.Plan.Steps[slot - 1].Activity;
        Range Read(int id) => Demand(frame, id, box, depth + 1);
        Range Arg(int index) => Read(a.Inputs[index]);
        string Site() => $"{frame.Name} %{slot} {a.Name}";
        Refuted Fail(string kind) => new(kind, Site());
        foreach (int guard in a.Guards)
            if (Truth(Read(Math.Abs(guard))) != (guard > 0))
                throw new Inconclusive("demand of skipped slot");
        foreach (int prior in a.After) Read(prior);
        if (a.Name is "Require" or "Div" or "Add" or "Sub") checks.Add(Site());

        Range Compute()
        {
            switch (a.Name)
            {
                case "Parameter":
                    return frame.Caller == null ? box[slot - 1] :
                        Demand(frame.Caller, frame.Call!.Inputs[slot - 1], box, depth + 1);
                case "Const": return Range.Point(a.Literal!.Value);
                case "Copy": case "Flag": return Arg(0);
                case "Not": return Bit(!Truth(Arg(0)));
                case "Truth": case "Nonzero": return Bit(Truth(Arg(0)));
                case "Select": return Arg(Truth(Arg(0)) ? 1 : 2);
                case "Require": return Truth(Arg(0)) ? Arg(1) : throw Fail("Contract");
            }
            if (a.Name.StartsWith("call.", StringComparison.Ordinal))
            {
                string name = a.Name[5..];
                var plan = bodies[name];
                return Demand(new(name, plan, frame, a), plan.Result, box, depth + 1);
            }
            var x = Arg(0);
            var y = Arg(1);
            if (a.Name == "Div")
            {
                if (!Truth(y)) throw Fail("DivisionByZero");
                if (x.Contains(int.MinValue) && y.Contains(-1))
                {
                    if (!y.Single) throw new Split(y.Input, -1);
                    if (!x.Single) throw new Split(x.Input, int.MinValue);
                    throw Fail("Overflow");
                }
                // Each denominator interval has a fixed sign. Truncation is monotone.
                int[] corners = [x.Lo / y.Lo, x.Lo / y.Hi, x.Hi / y.Lo, x.Hi / y.Hi];
                return new(corners.Min(), corners.Max());
            }
            if (a.Name is "Add" or "Sub")
            {
                long lo = a.Name == "Add" ? (long)x.Lo + y.Lo : (long)x.Lo - y.Hi;
                long hi = a.Name == "Add" ? (long)x.Hi + y.Hi : (long)x.Hi - y.Lo;
                if (lo > int.MaxValue || hi < int.MinValue) throw Fail("Overflow");
                if (lo < int.MinValue || hi > int.MaxValue) throw new Split(-1, 0);
                return new((int)lo, (int)hi);
            }
            // For equality and ordering, strict separation or identity decides
            // the relation. Otherwise isolate the comparison boundary and retry.
            bool alias = x.Input >= 0 && x.Input == y.Input;
            int order = alias ? 0 : x.Hi < y.Lo ? -1 : x.Lo > y.Hi ? 1 :
                x.Single && y.Single ? 0 : throw (y.Single ? new Split(x.Input, y.Lo) :
                    x.Single ? new Split(y.Input, x.Lo) : new Split(-1, 0));
            return Bit(a.Name switch
            {
                "Same" => order == 0, "Different" => order != 0,
                "Less" => order < 0, "Greater" => order > 0,
                "AtLeast" => order >= 0, "AtMost" => order <= 0,
                _ => throw new Inconclusive("unsupported operation")
            });
        }
        return frame.Values[slot] = Compute();
    }

    static Range Bit(bool value) => Range.Point(value ? 1 : 0);
    static bool Truth(Range x) => !x.Contains(0) ? true : x.Single ? false : throw new Split(x.Input, 0);
}
