// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Monad.Computation;

/// <summary>Intervals describe successful evaluations only. A safe check never
/// licenses skipping its operands, guards, predecessors, or their possible faults.
/// Proofs are recomputed from validated plans, never accepted on the wire.</summary>
public sealed partial class ScalarProof
{
    public readonly record struct Interval(long Min, long Max)
    {
        internal static Interval Point(long x) => new(x, x);
        internal Interval Join(Interval x) => new(Math.Min(Min, x.Min), Math.Max(Max, x.Max));
        internal bool Nonzero => Min > 0 || Max < 0;
    }

    // A null vector means no component facts. Published vectors are never
    // mutated. A step observes a single snapshot of all incoming fields.
    internal readonly record struct Value(Interval Scalar, Interval[]? Fields = null);

    public sealed record Decision(string Function, int Slot, string Operation, bool Proven, Interval Result);
    public Interval Result { get; }
    public bool UsesDynamicChecks { get; }
    public ImmutableArray<Decision> Checks { get; }
    private readonly Dictionary<Plan, bool[]> safe = new();
    public bool Proven(Plan body, int slot) => safe.TryGetValue(body, out var table) && table[slot];

    internal Value Output { get; }
    internal delegate Value Transfer(Activity call, Value[] inputs);
    public ScalarProof(ScalarPlan program) : this(program.Body, program, [], null) { }

