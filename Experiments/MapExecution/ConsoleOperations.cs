// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

namespace Monad.MapExecution;

/// <summary>Source roles distinguish queries from input even when both have a nullary signature.</summary>
public enum ConsoleRole { Output, Input, Capability, Measurement }

/// <summary>The checked ABI. Output has a hidden receipt and one formatted message argument.</summary>
public sealed record ConsoleOperation(string Name, ConsoleRole Role, string Result, ImmutableArray<string> Inputs)
{
    public string Member => "Console." + Name;
    public Effect Effect => Role == ConsoleRole.Measurement ? Effect.Pure : Effect.Ordered;
    public string? Resource => Effect == Effect.Ordered ? "stdout" : null;
}

/// <summary>One contract shared by source binding, completion and the console linker.
/// Describing an operation grants no authority and opens no streams.</summary>
public static class ConsoleOperations
{
    public static ImmutableArray<ConsoleOperation> All { get; } =
    [
        new("WriteLine", ConsoleRole.Output, "int", ["text"]),
        new("Write", ConsoleRole.Output, "int", ["text"]),
        new("WriteStyled", ConsoleRole.Output, "int", ["text", "text"]),
        new("WriteLineStyled", ConsoleRole.Output, "int", ["text", "text"]),
        new("Read", ConsoleRole.Input, "int", []),
        new("ReadLine", ConsoleRole.Input, "text", []),
        new("HasLine", ConsoleRole.Input, "bool", []),
        new("SupportsColor", ConsoleRole.Capability, "bool", []),
        new("SupportsStyle", ConsoleRole.Capability, "bool", []),
        new("IsInteractive", ConsoleRole.Capability, "bool", []),
        new("GraphemeCount", ConsoleRole.Measurement, "int", ["text"]),
        new("GraphemeAt", ConsoleRole.Measurement, "text", ["text", "int"]),
        new("DisplayWidth", ConsoleRole.Measurement, "int", ["text"])
    ];

    private static readonly ImmutableDictionary<string, ConsoleOperation> Members =
        All.ToImmutableDictionary(operation => operation.Member, StringComparer.Ordinal);

    public static ConsoleOperation? Find(string member) => Members.GetValueOrDefault(member);

    public static bool ReadsInput(string owner, IEnumerable<string> names)
    {
        string prefix = "host." + owner + ".";
        return names.Any(name => name.StartsWith(prefix, StringComparison.Ordinal) &&
            Find(name[prefix.Length..])?.Role == ConsoleRole.Input);
    }
}
