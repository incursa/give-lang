// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Computation;

/// <summary>
/// An opt-in, single-item body with separate ordered decision and commit resources.
/// Slot IDs refer to the original plan. The runtime owns iteration. The host
/// supplies operation bindings, resource instances and admission limits.
/// </summary>
public sealed class StreamPlan
{
    public Plan Body { get; }
    public int Project { get; }
    public int Decide { get; }
    public int Tag { get; }
    public int Transform { get; }
    public int Payload { get; }
    public int Commit => Body.Result;
    /// <summary>True when a nonzero decision selects tag zero.</summary>
    public bool Invert { get; }

    private StreamPlan(Plan body, int project, int decide, int tag, int transform, int payload, bool invert) =>
        (Body, Project, Decide, Tag, Transform, Payload, Invert) =
        (body, project, decide, tag, transform, payload, invert);

    /// <summary>Recognize the entire stream body by its edges, types and effects.
    /// Throws InvalidDataException for an unsupported shape. Does not invoke any operation.</summary>
    public static StreamPlan Create(Plan body)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (body.Steps.Length != 9)
            throw new InvalidDataException("A stream body requires exactly nine activities.");

        // Walk backwards from the result. Plan.Create already verified topological
        // order and structural arities. Each slot must fill exactly one role.
        var visited = new bool[body.Steps.Length + 1];
        Activity Role(int id, Form form, string type, Effect effect = Effect.Pure, int guard = 0)
        {
            var a = body.Steps[id - 1].Activity;
            // Literal arms may be hoisted. The transform must remain conditional.
            bool validGuard = a.Guards.IsEmpty
                ? guard == 0 || form == Form.Constant
                : a.Guards is [var test] && test == guard;
            if (visited[id] || a.Form != form || a.Type != type || a.Effect != effect ||
                !a.Groups.IsDefault || !a.After.IsEmpty || !validGuard)
                throw new InvalidDataException($"Unexpected stream activity at slot {id}.");
            visited[id] = true;
            return a;
        }

        Activity Host(int id, string type, Effect effect, int arity, int guard = 0)
        {
            var a = Role(id, Form.Apply, type, effect, guard);
            if (a.Inputs.Length != arity || !a.Name.StartsWith("host.", StringComparison.Ordinal) ||
                a.Name.AsSpan(5).IsWhiteSpace())
                throw new InvalidDataException($"Expected a host operation with {arity} inputs at slot {id}.");
            return a;
        }

        Role(1, Form.Argument, "bytes");
        var commit = Host(body.Result, "int", Effect.Ordered, 2);
        var tag = Role(commit.Inputs[0], Form.Select, "int");
        var payload = Role(commit.Inputs[1], Form.Select, "bytes");
        var decide = Host(tag.Inputs[0], "int", Effect.Ordered, 1);
        var project = Host(decide.Inputs[0], "bytes", Effect.Pure, 1);
        var transform = Host(payload.Inputs[1], "bytes", Effect.Pure, 1, tag.Id);
        // The stream ABI exposes separate parameters for all four roles.
        // A repeated import must not silently acquire a second implementation.
        if (new HashSet<string>(StringComparer.Ordinal)
            { project.Name, decide.Name, transform.Name, commit.Name }.Count != 4)
            throw new InvalidDataException("Stream roles require four distinct host operations.");
        if (commit.Resource == decide.Resource)
            throw new InvalidDataException("Decision and commit require distinct ordered resources.");
        if (project.Inputs[0] != 1 || transform.Inputs[0] != 1 ||
            payload.Inputs[0] != tag.Id || payload.Inputs[2] != project.Id)
            throw new InvalidDataException("Unexpected stream projection, transform or payload wiring.");

        var yes = Role(tag.Inputs[1], Form.Constant, "int", guard: decide.Id).Literal;
        var no = Role(tag.Inputs[2], Form.Constant, "int", guard: -decide.Id).Literal;
        if ((yes, no) is not ((0, 1) or (1, 0)))
            throw new InvalidDataException("Decision arms must select complementary zero and one literals.");

        return new(body, project.Id, decide.Id, tag.Id, transform.Id, payload.Id, yes == 0);
    }
}
