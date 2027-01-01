// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

namespace Monad.MapExecution;

/// <summary>One synchronous pure operation. The callback receives the stable slot ID and
/// ordered operands. Change Revision whenever its meaning or captured configuration changes.</summary>
public sealed record IncrementalOperation<T>(string Name, string Revision, int Arity,
    Func<int, ImmutableArray<T>, T> Apply) where T : notnull;

public sealed record IncrementalVisit(int Id, string State, string? Error = null);

/// <summary>Targets contains only successful requested values from this invocation.
/// Published is historical and can include dormant, blocked or failed slots.</summary>
public sealed record IncrementalResult<T>(ImmutableDictionary<int, T> Targets,
    ImmutableDictionary<int, T> Published, ImmutableArray<IncrementalVisit> Trace) where T : notnull
{
    public bool Success => !Trace.Any(e => e.State == "failed");
}

/// <summary>One fixed, homogeneous pure Plan. Values must be immutable and default
/// equality must distinguish every difference observable by any operation.</summary>
public sealed class IncrementalRunner<T> where T : notnull
{
    private sealed record Entry(string Revision, ImmutableArray<T> Inputs, T Output);
    private readonly Activity[] nodes;
    private readonly Entry?[] cache;
    private readonly bool[] invalid;
    private readonly ImmutableArray<int>[] groups;
    private readonly int arity;
    private string? computation;
    private int busy;

    public IncrementalRunner(Plan plan, string type) : this(plan, type, []) { }

