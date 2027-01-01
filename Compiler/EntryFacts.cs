// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;
using Monad.Computation.Frozen;

namespace Monad.Compiler;

/// <summary>Advisory scalar facts for one verified entry package. A fact means
/// every reachable invocation of that body can produce that slot's same value
/// without a fault on its demanded path. It grants no execution permission.</summary>
internal static class EntryFacts
{
    internal static ImmutableDictionary<(string Body, int Slot), int> Constants(
        EntryPackage package, int budget = 200000)
    {
        ArgumentNullException.ThrowIfNull(package);
        if (budget < 0) throw new ArgumentOutOfRangeException(nameof(budget));
        try { return new Analysis(package, budget).Run(); }
        catch (Exhausted) { return ImmutableDictionary<(string, int), int>.Empty; }
    }

    private sealed class Exhausted : Exception;

    private sealed record Value(bool Safe = false, int? Number = null,
        ImmutableArray<Value> Fields = default, byte[]? Bytes = null)
    {
        internal static readonly Value Unknown = new();
        internal static readonly Value Total = new(true);
        internal static Value Numbered(int n) => new(true, n);
        internal static Value Octets(byte[] bytes) => new(true, Bytes: bytes);
        internal static Value Product(ImmutableArray<Value> fields) => new(true, Fields: fields);
    }

    private sealed class Analysis
    {
        private readonly EntryPackage package;
        private readonly Dictionary<string, Plan> bodies;
        private readonly Dictionary<(string Body, int Slot), int?> joined = new();
        private int budget;

        internal Analysis(EntryPackage package, int budget)
        {
            this.package = package;
            this.budget = budget;
            Spend(package.Definitions.Length);
            bodies = package.Definitions.ToDictionary(d => d.Name, d => d.Plan, StringComparer.Ordinal);
        }

        private void Spend(int amount = 1)
        {
            if (budget < amount) throw new Exhausted();
            budget -= amount;
        }

        internal ImmutableDictionary<(string Body, int Slot), int> Run()
        {
            // An export can receive any legal input. Only actual call edges
            // reached from those roots contribute to a private body's join.
            foreach (string root in package.Exports)
            {
                var plan = package.Analyze(root).Plan;
                Invoke(root, [.. plan.Steps.TakeWhile(s => s.Activity.Form == Form.Argument)
                    .Select(_ => Value.Total)], 0);
            }
            return joined.Where(p => p.Value.HasValue)
                .ToImmutableDictionary(p => p.Key, p => p.Value!.Value);
        }

        private Value Invoke(string name, ImmutableArray<Value> arguments, int depth)
        {
            // Model validation admits larger graphs. Keep this optional
            // context-sensitive walk off deep native call stacks.
            if (depth > 128 || !bodies.TryGetValue(name, out var plan)) throw new Exhausted();
            // Reachability allocates a slot bitmap and scans all dependencies.
            // Charge that work before constructing any per-invocation state.
            Spend(1 + plan.Steps.Length + plan.Steps.Sum(step =>
                step.Activity.Inputs.Length + step.Activity.Guards.Length + step.Activity.After.Length +
                (step.Predecessors.IsDefault ? 0 : step.Predecessors.Length)));
            var cells = new Value[plan.Steps.Length + 1];
            var reachable = new bool[cells.Length];
            foreach (int slot in plan.ReachableSlots()) reachable[slot] = true;
            for (int id = 1; id <= plan.Steps.Length; id++)
            {
                if (!reachable[id]) { cells[id] = Value.Unknown; continue; }
                Spend();
                var step = plan.Steps[id - 1];
                var a = step.Activity;
                Value at = Value.Unknown;
                bool impossible = false, permission = true;
                foreach (int signed in a.Guards)
                {
                    var guard = cells[Math.Abs(signed)];
                    if (guard.Safe && guard.Number is { } n)
                    {
                        if ((n != 0) != (signed > 0)) { impossible = true; break; }
                    }
                    else permission = false;
                }
                if (!impossible)
                {
                    permission &= (step.Previous is not int previous || CompletionSafe(cells[previous])) &&
                        (step.Predecessors.IsDefaultOrEmpty || step.Predecessors.All(prior => CompletionSafe(cells[prior]))) &&
                        a.After.All(prior => CompletionSafe(cells[prior]));
                    if (a.Form == Form.Argument)
                    {
                        at = a.Literal is int formal && formal < arguments.Length
                            ? arguments[formal] : Value.Unknown;
                    }
                    else if ((Iteration.StepName(a.Name) ?? ScalarPlan.FoldName(a.Name)) is { } target)
                    {
                        // Include calls made from inside steps. No single
                        // iteration's index, state or captures represent all
                        // visits, and a capture may carry a pending failure.
                        var formals = bodies[target].Steps.TakeWhile(s => s.Activity.Form == Form.Argument);
                        Invoke(target, [.. formals.Select(_ => Value.Unknown)], depth + 1);
                    }
                    else if (a.Name.StartsWith("call.", StringComparison.Ordinal))
                    {
                        // An unresolved guard still denotes a possible call.
                        // Include its actual argument context in the callee join.
                        var actual = a.Inputs.Select(input => cells[input]).ToImmutableArray();
                        var returned = Invoke(a.Name[5..], actual, depth + 1);
                        if (permission && a.Effect == Effect.Pure && actual.All(x => x.Safe)) at = returned;
                    }
                    else if (permission && a.Effect == Effect.Pure) at = Evaluate(plan, a, cells);
                }
                cells[id] = at;
                if (a.Type is "int" or "char" or "bool")
                {
                    var key = (name, id);
                    if (!joined.TryAdd(key, at.Safe ? at.Number : null) &&
                        joined[key] != at.Number)
                        joined[key] = null;
                }
            }
            // All required completion roots must be proven total. A record
            // result stays deferred, so only its demanded fields need values.
            if (plan.Roots.Any(root => !cells[root].Safe)) return Value.Unknown;
            return cells[plan.Result];
        }

