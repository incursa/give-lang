// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using Monad.Computation;
using Monad.MapExecution;
using static Monad.Compiler.SafetyIntervals;

namespace Monad.Compiler;

/// <summary>Inclusive signed bounds. Boolean fields use 0 and 1.</summary>
public readonly record struct SafetyRange(int Low, int High);

/// <summary>Slots are one-based in the requested scalar main. TestSpan identifies
/// the predicate producer, which may differ from the selecting expression.</summary>
public sealed record SafetyGuard(int Slot, TextSpan Span, string Operation, int Test, TextSpan TestSpan, bool Outcome);

/// <summary>Only the first GuardCount decisions preceded this operation.</summary>
public sealed record DivisionVisit(int Slot, int GuardCount, SafetyRange Dividend, SafetyRange Divisor);

/// <summary>Partition is a zero-based index into the report's cover.</summary>
public sealed record SafetyWitness(int Partition, ImmutableArray<int> Inputs, int Slot, TextSpan Span, ScalarFailure Failure);

public sealed record SafetyPartition(ImmutableArray<SafetyRange> Box, ImmutableArray<SafetyGuard> Guards,
    ImmutableArray<DivisionVisit> Visits, SafetyWitness? FirstFailure);

public enum SafetyVerdict { Unknown, Proved, Witness }

/// <summary>Proved excludes just this hazard when the division is reached.
/// A suggestion describes operand values. It is never an entry requirement.</summary>
public sealed record DivisionCondition(ScalarFailure Hazard, string Suggestion, SafetyVerdict Verdict, SafetyWitness? Witness);

public sealed record DivisionSite(int Slot, TextSpan Span, int DividendSlot, TextSpan DividendSpan,
    int DivisorSlot, TextSpan DivisorSpan, bool Demanded, DivisionCondition Zero, DivisionCondition Overflow);

/// <summary>A complete cover includes rejected calls and undemanded paths.
/// On unknown, no partial cover or discharged condition is published.</summary>
public sealed record DivisionReport(ImmutableArray<SafetyRange> Domain, ImmutableArray<DivisionSite> Sites,
    ImmutableArray<SafetyPartition> Cover, string? UnknownReason);

/// <summary>Optional, read-only suggestions for a bound Give scalar main.
/// Use the plan and source locations from the same compiler snapshot.</summary>
public static class GiveSafety
{
    /// <summary>Supply one explicit box in declaration order, empty only for
    /// nullary main. The budget bounds analysis work, never runtime behavior.</summary>
    public static DivisionReport Divisions(GiveAnalysis main, ImmutableArray<SafetyRange> domain, int budget = 50000)
    {
        ArgumentNullException.ThrowIfNull(main);
        if (budget is < 0 or > 500000) return new(domain, [], [], "Invalid analysis budget.");
        if (main.Scalar is not { } plan || main.Diagnostics.IsDefault || !main.Diagnostics.IsEmpty ||
            !main.Locations.TryGetValue("main", out var spans) || spans.IsDefault || spans.Length != plan.Body.Steps.Length)
            return new(domain, [], [], "Expected a checked scalar main with complete source locations.");
        try { return new Query(plan, spans, budget).Check(domain); }
        catch (Unknown error) { return new(domain, [], [], error.Message); }
    }

    private sealed class Query(ScalarPlan plan, ImmutableArray<TextSpan> spans, int budget)
    {
        private readonly List<SafetyGuard> guards = [];
        private readonly List<DivisionVisit> visits = [];
        private readonly Value?[] cache = new Value?[plan.Body.Steps.Length + 1];
        private readonly HashSet<int> skipped = [];
        private int replayCost;

        private void Spend(int amount = 1)
        {
            if (amount > budget) throw new Unknown("Analysis budget exhausted.");
            budget -= amount;
        }