    // The only incoming facts are derived by a validated caller. They never
    // become part of the public proof on an independently callable definition.
    internal ScalarProof(Plan root, ScalarPlan? program, Value[] arguments, Transfer? transfer)
    {
        // Signed intervals cannot represent a whole unsigned 64-bit word,
        // a Unicode traversal, text equality or a column layout. Preserve all checks.
        if (program?.UsesArrayLengths == true || root.UsesArrayLengths ||
            program?.UsesTextRanges == true || root.UsesTextRanges ||
            program?.UsesColumns == true || root.UsesColumns ||
            program?.UsesPrimitives == true || program?.UsesCharacters == true ||
            Integral.Uses(root) || Iteration.UsesCharacters(root))
        {
            UsesDynamicChecks = true;
            Result = Full(root.Steps[root.Result - 1].Activity.Type);
            Output = new(Result);
            Checks = [];
            return;
        }
        var paths = new Dictionary<Plan, Path[]>();
        var decisions = new Dictionary<(Plan, int), Decision>();
        // Bound exact simulation independently of execution. Longer or dynamic
        // folds get one transfer over a conservative interval of incoming states.
        int remaining = 65536;
        int invariantBudget = 65536;
        // Numeric root plans have no observers, callbacks or fold transfers.
        // First compute unconditional ranges so even a later predicate's
        // operands have valid bounds during the demand-refined pass.
        ImmutableArray<int>[]? conditions = null;
        Interval[]? baseline = null;
        if (program != null && program.Functions.IsEmpty && root.Steps.All(s =>
            s.Activity.Form == Form.Argument || (s.Activity.Type is "int" or "long" or "bool" &&
                s.Activity.Name is not ("Recover" or "FailureCode" or "ValueOrDefault" or "OptionalValue"))))
        {
            numeric = new NumericFact[root.Steps.Length + 1];
            if (root.Steps.Any(s => s.Activity.Form == Form.Select || s.Activity.Name == "Require"))
            {
                baseline = new Interval[numeric.Length];
                Analyze("main", root, null, null, publish: false);
                conditions = DemandConditions(root);
            }
        }
        Output = Analyze("main", root, null, null);
        Result = Output.Scalar;
        Checks = [.. decisions.Values.OrderBy(d => d.Function, StringComparer.Ordinal).ThenBy(d => d.Slot)];
        foreach (var (key, decision) in decisions)
        {
            if (!safe.TryGetValue(key.Item1, out var table))
                safe.Add(key.Item1, table = new bool[key.Item1.Steps.Length + 1]);
            table[key.Item2] = decision.Proven;
        }

        Value Analyze(string name, Plan body, Value? state, Interval? index, bool publish = true)
        {
            if (!paths.TryGetValue(body, out var path))
                paths.Add(body, path = Paths(body));
            var ranges = baseline ?? new Interval[body.Steps.Length + 1];
            Interval[]?[] fields = new Interval[ranges.Length][];
            foreach (var step in body.Steps)
            {
                var a = step.Activity;
                var width = Full(a.Type);
                // Use only facts established on entry to this activity. A
                // later sibling must not inherit assumptions from this path.
                bool predicateEstablished = false, rightNonzero = false;
                Interval Arg(int i)
                {
                    int id = a.Inputs[i];
                    var range = ranges[id];
                    int budget = 64;
                    bool nonzero = false;
                    foreach (int g in a.Guards)
                    {
                        if (budget == 0) break;
                        range = Refine(body, path, ranges, id, range, Math.Abs(g), g > 0, ref budget, ref nonzero);
                    }
                    // The payload is only returned when the contract holds.
                    // Never use this fact to prove the contract itself.
                    if (a.Name == "Require" && i == 1)
                        range = Refine(body, path, ranges, id, range, a.Inputs[0], true, ref budget, ref nonzero);
                    foreach (var predicate in path[a.Id].Predicates)
                    {
                        if (budget == 0) break;
                        range = Refine(body, path, ranges, id, range, predicate, true, ref budget, ref nonzero);
                    }
                    if (conditions != null)
                        foreach (int g in conditions[a.Id].AsSpan())
                        {
                            if (budget == 0) break;
                            if (!a.Guards.Contains(g))
                                range = Refine(body, path, ranges, id, range, Math.Abs(g), g > 0, ref budget, ref nonzero);
                        }
                    if (i == 0) predicateEstablished = nonzero;
                    if (i == 1) rightNonzero = nonzero || range.Nonzero;
                    return range;
                }
                var x = a.Inputs.Length > 0 ? Arg(0) : default;
                var y = a.Inputs.Length > 1 ? Arg(1) : default;
                Interval result = width;
                bool? proven = null;
                switch (a.Name)
                {
                    case "Parameter":
                        if (name == "main" && a.Id <= arguments.Length)
                        {
                            (result, fields[a.Id]) = arguments[a.Id - 1];
                            break;
                        }
                        result = (a.Id == 1 ? state?.Scalar : index) ?? width;
                        if (a.Id == 1) fields[a.Id] = state?.Fields;
                        break;
                    case "Pack": case "PublishRecord":
                        fields[a.Id] = [.. Enumerable.Range(0, a.Inputs.Length).Select(Arg)];
                        break;
                    case var op when op.StartsWith("Field.", StringComparison.Ordinal):
                        result = fields[a.Inputs[0]]?[Field(op)] ?? width;
                        break;
                    case "Const": result = Interval.Point(a.Literal!.Value); break;
                    case "Copy": case "Widen":
                        result = x;
                        fields[a.Id] = fields[a.Inputs[0]];
                        break;
                    case "Narrow":
                        proven = x.Min >= int.MinValue && x.Max <= int.MaxValue;
                        if (proven.Value) result = x;
                        break;
                    case "Require": proven = x.Nonzero || predicateEstablished; result = y; break;
                    case "Recover": result = x.Join(y); break;
                    case "FailureCode": result = new(0, 5); break;
                    case "ValueOrDefault" when a.Type is "int" or "long": result = x.Join(default); break;
                    case "Select":
                        result = x.Nonzero ? y : x == default ? Arg(2) : y.Join(Arg(2));
                        var yes = fields[a.Inputs[1]];
                        var no = fields[a.Inputs[2]];
                        fields[a.Id] = x.Nonzero ? yes : x == default ? no :
                            Merge(yes, no, static (l, r) => l.Join(r));
                        break;
                    case "Not": result = x.Nonzero ? default : x == default ? new(1, 1) : new(0, 1); break;
                    case "Flag": case "Truth": case "Nonzero": result = x.Nonzero ? new(1, 1) : x == default ? default : new(0, 1); break;
                    case "Less": result = Compare(x, y, true); break;
                    case "Greater": result = Compare(y, x, true); break;
                    case "AtMost": result = Compare(x, y, false); break;
                    case "AtLeast": result = Compare(y, x, false); break;
                    case "Same": case "Different":
                        bool different = x.Max < y.Min || y.Max < x.Min;
                        bool same = x.Min == x.Max && x == y;
                        result = !different && !same ? new(0, 1) :
                            Interval.Point((a.Name == "Same") == same ? 1 : 0);
                        break;
                    case "ByteAt": result = new(0, 255); break;
                    case "ByteCount": case "Length": case "Count": result = new(0, int.MaxValue); break;
                    case "BitAnd" when x.Min == x.Max && y.Min == y.Max:
                        result = Interval.Point(x.Min & y.Min); break;
                    case "BitAnd" when x.Min >= 0: result = new(0, x.Max); break;
                    case "BitAnd" when y.Min >= 0: result = new(0, y.Max); break;
                    case "Add": case "Sub": case "Mul":
                        var (lo, hi) = Bounds(a.Name, x, y);
                        proven = lo >= width.Min && hi <= width.Max;
                        if (proven.Value) result = new((long)lo, (long)hi);
                        break;
                    case "Div": case "Mod":
                        result = Division(x, y, width, a.Name == "Mod"); break;
                    case "Const64": case "BitAnd": case "BitOr": case "BitXor":
                    case "Shl": case "Shr": case "Ushr": case "RotateLeft": case "RotateRight":
                        if (x.Min == x.Max && y.Min == y.Max)
                        {
                            try { result = Interval.Point(CheckedInteger.Apply(a.Name, a.Type, x.Min, y.Min)); }
                            catch (Exception e) when (e is ArithmeticException or ArgumentOutOfRangeException)
                            { /* faults remain observable at execution */ }
                        }
                        break;
                    default:
                        if (transfer != null && (a.Name.StartsWith("call.", StringComparison.Ordinal) ||
                            a.Name.StartsWith("scalar.", StringComparison.Ordinal)))
                        {
                            var facts = new Value[a.Inputs.Length];
                            for (int i = 0; i < facts.Length; i++) facts[i] = new(Arg(i), fields[a.Inputs[i]]);
                            (result, fields[a.Id]) = transfer(a, facts);
                            break;
                        }
                        // A shared fold body may also be entered by a block
                        // step whose arguments have no root-derived facts.
                        if (program == null || program.UsesBlocks || ScalarPlan.FoldName(a.Name) is not { } callee) break;
                        var fn = program.Functions[callee];
                        bool bytes = a.Name.StartsWith("FoldBytes.", StringComparison.Ordinal);
                        var seed = new Value(y, fields[a.Inputs[1]]);
                        if (!bytes && x.Min == x.Max && x.Min >= 0 &&
                            x.Min <= Math.Min(1024, remaining / fn.Steps.Length))
                        {
                            remaining -= (int)x.Min * fn.Steps.Length;
                            var current = seed;
                            for (int i = 0; i < x.Min; i++)
                                current = Analyze(callee, fn, current, Interval.Point(i));
                            (result, fields[a.Id]) = current;
                        }
                        else
                        {
                            // The executor validates the count before every fold.
                            long min = bytes ? 0 : Math.Max(0, x.Min);
                            long max = bytes ? ScalarPlan.MaxIterations : Math.Min(ScalarPlan.MaxIterations, x.Max);
                            if (min > max) break; // Invalid count, no step can run.
                            if (max == 0) { (result, fields[a.Id]) = seed; break; }
                            var indices = new Interval(0, bytes ? 255 : max - 1);
                            var incoming = new Value(width);
                            if (a.Type is "int" or "long" && Recurrence(fn, out _) is { State: 1 } change)
                            {
                                incoming = new(States(y, change, bytes, 0, max - 1, width));
                                result = States(y, change, bytes, min, max, width);
                            }
                            else if (seed.Fields is { } initial)
                            {
                                var product = Summarize(callee, fn, initial, indices, bytes, min, max);
                                incoming = new(width, product.Incoming);
                                fields[a.Id] = product.Result;
                            }
                            Analyze(callee, fn, incoming, indices);
                        }
                        break;
                }
                ranges[a.Id] = result;
                if (publish && numeric != null)
                    numeric[a.Id] = new(x, y, result, rightNonzero, FoldClosed(a, numeric));
                if (!publish || proven is not { } ok) continue;
                var key = (body, a.Id);
                // A shared step must be safe at every iteration of every call.
                if (decisions.TryGetValue(key, out var prior))
                {
                    ok &= prior.Proven;
                    result = result.Join(prior.Result);
                }
                decisions[key] = new(name, a.Id, a.Name, ok, result);
            }
            return new(ranges[body.Result], fields[body.Result]);
        }

        (Interval[] Incoming, Interval[] Result) Summarize(string name, Plan fn, Interval[] seed,
            Interval indices, bool bytes, long min, long max)
        {
            var kinds = fn.Steps[0].Activity.Type[6..].Split('.');
            Recurrence(fn, out var changes);
            var incoming = seed.ToArray();
            var result = new Interval[kinds.Length];
            var pending = new List<int>();
            for (int i = 0; i < kinds.Length; i++)
            {
                // A field may use its own prior value, never another field
                // merely because its width or initial value happens to match.
                if (kinds[i] is "int" or "long" && changes?[i] is { State: 1 } change && change.Field == i)
                {
                    var width = Full(kinds[i]);
                    incoming[i] = States(seed[i], change, bytes, 0, max - 1, width);
                    result[i] = States(seed[i], change, bytes, min, max, width);
                }
                else pending.Add(i);
            }

            // Coupled fields (swaps, resets, bounded choices) can sometimes
            // be proven by closure. No trial may authorize unchecked arithmetic.
            if (pending.Count == 0) return (incoming, result);
            for (int trial = 0; trial < 4 && invariantBudget >= fn.Steps.Length; trial++)
            {
                invariantBudget -= fn.Steps.Length;
                var candidate = Analyze(name, fn, new(default, incoming), indices, publish: false);
                if (candidate.Fields == null) break;
                bool stable = true;
                foreach (int i in pending)
                {
                    result[i] = incoming[i].Join(candidate.Fields[i]);
                    stable &= result[i] == incoming[i];
                }
                if (stable) return (incoming, result);
                foreach (int i in pending) incoming[i] = result[i];
            }
            // An apparently stable field may depend on one still growing.
            // Widen every unproven field together before the final transfer.
            foreach (int i in pending) incoming[i] = result[i] = Full(kinds[i]);
            return (incoming, result);
        }
    }