        private static bool CompletionSafe(Value value) => value.Safe &&
            (value.Fields.IsDefault || value.Fields.All(CompletionSafe));

        private void ChargeBytes(int count)
        {
            // A constant column is fully validated before its count is used.
            // Bound the work as well as the number of visited model slots.
            Spend(count);
        }

        private Value Evaluate(Plan plan, Activity a, Value[] cells)
        {
            if (a.Form == Form.Constant)
            {
                if (a.Bytes is { } payload && a.Type == "bytes")
                {
                    ChargeBytes(payload.Length);
                    return Value.Octets(payload.ToArray());
                }
                if (a.Literal is int n && a.Type is "int" or "char" or "bool") return Value.Numbered(n);
                return Value.Total;
            }
            if (a.Form == Form.Select)
            {
                var test = cells[a.Inputs[0]];
                return test.Safe && test.Number is int n ? cells[a.Inputs[n == 0 ? 2 : 1]] : Value.Unknown;
            }
            if (a.Form != Form.Apply) return Value.Unknown;
            if (a.Name == "Record")
                return Value.Product(a.Inputs.Select(input => cells[input]).ToImmutableArray());
            if (a.Name.StartsWith("Field.", StringComparison.Ordinal) && a.Inputs.Length == 1 &&
                int.TryParse(a.Name.AsSpan(6), out int offset))
            {
                var owner = cells[a.Inputs[0]];
                if (!owner.Safe || owner.Fields.IsDefault) return Value.Unknown;
                var ownerPort = plan.Steps[a.Inputs[0] - 1].Activity.Type;
                Spend(ownerPort.Length);
                var fields = RecordLayout.Ports(ownerPort).First().Layout.Fields;
                int index = -1;
                for (int i = 0; i < fields.Length; i++)
                    if (fields[i].Offset == offset) { index = i; break; }
                return index >= 0 && index < owner.Fields.Length ? owner.Fields[index] : Value.Unknown;
            }
            if (a.Name == "Copy" && a.Inputs.Length == 1) return cells[a.Inputs[0]];
            if (a.Name == "CastChecked" && a.Inputs.Length == 1 &&
                cells[a.Inputs[0]] is { Safe: true, Number: int cast } &&
                a.Type is "int" or "char" && Integral.Contains(a.Type, cast))
                return Value.Numbered(cast);
            if (ColumnOperation.TryParse(a.Name, out var operation, out var port) &&
                operation == "ColumnCount" && a.Inputs.Length == 1 &&
                cells[a.Inputs[0]] is { Safe: true, Bytes: { } bytes })
            {
                try
                {
                    ChargeBytes(bytes.Length);
                    return Value.Numbered(OwnedColumn.Count(port, bytes));
                }
                catch (InvalidDataException) { return Value.Unknown; }
            }
            if (a.Inputs.Any(input => !cells[input].Safe || cells[input].Number == null))
                return Value.Unknown;
            int[] numbers = [.. a.Inputs.Select(input => cells[input].Number!.Value)];
            try
            {
                int? number = a.Name switch
                {
                    "Truth" when numbers.Length == 1 => numbers[0] != 0 ? 1 : 0,
                    "Flag" when numbers.Length == 1 => numbers[0] != 0 ? 1 : 0,
                    "Not" when numbers.Length == 1 => numbers[0] == 0 ? 1 : 0,
                    "Same" when numbers.Length == 2 => numbers[0] == numbers[1] ? 1 : 0,
                    "Different" when numbers.Length == 2 => numbers[0] != numbers[1] ? 1 : 0,
                    "Greater" when numbers.Length == 2 => numbers[0] > numbers[1] ? 1 : 0,
                    "AtMost" when numbers.Length == 2 => numbers[0] <= numbers[1] ? 1 : 0,
                    "AtLeast" when numbers.Length == 2 => numbers[0] >= numbers[1] ? 1 : 0,
                    "Require" when numbers is [1, var value] => value,
                    "Less" or "Add" or "Sub" or "Mul" or "Div" or "Mod"
                        when numbers.Length == 2 && a.Type == "int" =>
                            checked((int)CheckedInteger.Apply(a.Name, "int", numbers[0], numbers[1])),
                    "Nonzero" when numbers.Length == 1 => numbers[0] == 0 ? 0 : 1,
                    _ => null
                };
                return number is int result && a.Type is "int" or "char" or "bool"
                    ? Value.Numbered(result) : Value.Unknown;
            }
            catch (Exception e) when (e is ArithmeticException or InvalidDataException)
            {
                return Value.Unknown;
            }
        }
    }
}
