// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using Monad.Computation;

namespace Monad.MapExecution;

/// <summary>Static input dependencies and observed work for one strict operation.
/// RequiredFields includes control and ordering dependencies. Executions counts
/// attempts, including faults. Reuses counts only successful cross-call hits.</summary>
public sealed record ScalarWork(int Slot, string Operation, ImmutableArray<string> ValueFields,
    ImmutableArray<string> RequiredFields, bool Eligible, long Executions, long Reuses);

/// <summary>A single-worker binding for checked numeric computations. Supply
/// immutable input fields once, then exactly the remaining fields on each call.
/// Dropping this object releases the snapshot and all retained successes.</summary>
public sealed class ScalarBinding
{
    internal ScalarPlan Program { get; }
    private readonly Dictionary<string, RecordLayout.Field> fields;
    private readonly object[] snapshot;
    private readonly Work?[] slots;
    private int busy;

    private sealed class Work(ulong values, ulong required, bool eligible)
    {
        public readonly ulong Values = values, Required = required;
        public readonly bool Eligible = eligible;
        public long Executions, Reuses;
        public bool Ready;
        public long Number;
    }

    public ScalarBinding(ScalarPlan program, IReadOnlyDictionary<string, object> fixedFields)
    {
        ArgumentNullException.ThrowIfNull(program);
        static bool Number(string type) => type is "int" or "long" or "bool";
        if (program.InputLayout is not { Nested: false, Fields.Length: <= 64 } layout ||
            !layout.Leaves.All(Number) || !program.Functions.IsEmpty || program.Body.Roots.Length != 1 ||
            program.Body.Steps.Any(s => s.Activity.Effect != Effect.Pure ||
                s.Activity.Id != 1 && !Number(s.Activity.Type)))
            throw new NotSupportedException("Expected a pure, single-body scalar plan with a flat record of up to 64 int, long or bool fields and numeric or Boolean operations.");

        Program = program;
        fields = layout.Fields.ToDictionary(f => f.Name, StringComparer.Ordinal);
        snapshot = new object[fields.Count];
        Fill(snapshot, fixedFields);
        ulong bound = 0;
        for (int i = 0; i < snapshot.Length; i++)
            if (snapshot[i] != null) bound |= 1UL << i;
        slots = new Work?[program.Body.Steps.Length + 1];
        Analyze(bound);
    }

    // The verified activities are topological. Track two different questions:
    // what can change a successful value, and what can affect its completion?
    // A per-call guard on both operands of a division need not change the
    // quotient. Recovery, in contrast, can turn a prerequisite fault into data.
    private void Analyze(ulong bound)
    {
        var values = new ulong[slots.Length];
        var required = new ulong[slots.Length];
        foreach (var step in Program.Body.Steps)
        {
            var a = step.Activity;
            ulong data = 0, needs = 0;
            foreach (int id in a.Inputs)
            {
                data |= values[id];
                needs |= required[id];
            }
            if (a.Name.StartsWith("Field.", StringComparison.Ordinal))
            {
                // This profile has no other record producer.
                data = 1UL << int.Parse(a.Name.AsSpan(6), CultureInfo.InvariantCulture);
                needs = data;
            }
            if (a.Name is "Recover" or "FailureCode" or "ValueOrDefault")
                data = needs;
            foreach (int g in a.Guards) needs |= required[Math.Abs(g)];
            foreach (int id in a.After) needs |= required[id];
            values[a.Id] = data;
            required[a.Id] = needs;
            if (a.Form == Form.Apply && a.Name is not ("Copy" or "Require" or "Recover" or
                    "FailureCode" or "ValueOrDefault" or "OptionalValue") &&
                !a.Name.StartsWith("Field.", StringComparison.Ordinal))
                slots[a.Id] = new(data, needs, (data & ~bound) == 0);
        }
    }

    private void Fill(object[] cells, IReadOnlyDictionary<string, object> supplied)
    {
        ArgumentNullException.ThrowIfNull(supplied);
        foreach (var (name, value) in supplied)
        {
            if (name == null || !fields.TryGetValue(name, out var field) || cells[field.Offset] != null)
                throw new InvalidDataException($"Unexpected or repeated input field '{name}'.");
            cells[field.Offset] = ScalarRunner.OwnedArgument(field.Type, value);
        }
    }

    private void Enter()
    {
        if (Interlocked.Exchange(ref busy, 1) != 0)
            throw new InvalidOperationException("A scalar binding supports one operation at a time.");
    }

    public object RunChecked(IReadOnlyDictionary<string, object> inputs) =>
        Run(inputs, ScalarRunner.RunBound);

    /// <summary>Run one call on this binding, recording the checked path and
    /// failure. Compare Inspect snapshots to distinguish work from hits.</summary>
    public ScalarReplay TraceChecked(IReadOnlyDictionary<string, object> inputs) =>
        Run(inputs, ScalarRunner.TraceBound);

    private T Run<T>(IReadOnlyDictionary<string, object> inputs, Func<ScalarBinding, object[], T> execute)
    {
        Enter();
        try
        {
            var cells = (object[])snapshot.Clone();
            Fill(cells, inputs);
            if (Array.IndexOf(cells, null) >= 0)
                throw new InvalidDataException("Missing input field.");
            return execute(this, cells);
        }
        finally { Volatile.Write(ref busy, 0); }
    }

    internal object Apply(Activity a, object x, object? y, object? z)
    {
        var work = slots[a.Id];
        if (work == null) return ScalarRunner.Primitive(a, x, y, z, null);
        if (work.Ready)
        {
            work.Reuses++;
            return a.Type switch { "bool" => work.Number != 0, "int" => (object)(int)work.Number, _ => work.Number };
        }
        work.Executions++;
        object value = ScalarRunner.Primitive(a, x, y, z, null);
        if (work.Eligible)
        {
            work.Number = Convert.ToInt64(value);
            work.Ready = true;
        }
        return value;
    }

    /// <summary>Take a detached snapshot of predictions and counts without executing the plan.</summary>
    public ImmutableArray<ScalarWork> Inspect()
    {
        Enter();
        try
        {
            ImmutableArray<string> Names(ulong mask) =>
                [.. Program.InputLayout!.Fields.Where(f => (mask & (1UL << f.Offset)) != 0).Select(f => f.Name)];
            var rows = ImmutableArray.CreateBuilder<ScalarWork>();
            for (int id = 1; id < slots.Length; id++)
                if (slots[id] is { } work)
                    rows.Add(new(id, Program.Body.Steps[id - 1].Activity.Name, Names(work.Values),
                        Names(work.Required), work.Eligible, work.Executions, work.Reuses));
            return rows.DrainToImmutable();
        }
        finally { Volatile.Write(ref busy, 0); }
    }
}