    private static Interval Compare(Interval x, Interval y, bool strict)
    {
        if (strict ? x.Max < y.Min : x.Max <= y.Min) return new(1, 1);
        if (strict ? x.Min >= y.Max : x.Min > y.Max) return default;
        return new(0, 1);
    }

    // Validation has established the index and identical layouts.
    private static int Field(string op) => int.Parse(op.AsSpan(6), System.Globalization.CultureInfo.InvariantCulture);

    private static T[]? Merge<T>(T[]? first, T[]? second, Func<T, T, T> merge) =>
        first == null || second == null ? null : [.. first.Zip(second, merge)];

    // These structural facts are shared by all invocations. Intervals and
    // decisions still depend on the particular inputs to the step function.
    private readonly record struct Path(int Origin, ImmutableArray<int> Predicates);

    private static Path[] Paths(Plan body)
    {
        var paths = new Path[body.Steps.Length + 1];
        foreach (var step in body.Steps)
        {
            var a = step.Activity;
            // Each operation preserves the exact number on success. Never
            // identify an error handler with the operation it observes.
            int origin = a.Name switch
            {
                "Copy" or "Widen" or "Narrow" => paths[a.Inputs[0]].Origin,
                "Require" => paths[a.Inputs[1]].Origin,
                _ => a.Id
            };
            // A completed After edge can denote a skipped activity. Only a
            // prefix of the consumer's signed guards guarantees execution.
            // Omit excess facts at joins rather than enumerating paths.
            var predicates = ImmutableArray<int>.Empty;
            foreach (int id in a.After)
            {
                var predecessor = body.Steps[id - 1].Activity;
                if (!a.Guards.AsSpan().StartsWith(predecessor.Guards.AsSpan())) continue;
                if (predecessor.Name == "Require" && !predicates.Contains(predecessor.Inputs[0]))
                    predicates = predicates.Add(predecessor.Inputs[0]);
                foreach (int predicate in paths[id].Predicates)
                {
                    if (predicates.Length == 32) break;
                    if (!predicates.Contains(predicate)) predicates = predicates.Add(predicate);
                }
                if (predicates.Length == 32) break;
            }
            paths[a.Id] = new(origin, predicates);
        }
        return paths;
    }