        public DivisionReport Check(ImmutableArray<SafetyRange> domain)
        {
            var body = plan.Body;
            if (!plan.Functions.IsEmpty || body.Roots is not [var root] || root != body.Result ||
                plan.InputLayout?.Nested == true)
                throw new Unknown("Expected one pure scalar root without loops or nested records.");
            ImmutableArray<string> types = plan.InputLayout?.Leaves ?? (plan.Input is { } type ? [type] : []);
            if (domain.IsDefault || domain.Length != types.Length || domain.Length > 16)
                throw new Unknown("Expected an explicit range per input, up to 16 inputs.");
            for (int i = 0; i < domain.Length; i++)
            {
                var range = domain[i];
                if (range.Low > range.High || types[i] is not ("bool" or "int") ||
                    types[i] == "bool" && (range.Low < 0 || range.High > 1))
                    throw new Unknown($"Invalid or unsupported domain at input {i}.");
            }

            var sites = new List<Activity>();
            var locations = new HashSet<TextSpan>();
            foreach (var step in body.Steps)
            {
                var a = step.Activity;
                int cost = 1 + a.Inputs.Length + a.Guards.Length + a.After.Length;
                Spend(cost);
                replayCost += cost;
                bool field = plan.InputLayout != null && a.Inputs is [1] && a.Name.StartsWith("Field.", StringComparison.Ordinal);
                if (a.Effect != Effect.Pure || step.Previous != null || !step.Predecessors.IsDefault ||
                    !(a.Type is "int" or "bool" || a.Id == 1 && plan.InputLayout != null) ||
                    !(field || a.Name is "Parameter" or "Const" or "Copy" or "Truth" or "Flag" or "Nonzero" or "Not"
                        or "Select" or "Require" or "Same" or "Different" or "Less" or "AtMost" or "Greater"
                        or "AtLeast" or "Add" or "Sub" or "Div"))
                    throw new Unknown($"Unsupported operation at slot {a.Id} ({a.Name}).");
                if (spans[a.Id - 1].Length == 0) throw new Unknown($"Missing source span at slot {a.Id}.");
                if (a.Name != "Div") continue;
                if (!locations.Add(spans[a.Id - 1])) throw new Unknown("Ambiguous division source span.");
                sites.Add(a);
            }
            if (sites.Count == 0) return new(domain, [], [], null);

            var pending = new Stack<ImmutableArray<SafetyRange>>();
            var cover = ImmutableArray.CreateBuilder<SafetyPartition>();
            var witnesses = new Dictionary<(int, ScalarFailure), SafetyWitness>();
            var demanded = new HashSet<int>();
            pending.Push(domain);
            while (pending.TryPop(out var box))
            {
                Spend(cache.Length + box.Length);
                Array.Clear(cache);
                guards.Clear();
                skipped.Clear();
                visits.Clear();
                SafetyWitness? witness = null;
                try { _ = Demand(body.Result, box, 0) ?? throw new Unknown("Skipped result."); }
                catch (Split cut)
                {
                    Spend(3 * box.Length);
                    Partition(pending, box, cut);
                    continue;
                }
                catch (Fault fault)
                {
                    witness = Replay(box, types, cover.Count, fault);
                    witnesses.TryAdd((fault.Slot, fault.Failure), witness);
                }
                foreach (var visit in visits) demanded.Add(visit.Slot);
                cover.Add(new(box, [.. guards], [.. visits], witness));
            }
            return new(domain, [.. sites.Select(Site)], cover.ToImmutable(), null);

            DivisionSite Site(Activity a)
            {
                DivisionCondition Condition(ScalarFailure kind, string suggestion) =>
                    witnesses.TryGetValue((a.Id, kind), out var found)
                        ? new(kind, suggestion, SafetyVerdict.Witness, found)
                        : new(kind, suggestion, SafetyVerdict.Proved, null);
                int x = a.Inputs[0], y = a.Inputs[1];
                return new(a.Id, spans[a.Id - 1], x, spans[x - 1], y, spans[y - 1], demanded.Contains(a.Id),
                    Condition(ScalarFailure.DivisionByZero, "divisor != 0"),
                    Condition(ScalarFailure.Overflow, "dividend != (-2147483647 - 1) || divisor != -1"));
            }
        }

        private SafetyWitness Replay(ImmutableArray<SafetyRange> box, ImmutableArray<string> types, int partition, Fault fault)
        {
            Spend(replayCost + box.Length);
            ImmutableArray<int> point = [.. box.Select(x => x.Low)];
            object Argument(int i) => types[i] == "bool" ? (object)(point[i] == 1) : point[i];
            object? input = plan.InputLayout is { } layout
                ? new PublishedRecord(layout.Name, layout.Fields.ToDictionary(f => f.Name, f => Argument(f.Offset)))
                : point.IsEmpty ? null : Argument(0);
            // Both the kind and introducing slot must come from the same
            // execution with every dynamic check enabled.
            var trace = ScalarRunner.TraceChecked(plan, input);
            if (!trace.Truncated && trace.Failure == fault.Failure &&
                trace.Events.FirstOrDefault(e => e.Phase == "fault")?.Slot == fault.Slot)
                return new(partition, point, fault.Slot, spans[fault.Slot - 1], fault.Failure);
            throw new Unknown("Checked replay disagreed with the predicted failure or location.");
        }

        private Value? Demand(int slot, ImmutableArray<SafetyRange> box, int depth)
        {
            Spend();
            if (depth > 128) throw new Unknown("Demand depth exceeded.");
            if (skipped.Contains(slot)) return null;
            if (cache[slot] is { } saved) return saved;
            var a = plan.Body.Steps[slot - 1].Activity;
            Value Read(int id) => Demand(id, box, depth + 1) ?? throw new Unknown("Skipped value dependency.");
            Value Input(int i) => new(box[i].Low, box[i].High, i);
            bool Test(int id, string operation)
            {
                bool outcome = Truth(Read(id));
                guards.Add(new(slot, spans[slot - 1], operation, id, spans[id - 1], outcome));
                return outcome;
            }
            foreach (int guard in a.Guards)
                if (Test(Math.Abs(guard), "Guard") != (guard > 0))
                {
                    skipped.Add(slot);
                    return null;
                }
            // After requires settlement. A skipped arm settles successfully
            // but can never satisfy a value dependency.
            foreach (int predecessor in a.After) Demand(predecessor, box, depth + 1);
            var ids = a.Inputs;
            Value BinaryResult()
            {
                var x = Read(ids[0]);
                var y = Read(ids[1]);
                if (a.Name == "Div") visits.Add(new(a.Id, guards.Count, x.Bounds, y.Bounds));
                return Binary(a, x, y, useInputAliases: true);
            }
            Value result = a.Name switch
            {
                "Parameter" => Input(0),
                "Const" => Value.Point(a.Literal!.Value),
                "Copy" or "Flag" => Read(ids[0]),
                "Truth" or "Nonzero" => Bit(Truth(Read(ids[0]))),
                "Not" => Bit(!Truth(Read(ids[0]))),
                "Select" => Read(ids[Test(ids[0], a.Name) ? 1 : 2]),
                "Require" => Test(ids[0], a.Name) ? Read(ids[1]) : throw new Fault(slot, ScalarFailure.Contract),
                var name when name.StartsWith("Field.", StringComparison.Ordinal) =>
                    Input(int.Parse(name.AsSpan(6), CultureInfo.InvariantCulture)),
                _ => BinaryResult()
            };
            cache[slot] = result;
            return result;
        }
    }
}
