// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.Runtime;

namespace Monad.MapExecution;

/// <summary>The host assigns a CLR representation to each domain-specific label.
/// Name, labels and effect are checked ordinally against the serialized declaration.</summary>
public sealed record MapBinding<T, TResult>(string Name, string Input, string Output,
    Func<T, TResult> Apply, Effect Effect = Effect.Pure);

/// <summary>Validate each provider before the map reads any items. The host owns
/// stable inputs, result storage and the truth of its declared effect.</summary>
public static class MapRunner
{
    public static TResult[] Run<T, TResult>(MapPlan plan, IReadOnlyList<T> items,
        MapBinding<T, TResult> binding, int workers, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(binding);
        if (plan.Operation is not { } op || binding.Name != op.Name || binding.Effect != op.Effect ||
            binding.Input != plan.Input || binding.Output != plan.Output || binding.Apply == null ||
            !Matches<T>(binding.Input) || !Matches<TResult>(binding.Output))
            throw new InvalidDataException("Map binding must match the declared name, types and effect.");
        var result = typeof(TResult);
        if (typeof(Task).IsAssignableFrom(result) || result == typeof(ValueTask) ||
            (result.IsGenericType && result.GetGenericTypeDefinition() == typeof(ValueTask<>)))
            throw new InvalidDataException("A map operation must complete synchronously.");
        return CollectionExecution.Map(items, binding.Apply, workers, token);
    }

    private static bool Matches<T>(string type) => type switch
    {
        "int" => typeof(T) == typeof(int),
        "text" => typeof(T) == typeof(string),
        "bytes" => typeof(T) == typeof(byte[]),
        "lines" => typeof(T) == typeof(string[]),
        _ => true
    };

    public static int[] Run(MapPlan plan, IReadOnlyList<int> items, int workers, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.Operation != null) throw new InvalidDataException("Map requires a capability binding.");
        return CollectionExecution.Map(items, value => Evaluate(plan.Item, value), workers, token);
    }

    // Each invocation has private slots. Memoize both executed and skipped nodes.
    internal static int Evaluate(Plan item, int argument, bool checkOverflow = false)
    {
        int length = item.Steps.Length + 1;
        bool small = item.Steps.Length <= Plan.MaxActivities;
        Span<int> values = small ? stackalloc int[length] : new int[length];
        Span<State> states = small ? stackalloc State[length] : new State[length];
        states.Clear();
        var frame = new Frame(item, argument, checkOverflow, values, states);
        if (!small) frame.Demand(item.Result);
        return frame.Value(item.Result);
    }

    private enum State : byte { Pending, Skipped, Ready }

    private readonly ref struct Frame(Plan item, int argument, bool checkOverflow, Span<int> payload, Span<State> status)
    {
        private readonly Span<int> values = payload;
        private readonly Span<State> states = status;

        public int Value(int id)
        {
            if (states[id] == State.Pending)
            {
                if (item.Steps.Length > Plan.MaxActivities)
                    throw new InvalidDataException($"Unresolved map operand {id}.");
                Settle(id);
            }
            return states[id] == State.Ready ? values[id] :
                throw new InvalidDataException($"Skipped map operand {id}.");
        }

        // Resolve deep dependencies on an explicit stack. Execute can then
        // reuse the same operation semantics with every demanded child ready.
        public void Demand(int root)
        {
            var work = new Stack<(int Id, int Guard, int After, int Input)>();
            work.Push((root, 0, 0, 0));
            while (work.TryPop(out var position))
            {
                int id = position.Id;
                var a = item.Steps[id - 1].Activity;
                int child;
                if (position.Guard < a.Guards.Length)
                {
                    int guard = a.Guards[position.Guard];
                    child = Math.Abs(guard);
                    if (states[child] != State.Pending)
                    {
                        if ((Value(child) != 0) != (guard > 0))
                        {
                            states[id] = State.Skipped;
                            continue;
                        }
                        position.Guard++;
                    }
                }
                else if (position.After < a.After.Length)
                    child = a.After[position.After++];
                else if (position.Input < a.Inputs.Length)
                {
                    child = a.Inputs[position.Input++];
                    if (a.Form == Form.Select && position.Input == 2)
                    {
                        child = a.Inputs[Arg(a, 0) != 0 ? 1 : 2];
                        position.Input = a.Inputs.Length;
                    }
                }
                else
                {
                    Execute(id, a);
                    continue;
                }
                work.Push(position);
                if (states[child] == State.Pending) work.Push((child, 0, 0, 0));
            }
        }

        private int Arg(Activity a, int i) => Value(a.Inputs[i]);

        private void Settle(int id)
        {
            if (states[id] != State.Pending) return;
            var a = item.Steps[id - 1].Activity;
            foreach (int guard in a.Guards)
                if ((Value(Math.Abs(guard)) != 0) != (guard > 0))
                {
                    states[id] = State.Skipped;
                    return;
                }
            foreach (int previous in a.After) Settle(previous);
            Execute(id, a);
        }

        private void Execute(int id, Activity a)
        {
            values[id] = a.Name switch
            {
                "Parameter" => argument,
                "Const" => a.Literal!.Value,
                "Select" => Arg(a, 0) != 0 ? Arg(a, 1) : Arg(a, 2),
                "Copy" => Arg(a, 0),
                "Add" when checkOverflow => checked(Arg(a, 0) + Arg(a, 1)),
                "Sub" when checkOverflow => checked(Arg(a, 0) - Arg(a, 1)),
                "Mul" when checkOverflow => checked(Arg(a, 0) * Arg(a, 1)),
                "Div" when checkOverflow && Arg(a, 0) == int.MinValue && Arg(a, 1) == -1 => throw new OverflowException(),
                "Add" => unchecked(Arg(a, 0) + Arg(a, 1)),
                "Sub" => unchecked(Arg(a, 0) - Arg(a, 1)),
                "Mul" => unchecked(Arg(a, 0) * Arg(a, 1)),
                "Div" => Library.Div(Arg(a, 0), Arg(a, 1)),
                "Mod" => Library.Mod(Arg(a, 0), Arg(a, 1)),
                "Less" => Arg(a, 0) < Arg(a, 1) ? 1 : 0,
                // Wrapping changes overflow policy only. Shift counts are always validated.
                "BitAnd" or "BitOr" or "BitXor" or "Shl" or "Shr" or "Ushr" or
                "RotateLeft" or "RotateRight" =>
                    checked((int)CheckedInteger.Apply(a.Name, "int", Arg(a, 0), Arg(a, 1))),
                _ => throw new InvalidDataException($"Unknown map operation {a.Name}.")
            };
            states[id] = State.Ready;
        }
    }
}