    // A true predicate can establish nonzero even for a range spanning
    // both signs. Keep that fact separate from its interval hull.
    private static Interval Refine(Plan body, Path[] path, Interval[] ranges, int id, Interval range,
        int predicate, bool truth, ref int budget, ref bool nonzero)
    {
        while (budget > 0)
        {
            budget--;
            int origin = path[id].Origin;
            if (path[predicate].Origin == origin)
            {
                if (!truth) return default;
                nonzero = true;
                if (range.Min == 0 && range.Max > 0) range = new(1, range.Max);
                if (range.Max == 0 && range.Min < 0) range = new(range.Min, -1);
            }
            var test = body.Steps[predicate - 1].Activity;
            if (test.Name == "Not") { truth = !truth; predicate = test.Inputs[0]; continue; }
            if (test.Name is "Truth" or "Flag" or "Nonzero") { predicate = test.Inputs[0]; continue; }
            if (path[predicate].Origin != predicate) { predicate = path[predicate].Origin; continue; }
            if (test.Name == "Select")
            {
                // If only one arm can explain the observed truth value,
                // both its selector and that arm's result are known.
                var yes = ranges[test.Inputs[1]];
                var no = ranges[test.Inputs[2]];
                bool canYes = truth ? yes != default : !yes.Nonzero;
                bool canNo = truth ? no != default : !no.Nonzero;
                // Short-circuit a && b returns a on the false arm, and
                // a || b returns a on the true arm. The selector may be
                // the same value represented as a numeric flag.
                int condition = test.Inputs[0];
                var selector = body.Steps[condition - 1].Activity;
                bool SameTruth(int arm) => arm == condition ||
                    (selector.Name is "Flag" or "Truth" or "Nonzero" && selector.Inputs[0] == arm);
                if (truth && SameTruth(test.Inputs[2])) canNo = false;
                if (!truth && SameTruth(test.Inputs[1])) canYes = false;
                if (canYes == canNo) break;
                range = Refine(body, path, ranges, id, range, test.Inputs[0], canYes, ref budget, ref nonzero);
                predicate = test.Inputs[canYes ? 1 : 2];
                continue;
            }
            if (test.Name is "Same" or "Different")
            {
                int side = path[test.Inputs[0]].Origin == origin ? 0 :
                    path[test.Inputs[1]].Origin == origin ? 1 : -1;
                if (side < 0) break;
                var other = ranges[test.Inputs[1 - side]];
                if ((test.Name == "Same") == truth)
                {
                    long low = Math.Max(range.Min, other.Min), high = Math.Min(range.Max, other.Max);
                    return low <= high ? new(low, high) : range;
                }
                if (other.Min != other.Max) break;
                if (other.Min == 0) nonzero = true;
                if (range.Min == range.Max) break;
                if (range.Min == other.Min) return new(range.Min + 1, range.Max);
                if (range.Max == other.Min) return new(range.Min, range.Max - 1);
                break;
            }
            if (test.Name is not ("Less" or "Greater" or "AtMost" or "AtLeast")) break;
            int left = test.Inputs[0], right = test.Inputs[1];
            // Express each relation as a signed strict comparison. Complement
            // the decision instead of computing a potentially overflowing bound.
            if (test.Name is "Greater" or "AtMost") (left, right) = (right, left);
            if (test.Name is "AtMost" or "AtLeast") truth = !truth;
            long min = range.Min, max = range.Max;
            if (origin == path[left].Origin)
            {
                if (!truth) min = Math.Max(min, ranges[right].Min);
                else if (ranges[right].Max > long.MinValue) max = Math.Min(max, ranges[right].Max - 1);
            }
            if (origin == path[right].Origin)
            {
                if (!truth) max = Math.Min(max, ranges[left].Max);
                else if (ranges[left].Min < long.MaxValue) min = Math.Max(min, ranges[left].Min + 1);
            }
            if (min <= max) return new(min, max);
            break;
        }
        return range;
    }

