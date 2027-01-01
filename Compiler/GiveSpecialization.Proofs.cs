// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.Computation.Proofs;

namespace Monad.Compiler;

public static partial class GiveSpecialization
{
    /// <summary>Apply ordinary specialization, then use checked library rules where
    /// their premises hold in every caller. No evidence survives in the executable.</summary>
    public static EntryPackage Apply(EntryPackage package, ProofModel proofs)
    {
        ArgumentNullException.ThrowIfNull(proofs);
        // Validate a detached model, including inert lemmas and unused rules.
        // Application consults only this invocation's verified declarations.
        var snapshot = ProofModel.Read(proofs.Write());
        ProofChecker.Check(snapshot);
        var rules = snapshot.Theorems.Where(t => t.Rewrite == "forward").ToImmutableArray();
        var baseline = Apply(package);
        if (baseline.Library != null || rules.IsEmpty) return baseline;
        try
        {
            var search = new RuleSearch(rules);
            var current = baseline;
            for (int pass = 0; pass < 8; pass++)
            {
                var next = search.Rewrite(current);
                // All plans can fit separately while the combined deployment
                // grows past its encoding limit. Check only the final candidate.
                if (ReferenceEquals(next, current))
                    return ReferenceEquals(current, baseline) || current.TryWrite(out _) ? current : baseline;
                current = Apply(next);
            }
        }
        catch (ProofLimit) { }
        // A resource limit or lack of convergence never authorizes a partial rewrite.
        return baseline;
    }

    private sealed class ProofLimit : Exception;

    // A range describes successful results only. It can justify a bounds fact,
    // never removal of a producer. Erasing an operand additionally requires
    // a closed literal or inert projections of that literal.
    private readonly record struct Interval(int Min, int Max)
    {
        internal static readonly Interval Any = new(int.MinValue, int.MaxValue);
        internal static Interval Join(Interval x, Interval y) =>
            new(Math.Min(x.Min, y.Min), Math.Max(x.Max, y.Max));

        internal static Interval Checked(long min, long max) =>
            min > int.MaxValue || max < int.MinValue || min > max ? Any :
                new((int)Math.Max(int.MinValue, min), (int)Math.Min(int.MaxValue, max));
    }

    private sealed record Fact(Interval Range, bool Inert = false, ByteConstant? Literal = null,
        ImmutableArray<Fact> Fields = default)
    {
        internal static readonly Fact Unknown = new(Interval.Any);
        internal static Fact Constant(int value) => new(new(value, value), true);
    }

    private sealed record Column(int[] Rows, Interval Values)
    {
        internal int Count => Rows.Length;
    }

    private sealed record Replacement(ProofTerm Expression, Dictionary<string, int> Inputs);

    private sealed partial class RuleSearch(ImmutableArray<ProofTheorem> rules)
    {
        private int fuel = 2_000_000, bytes = 2 << 20;
        private readonly Dictionary<ByteConstant, Column?> physical = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<ByteConstant, Column?> contents = new();
        private readonly Dictionary<(string Name, int Id), Replacement?> uses = new();
        private Dictionary<string, Plan> bodies = new(StringComparer.Ordinal);
        private HashSet<string> locked = new(StringComparer.Ordinal);

        private void Spend(int cost = 1)
        {
            if (cost > fuel) throw new ProofLimit();
            fuel -= cost;
        }

        // Decode only validated, immutable literals. The successful-result
        // envelope can constrain an address, but cannot erase its computation.
        private Column? Inspect(ByteConstant? data)
        {
            if (data == null) return null;
            if (physical.TryGetValue(data, out var seen)) return seen;
            if (data.Length > bytes) throw new ProofLimit();
            bytes -= data.Length;
            if (!contents.TryGetValue(data, out var column))
            {
                Spend(data.Length / sizeof(int));
                try
                {
                    int[] values = OwnedColumn.ReadInt32(data);
                    column = new(values, values.Length == 0 ? Interval.Any : new(values.Min(), values.Max()));
                }
                catch (InvalidDataException) { column = null; }
                contents.Add(data, column);
            }
            physical.Add(data, column);
            return column;
        }

        internal EntryPackage Rewrite(EntryPackage package)
        {
            Spend(package.Definitions.Length);
            uses.Clear();
            bodies = package.Definitions.ToDictionary(d => d.Name, d => d.Plan, StringComparer.Ordinal);
            locked = Protected(package);
            foreach (string root in package.Exports) Invoke(root, [], 0);
            if (!uses.Values.Any(r => r != null)) return package;
            return Rebuild(package, RewriteBody);
        }

