// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

namespace Monad.Compiler;

/// <summary>Build-time evidence only. A missing site does not identify an operation at the initializer.</summary>
public sealed record GiveBuildObservation(BuildEvent Event, GiveLinkSite? Site, GiveLinkSite? InitializerSite);

/// <summary>One fresh package check. Documents 0 and 1 are the caller and the
/// selected library. No entry is published or executed, even on success.</summary>
public sealed record GiveLinkedBuild(ImmutableArray<SourceText> Sources, ImmutableArray<GiveBuildObservation> Events,
    bool Truncated, BuildIssue? Diagnostic, GiveLinkSite? DiagnosticSite)
{
    public bool Success => Diagnostic == null;
}

public sealed partial class GivePackage
{
    public static GiveLinkedBuild TraceBuild(SourceText caller, SourceText library,
        int limit = 4096, GiveBuildBudget? budget = null)
    {
        ArgumentNullException.ThrowIfNull(library);
        return TraceBuild(caller, library, null, limit, budget ?? new());
    }

    public static GiveLinkedBuild TraceBuild(SourceText caller, GiveModule library,
        int limit = 4096, GiveBuildBudget? budget = null)
    {
        ArgumentNullException.ThrowIfNull(library);
        if (library.PackageUnits is not [var file] || !library.Dependencies.IsEmpty || library.RequiresReadBindings)
            throw new InvalidDataException("Select one self-contained, single-source pure module for compiler replay.");
        return TraceBuild(caller, file.Source, library, limit, budget ?? new());
    }

    private static GiveLinkedBuild TraceBuild(SourceText caller, SourceText dependency, GiveModule? module,
        int limit, GiveBuildBudget budget)
    {
        ArgumentNullException.ThrowIfNull(caller);
        if (limit is < 1 or > 4096) throw new ArgumentOutOfRangeException(nameof(limit));
        budget.Validate();
        var documents = new BuildDocuments([caller, dependency]);
        var recorder = new DataCompiler.BuildRecorder(null, limit) { Documents = documents };
        var build = new ConstantBuild(budget.Constants, budget.Cancellation) { Recorder = recorder };
        try
        {
            // Use the normal package binder and its own evaluation budget.
            // The checking path stops before selecting or linking any entry.
            _ = new GivePackage(GiveTextMode.Inline, module == null ? [caller, dependency] : [caller],
                null, null, module == null ? [] : [module], default, budget, false, checking: build);
            return recorder.FinishPackage(null);
        }
        catch (InvalidDataException error) when (error.InnerException is GiveSourceError source)
        {
            return recorder.FinishPackage(source);
        }
    }
}

// The package can bind a dependency before its caller, then materialize
// that dependency's lazy plans while evaluating a caller constant. Capture
// a different site table in each unit's plan factory. Resolve an observation
// only through the very Plan used for this build, never by method spelling,
// path, slot number or matching text alone.
internal sealed class BuildDocuments(ImmutableArray<SourceText> sources)
{
    internal ImmutableArray<SourceText> Sources { get; } = sources;
    private readonly ApplicationSites[] sites = [new(), new()];
    private readonly CompilationUnitSyntax?[] roots = new CompilationUnitSyntax?[2];
    internal List<GiveBuildObservation> Events { get; } = [];
    internal int Current { get; private set; }
    internal ApplicationSites Sites => sites[Current];

    internal bool Select(List<GiveUnit> files)
    {
        if (files.Count != 2 || ReferenceEquals(Sources[0], Sources[1]))
            throw new InvalidDataException("Expected a distinct compiler replay caller and library.");
        int first = ReferenceEquals(files[0].Source, Sources[0]) ? 0 : 1;
        var caller = files[first];
        var library = files[1 - first];
        if (!ReferenceEquals(caller.Source, Sources[0]) || !ReferenceEquals(library.Source, Sources[1]))
            throw new InvalidDataException("Unexpected compiler replay sources.");
        if (caller.Name == library.Name || library.Name == "Give.Console" || caller.Name == "Give.Console" ||
            !caller.Imports.Contains(library.Name) || caller.Imports.Any(n => n != library.Name && n != "Give.Console") ||
            !library.Imports.IsEmpty || library.TemplateLibrary || !library.Hooks.IsEmpty || !caller.Hooks.IsEmpty)
            throw new InvalidDataException("Compiler replay requires one direct pure library and a scalar or Console caller.");
        return caller.Imports.Contains("Give.Console");
    }

    internal void Enter(GiveUnit unit)
    {
        Current = Sources.IndexOf(unit.Source);
        if (Current < 0 || !unit.Parts.IsEmpty)
            throw new InvalidDataException("Unexpected source unit during compiler replay.");
        roots[Current] = unit.Root;
    }

    internal FunctionSyntax? Owner(GiveLinkSite site) =>
        roots[site.Document]?.Functions.FirstOrDefault(f =>
            f.Span.Start <= site.Span.Start && site.Span.End <= f.Span.End);

    internal GiveLinkSite? Location(int document, TextSpan? span) =>
        document >= 0 && span is { Length: > 0 } s && s.End <= Sources[document].Text.Length
            ? new(document, s) : null;

    internal GiveLinkSite? Step(Plan plan, int slot, ApplicationSites local)
    {
        var spans = local.For(plan);
        if (slot > 0 && slot <= spans.Count) return Location(Current, spans[slot - 1]);
        for (int doc = 0; doc < sites.Length; ++doc)
        {
            spans = sites[doc].For(plan);
            if (slot > 0 && slot <= spans.Count) return Location(doc, spans[slot - 1]);
        }
        return null;
    }
}