    // For successful evaluations only, derive a*state + b*index + c.
    // No intermediate checks are removed here. Analyze visits every operation,
    // including intermediate values that can overflow even when the sum fits.
    private readonly record struct Affine(long State, long Index, long Constant, int Field = 0)
    {
        public bool Fixed => State == 0 && Index == 0;
        public Affine Times(long k) => new(checked(State * k), checked(Index * k), checked(Constant * k), Field);
        public Affine? Plus(Affine y)
        {
            if (State != 0 && y.State != 0 && Field != y.Field) return null;
            return new(checked(State + y.State), checked(Index + y.Index), checked(Constant + y.Constant),
                State == 0 ? y.Field : Field);
        }
    }

    private static Affine? Recurrence(Plan body, out Affine?[]? output)
    {
        var forms = new Affine?[body.Steps.Length + 1];
        Affine?[]?[] products = new Affine?[forms.Length][];
        foreach (var step in body.Steps)
        {
            var a = step.Activity;
            try
            {
                var x = a.Inputs.Length > 0 ? forms[a.Inputs[0]] : null;
                var y = a.Inputs.Length > 1 ? forms[a.Inputs[1]] : null;
                if (a.Type.StartsWith("state.", StringComparison.Ordinal))
                {
                    products[a.Id] = a.Name switch
                    {
                        "Parameter" => [.. Enumerable.Range(0, a.Type.Count(c => c == '.'))
                            .Select(i => (Affine?)new Affine(1, 0, 0, i))],
                        "Pack" => [.. a.Inputs.Select(id => forms[id])],
                        "Copy" => products[a.Inputs[0]],
                        "Select" => Merge(products[a.Inputs[1]], products[a.Inputs[2]], static (l, r) => l == r ? l : null),
                        _ => null
                    };
                    continue;
                }
                forms[a.Id] = a.Name switch
                {
                    var op when op.StartsWith("Field.", StringComparison.Ordinal) => products[a.Inputs[0]]?[Field(op)],
                    "Parameter" => a.Id == 1 ? new(1, 0, 0) : new(0, 1, 0),
                    "Const" => new(0, 0, a.Literal!.Value),
                    "Const64" when x is { Fixed: true } hi && y is { Fixed: true } lo =>
                        new(0, 0, CheckedInteger.Apply(a.Name, a.Type, hi.Constant, lo.Constant)),
                    "Copy" or "Widen" or "Narrow" => x,
                    "Require" => y,
                    "Select" when y == forms[a.Inputs[2]] => y,
                    "Recover" when x == y => x,
                    "Add" when y is { } add => x?.Plus(add),
                    "Sub" when y is { } sub => x?.Plus(sub.Times(-1)),
                    "Mul" when x is { Fixed: true } left => y?.Times(left.Constant),
                    "Mul" when y is { Fixed: true } right => x?.Times(right.Constant),
                    _ => null
                };
            }
            catch (OverflowException)
            {
                // Only this coefficient and its consumers lose precision.
                forms[a.Id] = null;
            }
        }
        output = products[body.Result];
        return forms[body.Result];
    }

