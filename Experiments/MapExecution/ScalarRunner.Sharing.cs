// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.MapExecution;

public static partial class ScalarRunner
{
    // Two sites can occupy separate frames or run in one parent frame.
    // Caller slots select cells even when both sites use the same step.
    private sealed class PairSite(Activity call, Plan step)
    {
        internal Activity Call => call;
        internal Plan Step => step;
        internal SharedPrimitive?[]? Cells { get; private set; }
        internal void Bind(int slot, SharedPrimitive cell) =>
            (Cells ??= new SharedPrimitive?[step.Steps.Length + 1])[slot] = cell;
    }

    private sealed class PairSession(PairSite first, CancellationToken stop, IterationOptions? options,
        PairSite? second = null) : IterationSession(stop, options)
    {
        internal SharedPrimitive?[]? Parents { get; set; }
        internal SharedPrimitive?[]? Matches(int callerSlot) =>
            callerSlot == first.Call.Id ? first.Cells : callerSlot == second?.Call.Id ? second.Cells : null;
    }

    // Walk backwards from each loop's inputs through the verified parent
    // DAG. A node used by both is already one source binding. Its children
    // can be shared even if the loops capture different intermediate nodes.
    private static SharedPrimitive?[]? MatchParents(Plan root, PairSite left, PairSite right)
    {
        Span<byte> users = stackalloc byte[root.Steps.Length + 1];
        users.Clear();
        foreach (int id in left.Call.Inputs) users[id] |= 1;
        foreach (int id in right.Call.Inputs) users[id] |= 2;
        SharedPrimitive?[]? cells = null;
        for (int i = root.Steps.Length; i > 0; i--)
        {
            // A rebased consumer does not traverse its producer's inputs.
            if (users[i] == 0 || i == left.Call.Id) continue;
            var a = root.Steps[i - 1].Activity;
            foreach (int id in a.Inputs) users[id] |= users[i];
            if (users[i] == 3 && Arithmetic(a))
                (cells ??= new SharedPrimitive?[users.Length])[i] = new();
        }
        return cells;
    }

    // The identities are local to this invocation of one verified program.
    // Field.n means exactly one projection of its sole flat, owned parameter.
    // Zero is reserved for unknown or varying dependencies. Interning integer
    // child keys keeps even a diamond-shaped graph bounded by the slot count.
    private readonly record struct ExpressionKey(Form Form, string Type, string Operation,
        int? Literal, int Left = 0, int Right = 0);

    private static void MatchExpressions(ScalarPlan program, PairSite left, PairSite right)
    {
        var keys = new Dictionary<ExpressionKey, int>();
        int Intern(ExpressionKey key)
        {
            if (!keys.TryGetValue(key, out int id)) keys.Add(key, id = keys.Count + 1);
            return id;
        }

        var captures = new int[program.Body.Steps.Length + 1];
        foreach (var row in program.Body.Steps)
        {
            var a = row.Activity;
            if (a.Type == "int" && Plain(a) && (a.Form == Form.Constant ||
                a.Name.StartsWith("Field.", StringComparison.Ordinal) && a.Inputs is [1]))
                captures[a.Id] = Intern(new(a.Form, a.Type, a.Name, a.Literal));
            // A guarded forwarding copy preserves the field identity on
            // success. Its guard and the operand still run before lookup.
            else if (a is { Form: Form.Apply, Type: "int", Name: "Copy", Effect: Effect.Pure } && a.After.IsEmpty)
                captures[a.Id] = captures[a.Inputs[0]];
        }

        // Pair occurrences one to one. Two equal expressions in a single
        // step keep their separate sites, controls and visit-local accounting.
        var available = new Dictionary<int, Queue<int>>();
        Scan(left, collect: true);
        Scan(right, collect: false);

        void Scan(PairSite lane, bool collect)
        {
            var shape = Shape(lane.Step);
            var ids = new int[shape.Cells.Length];
            foreach (var row in lane.Step.Steps)
            {
                var a = row.Activity;
                // Compare values only. Each lane still tests its own guards
                // and demands its operands before consulting a shared cell.
                if (a.Type != "int" || a.Effect != Effect.Pure || !a.After.IsEmpty) continue;
                if (a.Form == Form.Argument)
                {
                    if (a.Id > 2) ids[a.Id] = captures[lane.Call.Inputs[a.Id - 1]];
                    continue;
                }
                if (a.Form == Form.Constant)
                {
                    ids[a.Id] = Intern(new(a.Form, a.Type, a.Name, a.Literal));
                    continue;
                }
                if (a.Name == "Copy")
                {
                    ids[a.Id] = ids[a.Inputs[0]];
                    continue;
                }
                if (shape.Cells[a.Id] == 0 || !Arithmetic(a)) continue;
                int x = ids[a.Inputs[0]], y = ids[a.Inputs[1]];
                if (x == 0 || y == 0) continue;
                int key = Intern(new(a.Form, a.Type, a.Name, null, x, y));
                ids[a.Id] = key;
                if (collect)
                {
                    if (!available.TryGetValue(key, out var sites)) available.Add(key, sites = new());
                    sites.Enqueue(a.Id);
                }
                else if (available.TryGetValue(key, out var matches) && matches.TryDequeue(out int other))
                {
                    var cell = new SharedPrimitive();
                    left.Bind(other, cell);
                    right.Bind(a.Id, cell);
                }
            }
        }
    }

    private sealed class SharedPrimitive
    {
        private readonly Lock gate = new();
        private object? value;

        // Both callers arrive with all operands settled. The first actual
        // demand computes under the lock. No recursive demand, observer,
        // scheduler call or dependency on an absent worker inside the lock.
        internal object Apply(Activity a, object x, object y, PairSession session, PrimitiveCounts? counts)
        {
            lock (gate)
            {
                session.Check();
                if (value != null)
                {
                    if (counts != null)
                    {
                        counts.Hits[a.Id]++;
                        counts.PairHits[a.Id]++;
                    }
                    return value;
                }
                if (counts != null) counts.Executions[a.Id]++;
                value = Primitive(a, x, y, null, session);
                return value;
            }
        }
    }
}
