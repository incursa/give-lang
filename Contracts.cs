// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad;

public sealed record Source(Function[] Functions);
public sealed record Function(string Name, string[] Parameters, Step[] Body, Dictionary<string,string> Returns)
{
    // An unmarked function keeps the original wire format and dependency semantics.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Serial { get; init; }
}
public sealed record Step(string Id, string Op, string[]? Args = null, int? Value = null,
    string? Resource = null, string? Function = null, Step[]? Body = null, Step[]? Else = null);

public sealed record Guard(string Id, bool Nonzero);
public sealed record Node(string Id, string Function, string Location, string Op, string[] Inputs,
    int? Value, string? Resource, Guard[] Guards, string[] Success, string[] Order);
public sealed record Flow(int Version, Node[] Nodes, Dictionary<string,string> Outputs);
public sealed record Event(string Id, string Resource, string Op, int? Value, string? Error);
public sealed record Failure(string Id, string Error);
public sealed record Observation(Dictionary<string,int> Values, Event[] Effects, Failure[] Failures,
    Dictionary<string,int> World);
public sealed record Frame(string Id, string[] Eligible, string State, int? Value, string? Reason);
public sealed record Run(Frame[] Trace, Observation Observation);
public sealed record Exploration(Run[] Runs, bool Complete);
public sealed record Witness(Source Source, Flow Graph, string[] Faults, Run Run);