    /// <summary>Each disjoint group names two or more Apply slots. Demanding any member
    /// requires the entire group. External consumers only see a successful group.</summary>
    public IncrementalRunner(Plan plan, string type, ImmutableArray<ImmutableArray<int>> publicationGroups)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (typeof(Task).IsAssignableFrom(typeof(T)) || typeof(T) == typeof(ValueTask) ||
            (typeof(T).IsGenericType && typeof(T).GetGenericTypeDefinition() == typeof(ValueTask<>)))
            throw new InvalidDataException("Incremental operations must complete synchronously.");
        if ((type == "int" && typeof(T) != typeof(int)) || (type == "text" && typeof(T) != typeof(string)))
            throw new InvalidDataException($"Invalid representation for {type}.");
        nodes = [.. plan.Steps.Select(s => s.Activity)];
        cache = new Entry?[nodes.Length + 1];
        invalid = new bool[cache.Length];
        foreach (var a in nodes)
        {
            bool supported = a.Form switch
            {
                Form.Argument => a.Name == "Parameter",
                Form.Constant => type == "int" && a.Name == "Const" || type == "text" && a.Text != null,
                Form.Select => type == "int" && a.Name == "Select",
                Form.Apply => true,
                _ => false
            };
            if (!supported || a.Type != type || a.Effect != Effect.Pure || !a.Guards.IsEmpty)
                throw new InvalidDataException($"Unsupported incremental slot {a.Id}.");
            if (a.Form == Form.Argument) arity++;
        }
        groups = PublicationGroups.Validate(nodes, publicationGroups);
    }

    private void Enter()
    {
        if (Interlocked.Exchange(ref busy, 1) != 0)
            throw new InvalidOperationException("Incremental execution already active.");
    }

    /// <summary>Force a miss. For grouped actions, retain the whole historical publication
    /// until a successful replacement. A failure leaves the invalidation pending.</summary>
    public void Invalidate(int id)
    {
        Enter();
        try
        {
            if (id < 1 || id > nodes.Length || nodes[id - 1].Form != Form.Apply)
                throw new InvalidDataException($"Invalid action {id}.");
            if (groups[id].IsDefault) cache[id] = null;
            else invalid[id] = true;
        }
        finally { Volatile.Write(ref busy, 0); }
    }

    public IncrementalResult<T> Run(string computationRevision, ImmutableArray<T> arguments,
        ImmutableArray<int> targets, ImmutableArray<IncrementalOperation<T>> operations)
    {
        Enter();
        try
        {
            if (string.IsNullOrWhiteSpace(computationRevision) || arguments.IsDefault ||
                arguments.Length != arity || arguments.Any(v => v == null) || targets.IsDefaultOrEmpty ||
                targets.Any(t => t < 1 || t > nodes.Length) || operations.IsDefault)
                throw new InvalidDataException("Expected revision, arguments, valid targets and operations.");
            var bindings = new Dictionary<string, IncrementalOperation<T>>(StringComparer.Ordinal);
            foreach (var op in operations)
                if (op == null || string.IsNullOrWhiteSpace(op.Name) || string.IsNullOrWhiteSpace(op.Revision) ||
                    op.Arity is < 0 or > 256 || op.Apply == null || !bindings.TryAdd(op.Name, op))
                    throw new InvalidDataException("Invalid or duplicate incremental operation.");
            foreach (var a in nodes)
                if (a.Form == Form.Apply && (!bindings.TryGetValue(a.Name, out var op) || op.Arity != a.Inputs.Length))
                    throw new InvalidDataException($"Missing or incompatible operation at slot {a.Id}.");

            if (computation != computationRevision)
            {
                Array.Clear(cache);
                Array.Clear(invalid);
                computation = computationRevision;
            }

            var trace = ImmutableArray.CreateBuilder<IncrementalVisit>();
            var visited = new bool[cache.Length];
            var staged = new (Entry? Entry, bool Same)[cache.Length];
            var current = new Dictionary<int, T>();
            var results = ImmutableDictionary.CreateBuilder<int, T>();
            foreach (int id in targets)
                if (Demand(id)) results[id] = current[id];
            var published = nodes.Where(a => cache[a.Id] != null)
                .ToImmutableDictionary(a => a.Id, a => cache[a.Id]!.Output);
            return new(results.ToImmutable(), published, trace.ToImmutable());

            bool Demand(int id)
            {
                if (visited[id]) return current.ContainsKey(id);
                var group = groups[id];
                if (group.IsDefault) return Evaluate(id);

                // Group members run in original topological order. Only earlier members
                // can be consulted internally. External paths back in are rejected up front.
                bool commit = true;
                foreach (int member in group) commit &= Evaluate(member);
                foreach (int member in group)
                {
                    if (!commit)
                    {
                        if (current.Remove(member)) trace.Add(new(member, "withheld"));
                    }
                    else if (staged[member] is ({ } entry, bool same))
                        Publish(member, entry, same);
                }
                return commit;
            }

            // No user callbacks or equality comparisons during group commit.
            void Publish(int id, Entry entry, bool same)
            {
                cache[id] = entry;
                invalid[id] = false;
                trace.Add(new(id, same ? "unchanged" : "published"));
            }

            bool Evaluate(int id)
            {
                visited[id] = true;
                var a = nodes[id - 1];
                // Settle every requested sibling, even when an earlier one fails.
                bool ok = true;
                foreach (int predecessor in a.After) ok &= Demand(predecessor);
                if (!ok) return Block();
                switch (a.Form)
                {
                    case Form.Argument: current[id] = arguments[id - 1]; return true;
                    case Form.Constant:
                        current[id] = a.Text is { } text ? (T)(object)text : (T)(object)a.Literal!.Value;
                        return true;
                    case Form.Select:
                        if (!Demand(a.Inputs[0])) return Block();
                        int choice = a.Inputs[(int)(object)current[a.Inputs[0]] != 0 ? 1 : 2];
                        if (!Demand(choice)) return Block();
                        current[id] = current[choice];
                        return true;
                }

                foreach (int input in a.Inputs) ok &= Demand(input);
                if (!ok) return Block();
                var op = bindings[a.Name];
                ImmutableArray<T> key = [.. a.Inputs.Select(i => current[i])];
                var old = cache[id];
                if (!invalid[id] && old?.Revision == op.Revision && old.Inputs.SequenceEqual(key))
                {
                    current[id] = old.Output;
                    trace.Add(new(id, "skipped"));
                    return true;
                }
                trace.Add(new(id, "start"));
                T value;
                try
                {
                    value = op.Apply(id, key) ?? throw new InvalidDataException("Null action result.");
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    trace.Add(new(id, "failed", ex.Message));
                    return false;
                }
                var entry = new Entry(op.Revision, key, value);
                bool same = old != null && EqualityComparer<T>.Default.Equals(old.Output, value);
                current[id] = value;
                if (groups[id].IsDefault) Publish(id, entry, same);
                else
                {
                    staged[id] = (entry, same);
                    trace.Add(new(id, "staged"));
                }
                return true;

                bool Block()
                {
                    trace.Add(new(id, "blocked"));
                    return false;
                }
            }
        }
        finally { Volatile.Write(ref busy, 0); }
    }
}
