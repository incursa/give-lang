// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Monad.Compiler;

/// <summary>A typed export. The first N slots hold declared parameters in source order.
/// Unlike a single-input data program, a library graph has no implicit slot zero.</summary>
public sealed record LibraryFunction(string Name, ImmutableArray<string> ParameterNames,
    ImmutableArray<TextKind> ParameterKinds, TextKind ReturnKind, DataGraph Graph)
{
    /// <summary>Only contracts referenced by the expanded graph, in manifest order.</summary>
    public ImmutableArray<ClrImport> ClrImports { get; init; } = [];
    public bool IsAsync => ClrImports.Any(i => i.Effect != ClrEffect.Pure);
}

public sealed record LibraryAnalysis(ImmutableArray<LibraryFunction> Functions,
    ImmutableArray<Diagnostic> Diagnostics);