        private Plan RewriteBody(string name, Plan plan)
        {
            if (!plan.Steps.Any(s => uses.GetValueOrDefault((name, s.Activity.Id)) != null)) return plan;
            var ids = new int[plan.Steps.Length + 1];
            var output = new List<Activity>();
            foreach (var step in plan.Steps)
            {
                var a = step.Activity;
                ImmutableArray<int> guards = [.. a.Guards.Select(g => Math.Sign(g) * ids[Math.Abs(g)])];
                if (uses.GetValueOrDefault((name, a.Id)) is not { } change)
                {
                    ids[a.Id] = output.Count + 1;
                    output.Add(a with { Id = ids[a.Id], Inputs = [.. a.Inputs.Select(id => ids[id])], Guards = guards });
                    continue;
                }

                int Emit(ProofTerm term, bool root = false)
                {
                    Spend();
                    // Share existing argument producers. A guarded copy at
                    // the old demand point keeps a failing index observable.
                    if (term.Op == "Var")
                    {
                        int id = ids[change.Inputs[term.Name!]];
                        if (!root) return id;
                        output.Add(new(output.Count + 1, Form.Apply, "Copy", "int", [id], guards, []));
                    }
                    else if (term.Op == "Const")
                        output.Add(new(output.Count + 1, Form.Constant, "Const", "int", [], guards, [], Literal: term.Number));
                    else
                    {
                        int left = Emit(term.Args[0]), right = Emit(term.Args[1]);
                        output.Add(new(output.Count + 1, Form.Apply, term.Op, "int", [left, right], guards, []));
                    }
                    return output.Count;
                }
                ids[a.Id] = Emit(change.Expression, root: true);
            }
            // A replacement may expand to several operations while making the
            // original column unreachable. Keep only live cells.
            var activities = output.ToArray();
            int result = ids[plan.Result];
            var live = Live(activities, result, null, int.MaxValue);
            return Compact(activities, result, live: live);
        }

        private Fact Invoke(string name, ImmutableArray<Fact> actuals, int depth)
        {
            if (locked.Contains(name)) return Fact.Unknown;
            if (depth > 128 || !bodies.TryGetValue(name, out var plan)) throw new ProofLimit();
            Spend(1 + plan.Steps.Length);
            var cells = new Fact[plan.Steps.Length + 1];
            foreach (var step in plan.Steps)
            {
                var a = step.Activity;
                Spend(1 + a.Inputs.Length + a.Guards.Length);
                if (step.Previous != null || !step.Predecessors.IsDefaultOrEmpty || a.Resource != null)
                    throw new ProofLimit();
                if (a.Form == Form.Argument)
                {
                    cells[a.Id] = a.Literal is int p && p >= 0 && p < actuals.Length ? actuals[p] : Fact.Unknown;
                    continue;
                }
                // Walk even dormant calls. Steps have a changing accumulator,
                // index and captures. Treat all of them as unknown at entry.
                if ((Iteration.StepName(a.Name) ?? ScalarPlan.FoldName(a.Name)) is { } child)
                {
                    Invoke(child, [], depth + 1);
                    cells[a.Id] = Fact.Unknown;
                    continue;
                }
                if (a.Name.StartsWith("call.", StringComparison.Ordinal))
                {
                    ImmutableArray<Fact> inputs = [.. a.Inputs.Select(id => cells[id])];
                    var result = Invoke(a.Name[5..], inputs, depth + 1);
                    cells[a.Id] = inputs.All(x => x.Inert) ? result : new(result.Range);
                    continue;
                }
                cells[a.Id] = Infer(plan, a, cells);
                if (a is not { Form: Form.Apply, Type: "int", Inputs.Length: 2 }) continue;
                var key = (name, a.Id);
                if (uses.TryGetValue(key, out var prior) && prior == null) continue;
                Replacement? replacement = null;
                foreach (var theorem in rules)
                {
                    Spend();
                    if (TryApply(theorem, plan, a, cells) is not { } next) continue;
                    replacement = next;
                    break;
                }
                // The same site must admit the same substitution in every
                // context. Never use the first caller to specialize a peer.
                if (!uses.TryAdd(key, replacement) && !ReferenceEquals(prior?.Expression, replacement?.Expression))
                    uses[key] = null;
            }
            return cells[plan.Result];
        }

