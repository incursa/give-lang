// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Monad.Compiler;

/// <summary>Pure callbacks are synchronous. Read callbacks are asynchronous,
/// read-only, and receive the invocation's cancellation token. Ordered callbacks
/// use the same async ABI but settle in order on a named resource.</summary>
public enum ClrEffect { Pure, Read, Ordered }

/// <summary>A capability supplied by the caller of an exported .NET method.
/// A contract describes a signature and a promise, never a file or type to load.</summary>
public sealed record ClrImport(string Name, TextKind Input, TextKind Output, ClrEffect Effect,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    TextKind? SecondInput = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Resource { get; init; }

    /// <summary>When present, the resource names the receiver and all listed
    /// groups must be held together for the provider task's lifetime.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<string> Groups { get; init; }

    public static void ValidateAll(ImmutableArray<ClrImport> imports)
    {
        if (imports.IsDefault || imports.Length > 16)
            throw new InvalidDataException("Expected at most 16 CLR imports.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        var scoped = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var item in imports)
        {
            if (item?.Name is not { Length: <= 200 } name || !SyntaxFacts.IsValidIdentifier(name)
                || name is "cancellationToken" or "int" or "text" or "bytes" or "lines" or "type" or "var"
                    or "ReadText" or "read" or "write" or "add" or "check" or "fail" or "opaque" or "value"
                || DataCatalog.Find(name) != null || !names.Add(name))
                throw new InvalidDataException($"Invalid, duplicate or reserved CLR import name '{item?.Name}'.");
            if (!LibraryTypes.Supported.Contains(item.Input) || !LibraryTypes.Supported.Contains(item.Output) ||
                (item.SecondInput is { } second && !LibraryTypes.Supported.Contains(second)) || !Enum.IsDefined(item.Effect))
                throw new InvalidDataException($"CLR import '{name}' requires int, text, bytes or lines and a pure, read or ordered effect.");
            if (item.Effect == ClrEffect.Ordered)
            {
                if (item.Resource is not { Length: > 0 and <= 200 } key ||
                    !SyntaxFacts.IsIdentifierStartCharacter(key[0]) || !key.All(SyntaxFacts.IsIdentifierPartCharacter))
                    throw new InvalidDataException($"Ordered import '{name}' requires a simple resource identifier.");
                bool grouped = !item.Groups.IsDefault;
                if (scoped.TryGetValue(key, out bool prior) && prior != grouped)
                    throw new InvalidDataException($"Resource '{key}' mixes grouped and invocation-local access.");
                scoped[key] = grouped;
                if (grouped && (item.Groups.Length is < 1 or > 16 ||
                    item.Groups.Any(g => g is not { Length: > 0 and <= 200 } ||
                        !SyntaxFacts.IsIdentifierStartCharacter(g[0]) || !g.All(SyntaxFacts.IsIdentifierPartCharacter)) ||
                    item.Groups.Distinct(StringComparer.Ordinal).Count() != item.Groups.Length))
                    throw new InvalidDataException($"Import '{name}' requires 1..16 distinct group identifiers.");
            }
            else if (item.Resource != null || !item.Groups.IsDefault)
                throw new InvalidDataException($"Only an ordered import may name a resource ('{name}').");
        }
    }
}
