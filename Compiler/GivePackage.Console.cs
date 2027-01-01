// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Monad.Compiler;

public sealed partial class GivePackage
{
    // The caller's built-in import is resolved by the Console binder. Never
    // reuse a parsed unit with that import removed as an ordinary package.
    private readonly bool consoleProject;

    /// <summary>Bind one Console main with explicitly supplied pure sources
    /// and verified modules. The selected entry uses the standard Console
    /// contract. No input, output or host grants occur during binding.</summary>
    public static GivePackage BindConsole(SourceText caller, ImmutableArray<SourceText> libraries = default,
        ImmutableArray<GiveModule> modules = default, GiveBuildBudget? budget = null)
    {
        ArgumentNullException.ThrowIfNull(caller);
        return new(GiveTextMode.Inline, libraries.IsDefault ? [caller] : libraries.Insert(0, caller),
            null, null, modules, default, budget ?? new(), false, console: true);
    }

    /// <summary>Use the same Console binding and retain ephemeral operation
    /// sites for one direct, single-source library. An empty array leaves an
    /// otherwise valid Run intact. Plan references belong to this build only.
    /// The caller is document 0 and the library is document 1.</summary>
    public static GivePackage ObserveConsole(SourceText caller, ImmutableArray<SourceText> libraries,
        ImmutableArray<GiveModule> modules, out ImmutableArray<(SourceText Source, ApplicationSites Sites)> documents,
        GiveBuildBudget? budget = null)
    {
        ArgumentNullException.ThrowIfNull(caller);
        List<(SourceText Source, ApplicationSites Sites)> sites = [];
        var package = new GivePackage(GiveTextMode.Inline, libraries.IsDefault ? [caller] : libraries.Insert(0, caller),
            null, null, modules, default, budget ?? new(), false, console: true, operationSites: sites);
        documents = [.. sites];
        return package;
    }

    private static void SelectConsoleSites(List<GiveUnit> files, int callerIndex,
        List<(SourceText Source, ApplicationSites Sites)> sites)
    {
        if (files.Count != 2) return;
        var caller = files[callerIndex];
        var library = files[1 - callerIndex];
        // The built-in import has already been removed. Merged units and
        // imported templates can have origins outside one physical file.
        if (caller.Imports is not [var name] || name != library.Name || !library.Imports.IsEmpty ||
            library.TemplateLibrary || !caller.Templates.IsEmpty || !library.Templates.IsEmpty ||
            !caller.Parts.IsEmpty || !library.Parts.IsEmpty || ReferenceEquals(caller.Source, library.Source)) return;
        sites.Add((caller.Source, new()));
        sites.Add((library.Source, new()));
    }

    // Only the compiler's bundled HTTP sources can supply the provider.
    // Linking still requires exact host grants.
    internal sealed record ConsoleBindings(string ProviderNamespace, bool SeparateInput);

    internal static GivePackage BindConsoleWithHttp(SourceText caller,
        ImmutableArray<SourceText> http, bool separateInput) =>
        new(GiveTextMode.Inline, http.Insert(0, caller), null, null, [], default,
            new GiveBuildBudget(), false, console: true, consoleBindings: new("Give.Http", separateInput));

    private static string PrepareConsole(List<GiveUnit> files, int callerIndex, ConsoleBindings? bindings)
    {
        const string ns = "Give.Console";
        var caller = files[callerIndex];
        if (!caller.Imports.Contains(ns))
            throw caller.Error(new("GV2022", "Expected a project importing Give.Console.", default));
        for (int i = 0; i < files.Count; ++i)
        {
            var unit = files[i];
            if (unit.Name == ns || i != callerIndex && (unit.Name == caller.Name || unit.Imports.Contains(ns)))
                throw unit.Error(new("GV2023", "Only the Console project can own its namespace or import Give.Console.", default));
            if (!unit.Hooks.IsEmpty && (i == callerIndex || unit.Name != bindings?.ProviderNamespace))
                throw unit.Error(new("GV2023", "Console projects accept only pure libraries without host declarations.",
                    unit.Hooks[0].Signature.Name.Span));
        }
        files[callerIndex] = caller with { Imports = caller.Imports.Remove(ns) };
        return caller.Name;
    }
}