        private Fact Infer(Plan plan, Activity a, Fact[] cells)
        {
            Fact Input(int i) => cells[a.Inputs[i]];
            if (a.Form == Form.Constant)
            {
                if (a.Type == "bytes" && a.Bytes is { } bytes) return new(Interval.Any, true, bytes);
                return a.Type == "int" && a.Literal is int n ? Fact.Constant(n) : new(Interval.Any, true);
            }
            if (a.Form == Form.Select) return new(Interval.Join(Input(1).Range, Input(2).Range));
            if (a.Form != Form.Apply) return Fact.Unknown;
            if (a.Name == "Copy" && a.Inputs.Length == 1) return Input(0);
            if (a.Name == "Record" && a.Inputs.All(i => cells[i].Inert))
                return new(Interval.Any, true, Fields: [.. a.Inputs.Select(i => cells[i])]);
            if (a.Name.StartsWith("Field.", StringComparison.Ordinal) && a.Inputs.Length == 1 &&
                !Input(0).Fields.IsDefault)
            {
                string port = plan.Steps[a.Inputs[0] - 1].Activity.Type;
                Spend(port.Length);
                var fields = RecordLayout.Ports(port).First().Layout.Fields;
                int offset = int.Parse(a.Name.AsSpan(6), CultureInfo.InvariantCulture);
                for (int i = 0; i < fields.Length; i++)
                    if (fields[i].Offset == offset && i < Input(0).Fields.Length) return Input(0).Fields[i];
            }
            if (a.Type != "int") return Fact.Unknown;
            if (a.Name == "ColumnGet.int" && Inspect(Input(0).Literal) is { } column)
                return new(column.Values);
            if (a.Name == "ColumnCount.int" && Inspect(Input(0).Literal) is { } count)
                return new(new(count.Count, count.Count));
            if (a.Inputs.Length == 2)
            {
                var left = Input(0).Range;
                var right = Input(1).Range;
                if (a.Name == "Require") return new(right);
                if (a.Name == "Sub") return new(Interval.Checked((long)left.Min - right.Max, (long)left.Max - right.Min));
                if (a.Name == "Add") return new(Interval.Checked((long)left.Min + right.Min, (long)left.Max + right.Max));
            }
            return Fact.Unknown;
        }

        // Narrow only on comparisons of this very producer. A similarly
        // spelled or equal-looking expression may have different obligations.
        private Interval OnDemand(Plan plan, Activity read, Fact[] cells, int id)
        {
            var range = cells[id].Range;
            long lo = range.Min, hi = range.Max;
            // Work backwards only through truth-preserving conversions,
            // negation and a selection whose other arm cannot have produced
            // the observed truth value. This covers early returns and the
            // demanded halves of && and || without assuming both arms ran.
            int TruthSource(int signed)
            {
                while (true)
                {
                    Spend();
                    var test = plan.Steps[Math.Abs(signed) - 1].Activity;
                    if (test.Form != Form.Apply || test.Inputs.Length != 1 ||
                        test.Name is not ("Truth" or "Flag" or "Copy" or "Not")) return signed;
                    signed = (signed > 0) != (test.Name == "Not") ? test.Inputs[0] : -test.Inputs[0];
                }
            }

            bool Excluded(int signed, int condition)
            {
                int source = TruthSource(signed);
                if (source == -condition) return true;
                var values = cells[Math.Abs(source)].Range;
                return source > 0 ? values is { Min: 0, Max: 0 } : values.Min > 0 || values.Max < 0;
            }

            var pending = new Stack<int>(read.Guards);
            var seen = new HashSet<int>();
            while (pending.TryPop(out int assumption))
            {
                int signed = TruthSource(assumption);
                if (!seen.Add(signed)) continue;
                bool positive = signed > 0;
                var guard = plan.Steps[Math.Abs(signed) - 1].Activity;
                if (guard.Form == Form.Select)
                {
                    int condition = TruthSource(guard.Inputs[0]);
                    int yes = positive ? guard.Inputs[1] : -guard.Inputs[1];
                    int no = positive ? guard.Inputs[2] : -guard.Inputs[2];
                    bool skipYes = Excluded(yes, condition);
                    bool skipNo = Excluded(no, -condition);
                    if (skipYes != skipNo)
                    {
                        pending.Push(skipYes ? -condition : condition);
                        pending.Push(skipYes ? no : yes);
                    }
                    continue;
                }
                if (guard.Form != Form.Apply || guard.Inputs is not [int a, int b] ||
                    plan.Steps[a - 1].Activity.Type != "int" || plan.Steps[b - 1].Activity.Type != "int" ||
                    a != id && b != id) continue;
                var side = cells[a == id ? b : a].Range;
                if (side.Min != side.Max) continue;
                long limit = side.Min;
                bool reversed = b == id;
                switch (guard.Name, positive)
                {
                    case ("Less", true) or ("AtLeast", false):
                        if (reversed) lo = Math.Max(lo, limit + 1); else hi = Math.Min(hi, limit - 1);
                        break;
                    case ("Greater", true) or ("AtMost", false):
                        if (reversed) hi = Math.Min(hi, limit - 1); else lo = Math.Max(lo, limit + 1);
                        break;
                    case ("AtMost", true) or ("Greater", false):
                        if (reversed) lo = Math.Max(lo, limit); else hi = Math.Min(hi, limit);
                        break;
                    case ("AtLeast", true) or ("Less", false):
                        if (reversed) hi = Math.Min(hi, limit); else lo = Math.Max(lo, limit);
                        break;
                    case ("Same", true) or ("Different", false):
                        lo = Math.Max(lo, limit);
                        hi = Math.Min(hi, limit);
                        break;
                }
            }
            return Interval.Checked(lo, hi);
        }
    }
}
