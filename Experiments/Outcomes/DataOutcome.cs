// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using Monad.Compiler;
using Monad.Data;

namespace Monad.Outcomes;

/// <summary>One failed operation. The runtime may have clipped or combined provider messages.</summary>
public sealed record DataFault(DataNode Node, int EventIndex, string Message, bool AfterPublication);

public enum DependencyKind { Guard, After, Input, Predicate, SelectedInput }

/// <summary>An already failed or blocked prerequisite at the time of a block.</summary>
public sealed record BlockCause(int Id, DependencyKind Kind);

public sealed record BlockedStep(DataNode Node, int EventIndex, ImmutableArray<BlockCause> Causes);

/// <summary>Immutable caller view of a drained execution. Publication and successful settlement are distinct.</summary>
public abstract class DataOutcome
{
    public sealed class Success : DataOutcome
    {
        internal Success(string value, ImmutableArray<BlockedStep> blocked) : base([], blocked) => Value = value;
        public string Value { get; }
    }

    public sealed class Failed : DataOutcome
    {
        internal Failed(ImmutableArray<DataFault> faults, ImmutableArray<BlockedStep> blocked) : base(faults, blocked) { }
    }

    public sealed class Partial : DataOutcome
    {
        internal Partial(string value, ImmutableArray<DataFault> faults, ImmutableArray<BlockedStep> blocked)
            : base(faults, blocked) => Value = value;
        public string Value { get; }
    }

    /// <summary>Independent failed nodes in source order, including failures observed after publication.</summary>
    public ImmutableArray<DataFault> Faults { get; }

    /// <summary>Immediate blocking edges in event order. Each cause points to an earlier event.</summary>
    public ImmutableArray<BlockedStep> Blocked { get; }

    private DataOutcome(ImmutableArray<DataFault> faults, ImmutableArray<BlockedStep> blocked)
        => (Faults, Blocked) = (faults, blocked);

    /// <summary>Source-ordered root failures of a failed or blocked node. Empty for unaffected IDs.</summary>
    public ImmutableArray<DataFault> RootFaults(int nodeId)
    {
        // Walk the event DAG once. Shared ancestors need no path enumeration.
        var reachable = new HashSet<int> { nodeId };
        for (int i = Blocked.Length - 1; i >= 0; --i)
            if (reachable.Contains(Blocked[i].Node.Id))
                foreach (var cause in Blocked[i].Causes) reachable.Add(cause.Id);
        return [.. Faults.Where(f => reachable.Contains(f.Node.Id))];
    }

    /// <summary>Pair a verified graph with its completed report. Reject incomplete or inconsistent traces.</summary>
    public static DataOutcome From(DataGraph graph, DataReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        DataVerifier.Verify(graph);
        if (report.Events is not { Length: >= 2 } events ||
            events[0] is not { Kind: "input", Id: 0 } ||
            events[^1] is not { Kind: "drain" } drain || drain.Id != graph.Result)
            throw new InvalidDataException("Expected an input and a final drain for this graph.");

        var faults = new List<DataFault>();
        var blocked = ImmutableArray.CreateBuilder<BlockedStep>();
        var state = new DataEvent?[graph.Nodes.Length + 1];
        bool published = false;
        for (int i = 0; i < events.Length; i++)
        {
            var e = events[i];
            if (e == null || e.Index != i || (uint)e.Id >= state.Length)
                throw new InvalidDataException($"Invalid event at index {i}.");
            int id = e.Id;
            if (i == 0) { state[0] = e; continue; }
            if (i == events.Length - 1) break;
            if (e.Kind == "publish")
            {
                if (published || id != graph.Result || state[id]?.Kind is not ("input" or "ok"))
                    throw new InvalidDataException($"Invalid publication at event {i}.");
                published = true;
                continue;
            }
            if (id == 0) throw new InvalidDataException($"Unexpected {e.Kind} for input at event {i}.");
            var node = graph.Nodes[id - 1];
            string? previous = state[id]?.Kind;
            switch (e.Kind)
            {
                case "start" when previous == null:
                    CheckDependencies(node, state, starting: true);
                    break;
                case "cancel-request" when node.Op == "ReadText" && previous == "start":
                case "ok" when previous is "start" or "cancel-request":
                case "canceled" when previous == "cancel-request":
                case "skipped" when previous == null:
                    break;
                case "failed" when previous is "start" or "cancel-request" && e.Error != null:
                    faults.Add(new(node, i, e.Error, published));
                    break;
                case "blocked" when previous == null:
                    var causes = CheckDependencies(node, state, starting: false);
                    if (causes.IsEmpty) throw new InvalidDataException($"Unexplained block at node {id}.");
                    blocked.Add(new(node, i, causes));
                    break;
                default:
                    throw new InvalidDataException($"Unexpected {e.Kind} for node {id} at event {i}.");
            }
            state[id] = e;
        }

        if (state.Any(e => e is null or { Kind: "start" or "cancel-request" }) ||
            published != (report.Result != null) ||
            (published ? state[graph.Result]!.Kind is not ("input" or "ok")
                       : state[graph.Result]!.Kind is not ("failed" or "blocked")) ||
            report.Success != (published && faults.Count == 0))
            throw new InvalidDataException("Terminals, publication and report outcome disagree.");

        var sorted = faults.OrderBy(f => f.Node.Span.Start).ThenBy(f => f.Node.Span.Length)
            .ThenBy(f => f.Node.Id).ToImmutableArray();
        var chains = blocked.ToImmutable();
        if (report.Result == null) return new Failed(sorted, chains);
        return report.Success ? new Success(report.Result, chains) : new Partial(report.Result, sorted, chains);
    }

    // Check the same edges for starts and blocks. A start requires every
    // relevant prerequisite. A block needs at least one known failure.
    private static ImmutableArray<BlockCause> CheckDependencies(DataNode node, DataEvent?[] state, bool starting)
    {
        List<BlockCause>? causes = null;
        bool Ready(int id, DependencyKind kind)
        {
            string? status = state[id]?.Kind;
            if (status is "input" or "ok" || (kind == DependencyKind.After && status == "skipped")) return true;
            if (starting) throw new InvalidDataException($"Node {node.Id} started without {kind} {id}.");
            if (status is "failed" or "blocked") (causes ??= []).Add(new(id, kind));
            return false;
        }

        bool Truth(int id)
        {
            // Only integer previews are exact. Never recover a text result from a preview.
            string? value = state[id]?.Preview;
            if (!int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int n) ||
                n.ToString(CultureInfo.InvariantCulture) != value)
                throw new InvalidDataException($"Invalid predicate value at node {id}.");
            return n != 0;
        }

        foreach (int signed in node.Guards)
        {
            int id = Math.Abs(signed);
            if (!Ready(id, DependencyKind.Guard)) return causes == null ? [] : [.. causes];
            if (Truth(id) != (signed > 0)) throw new InvalidDataException($"Inactive guard at node {node.Id}.");
        }
        foreach (int id in node.After) Ready(id, DependencyKind.After);
        if (node.Op == "Select")
        {
            int predicate = node.Inputs[0];
            if (Ready(predicate, DependencyKind.Predicate))
                Ready(node.Inputs[Truth(predicate) ? 1 : 2], DependencyKind.SelectedInput);
        }
        else foreach (int id in node.Inputs) Ready(id, DependencyKind.Input);
        return causes == null ? [] : [.. causes.Distinct()];
    }
}