    // For state + b*i + c the accumulated change after n iterations is
    // b*n*(n-1)/2 + c*n. Its extrema are at the ends or a change of sign
    // in the first difference. Byte inputs instead vary independently in
    // [0,255]. Int128 holds all combinations of Int64 coefficients and
    // n <= 65536, including an endpoint outside the legal state width.
    private static Interval States(Interval seed, Affine change, bool bytes, long first, long last, Interval width)
    {
        Int128 b = change.Index, c = change.Constant;
        Int128 Delta(long n) => b * n * (n - 1) / 2 + c * n;
        Int128 lo, hi;
        if (bytes)
        {
            var least = Int128.Min(c, c + b * 255);
            var most = Int128.Max(c, c + b * 255);
            lo = Int128.Min(first * least, last * least);
            hi = Int128.Max(first * most, last * most);
        }
        else
        {
            lo = Int128.Min(Delta(first), Delta(last));
            hi = Int128.Max(Delta(first), Delta(last));
            Int128 turn = b == 0 ? -1 : -c / b;
            if (turn >= first && turn < last)
            {
                long k = (long)turn;
                lo = Int128.Min(lo, Int128.Min(Delta(k), Delta(k + 1)));
                hi = Int128.Max(hi, Int128.Max(Delta(k), Delta(k + 1)));
            }
        }
        lo = Int128.Max(width.Min, lo + seed.Min);
        hi = Int128.Min(width.Max, hi + seed.Max);
        return lo <= hi ? new((long)lo, (long)hi) : width;
    }

    internal static Interval Full(string type) => type == "bool" ? new(0, 1) : type == "int"
        ? new(int.MinValue, int.MaxValue) : new(long.MinValue, long.MaxValue);

    private static (Int128, Int128) Bounds(string op, Interval x, Interval y)
    {
        Int128 lo = x.Min, hi = x.Max;
        if (op == "Add") return (lo + y.Min, hi + y.Max);
        if (op == "Sub") return (lo - y.Max, hi - y.Min);
        var a = lo * y.Min;
        var b = lo * y.Max;
        var c = hi * y.Min;
        var d = hi * y.Max;
        return (Int128.Min(Int128.Min(a, b), Int128.Min(c, d)),
                Int128.Max(Int128.Max(a, b), Int128.Max(c, d)));
    }
}
