// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text;
using Monad.Computation;

namespace Monad.Compiler;

/// <summary>An immutable build snapshot. Each namespace binds separately. A dependency
/// body edit invalidates transitive summaries and any constant evaluated from it.
/// Ordinary calls keep their binding when the imported signature stays the same.</summary>
public sealed partial class GivePackage
{
    private sealed record Unit(GiveUnit Syntax, ImmutableArray<DataCompiler.DeferredBody> Plans, string Imports,
        ImmutableArray<Export> Contracts, ImmutableArray<RecordExport> Types, bool Pinned, GiveSourceInfo Info,
        ImmutableArray<DataCompiler.DeferredBody> BuildImports, ConstantCost Cost, bool UsesImportedElements)
    {
        // An imported signature must keep the declaring namespace's meaning
        // of string. Retain original file offsets and stable node identities
        // for navigation. Private types cannot occur in a public signature.
        internal ImmutableArray<GiveUnit> LocalFiles { get; } =
            [.. Syntax.Files.Select(file => ForLookup(file, true))];
        internal ImmutableArray<GiveUnit> ImportFiles { get; } =
            [.. Syntax.Files.Select(file => ForLookup(GiveTypeNames.Canonical(file,
                Types.Any(t => t.Type.Name.Text == "string")), !Pinned))];

        // Build once. Across two editor queries a projected declaration must
        // still point at the exact file and span that supplied the method.
        private static GiveUnit ForLookup(GiveUnit file, bool samePackage) => file with
        {
            Root = file.Root with { Types = [.. file.Root.Types.Select(t => Surface(t, samePackage))] }
        };
    }

    private static TypeDeclarationSyntax Surface(TypeDeclarationSyntax type, bool samePackage) =>
        type.Members.All(m => m.VisibleMember(samePackage)) ? type :
            type with { Members = [.. type.Members.Where(m => m.VisibleMember(samePackage))] };

    internal sealed record RecordExport(string Owner, TypeDeclarationSyntax Type,
        ImmutableArray<FunctionSyntax> Validators)
    {
        // A consumer can form an implicit result even when its usual
        // storage label belongs to an unrelated private record here.
        internal string? ResultLabel { get; init; }
        internal ImmutableArray<(string Element, bool Scalar)> ArrayElements { get; init; } = [];
        internal bool ContainsArrays { get; init; }

        // Include the full public shape and validator target identity, never
        // private implementation text or diagnostic spans.
        internal string Key => Owner + "." + Type.Name.Text + ":" + ContainsArrays + ":" +
            string.Join(',', ArrayElements.Select(a => a.Scalar ? "#" + a.Element : a.Element)) + ":" +
            string.Join(',', Type.Fields.Select(f => f.Type.Text + " " + f.Name.Text)) + ":" +
            (Type.IsUnion ? string.Join(';', Type.Cases.Select(c => c.Name.Text + "(" +
                string.Join(',', c.Parameters.Select(p => p.Name.Text)) + ")")) + ":" : "") +
            string.Join(',', Validators.Concat(Type.Members).Select(f => new Export(Owner, f, false).Key)) +
            (ResultLabel == null ? "" : ":" + ResultLabel);
    }
    internal sealed record Export(string Owner, FunctionSyntax Signature, bool Barrier, bool Scalar = false, bool HasEffects = false,
        bool IncludesRead = false, bool IncludesOrdered = false)
    {
        public string Name => Owner + "." + Signature.Name.Text;
        internal ImmutableArray<(string Element, string Owner)> ArrayElements { get; init; } = [];
        internal ImmutableArray<(string Name, string Owner)> ArrayRecords { get; init; } = [];
        internal Lazy<EntryRecordResult>? RecordResult { get; init; }
        public bool IsEntry { get; init; } = Signature.MutParameter == null && Signature.ParameterTypes.Append(Signature.ReturnType!).All(p =>
            p.Text is "int" or "bool" or "long" or "text" or "bytes" or "lines" || Integral.Extended(p.Text));
        internal string Key => string.Concat(ArrayRecords.Select(t => $"{t.Owner}.{t.Name}:")) +
            string.Concat(ArrayElements.Select(a => $"{a.Owner}.{a.Element};")) + $"{Name}({string.Join(',', Signature.ParameterTypes.Select(p => p.Text))})" +
            $":{Signature.ReturnType!.Text}:{Barrier}:{Scalar}:{HasEffects}:{IncludesRead}:{IncludesOrdered}:{Signature.ConstantKeyword != null}:{Signature.OperatorToken?.Kind}:{Signature.MutParameter}";
    }
    private readonly Dictionary<string, Unit> units = new(StringComparer.Ordinal);
    private readonly ScalarComposition? importedLibrary;
    private readonly EntryPackage? model;
    public GiveTheorems? Theorems { get; }
    public bool HasTheorems => Theorems != null;
    public bool HasEntries => !selected.IsDefaultOrEmpty;
    public EntryPackage Model => model ?? (HasTheorems && !HasEntries
        ? throw new InvalidDataException("A proof library has no application entries. Use give proofs.")
        : !HasEntries ? throw new InvalidDataException("This binding has no service entries.")
        : throw new InvalidOperationException("Select a catalog segment."));
    private readonly ImmutableArray<string> selected;
    public ImmutableArray<string> Rebound { get; }
    public GiveTextMode TextMode { get; }

    /// <summary>Look up a token in its own source file, even after a neighboring file moved.</summary>
    public GiveCallInfo? CallAt(string path, TextSpan span) => Lookup(path, span, u => u.Info.Calls);
    public GiveOperator? OperatorAt(string path, TextSpan span) => Lookup(path, span, u => u.Info.Operators);
    public string? LocalResultAt(string path, TextSpan span) => Lookup(path, span, u => u.Info.Locals);
    public string? LocalTypeAt(string path, TextSpan span) => Lookup(path, span, u => u.Info.Values);
    /// <summary>Inferred argument of a checked generic call, in coordinates of its original file.</summary>
    public string? InferredArgumentAt(string path, TextSpan span) => Lookup(path, span, u => u.Info.InferredArguments);
    /// <summary>Declaring shape or interface at this member call in its editable source.</summary>
    public string? OperationContractAt(string path, TextSpan span) => Lookup(path, span, u => u.Info.OperationContracts);
    public string? IndexTypeAt(string path, TextSpan span) => Lookup(path, span, u => u.Info.IndexTypes);
    public GiveConstantInfo? ConstantAt(string path, TextSpan span) => Lookup(path, span, u => u.Info.Constants);
    public GiveTextArgument? TextArgumentAt(string path, TextSpan span) => Lookup(path, span, u => u.Info.Text);

    // Synthetic paths inside sealed modules are diagnostic metadata.
    // They cannot mask an editable source with the same name. Ambiguous
    // user paths are allowed for compilation but provide no editor facts.
    private sealed record Editable(Unit Owner, GiveUnit File, int Offset)
    {
        public Lazy<SyntaxTree> Tree { get; } = new(() => SyntaxTree.ForPackage(File));
    }

    private readonly Dictionary<string, Editable?> editable = new(StringComparer.Ordinal);

    private T? Lookup<T>(string path, TextSpan span, Func<Unit, ImmutableDictionary<TextSpan, T>> values) where T : class
    {
        if (editable.GetValueOrDefault(path) is not { } file ||
            span.Start < 0 || span.Length < 0 || span.Start > file.File.Source.Text.Length - span.Length) return null;
        return values(file.Owner).GetValueOrDefault(new(file.Offset + span.Start, span.Length));
    }

    /// <summary>Return the original tokens and context-aware root of one
    /// editable source. Never expose the binder's private specializations.</summary>
    public SyntaxTree? SourceTree(string path) => editable.GetValueOrDefault(path) is { } source
        ? suppliedTrees?.GetValueOrDefault(source.File.Source) ?? source.Tree.Value : null;

    internal IEnumerable<GiveUnit> PinnedSources() =>
        units.Values.Where(u => u.Pinned).SelectMany(u => u.Syntax.Files);

    private readonly IReadOnlyDictionary<SourceText, SyntaxTree>? suppliedTrees;

    internal static GivePackage FromTrees(ImmutableArray<SourceText> sources, GivePackage? previous,
        ImmutableArray<GiveModule> modules, ImmutableArray<string> entries, GiveBuildBudget budget,
        IReadOnlyDictionary<SourceText, SyntaxTree> trees) =>
        new(GiveTextMode.Inline, sources, previous, null, modules, entries, budget, false, inputTrees: trees);

    /// <summary>Only the verified scalar entry names imported by the
    /// containing namespace. A client may map these back to its source set.</summary>
    public IEnumerable<string> ScalarImportsFrom(string path)
    {
        if (importedLibrary is not { } library) yield break;
        if (editable.GetValueOrDefault(path)?.Owner.Syntax is not { } local) yield break;
        foreach (string name in library.Entries.Keys.Order(StringComparer.Ordinal))
            if (local.Imports.Contains(name[..name.LastIndexOf('.')])) yield return name;
    }

    /// <summary>Bound source and pinned namespaces outside a file's transitive
    /// import closure. This is about declarations, including dormant paths.
    /// It says nothing about which calculations a call will demand.</summary>
    public ImmutableArray<string> UnreferencedNamespacesFrom(string path)
    {
        if (editable.GetValueOrDefault(path)?.Owner.Syntax is not { } root)
            throw new ArgumentException("Choose a unique source in this package.", nameof(path));
        var pending = new Stack<string>();
        var remaining = units.Keys.ToHashSet(StringComparer.Ordinal);
        pending.Push(root.Name);
        while (pending.TryPop(out var name))
        {
            if (!remaining.Remove(name)) continue;
            foreach (string import in units[name].Syntax.Imports) pending.Push(import);
        }
        return [.. remaining.Order(StringComparer.Ordinal)];
    }

    /// <summary>Other source declarations visible from one uniquely named
    /// file. Use original file coordinates, including for same-namespace
    /// private declarations. Synthetic signatures never acquire a file.</summary>
    public IEnumerable<(SourceText Source, SyntaxNode Declaration)> VisibleFrom(string path)
    {
        if (editable.GetValueOrDefault(path)?.Owner.Syntax is not { } local) yield break;
        foreach (var unit in units.Values)
        {
            bool own = unit.Syntax.Name == local.Name;
            if (!own && !local.Imports.Contains(unit.Syntax.Name)) continue;
            foreach (var file in own ? unit.LocalFiles : unit.ImportFiles)
            {
                if (own && file.Source.Path == path) continue;
                foreach (var t in file.Root.Theorems)
                    if (own || Theorems?.Declares(local.Name, t.Name.Text) == false &&
                        (file.PublicTheorems.Contains(t.Name.Text) || !unit.Pinned && file.InternalTheorems.Contains(t.Name.Text)))
                        yield return (file.Source, t);
                if (file.TemplateLibrary && !own)
                {
                    foreach (var type in file.Root.Types) yield return (file.Source, type);
                    foreach (var fn in file.Root.Functions)
                        if (file.Public.Contains(fn.Name.Text)) yield return (file.Source, fn);
                    continue;
                }
                // Private helpers are visible in their own namespace. A
                // signature with a file-local product stays in its file.
                var hidden = file.Templates.PrivateRows(file.Root);
                foreach (var fn in file.Root.Functions)
                {
                    if (file.Templates.FileSignature(fn, hidden) || (fn.TypeParameter != null ? !own :
                        fn.ReturnType?.Text.Contains('<') == true || fn.ParameterTypes.Any(t => t.Text.Contains('<'))))
                        continue;
                    if (own || file.Exposes(fn.Name.Text, !unit.Pinned)) yield return (file.Source, fn);
                }
                foreach (var type in file.Root.Types)
                    if (type.TypeParameter == null && hidden?.Contains(type.Name.Text) != true &&
                        (own || file.Exposes(type.Name.Text, !unit.Pinned)))
                        yield return (file.Source, type);
                if (own)
                    foreach (var hook in file.Hooks) yield return (file.Source, hook.Signature);
            }
        }
    }

    public GivePackage(ImmutableArray<SourceText> sources, GivePackage? previous = null,
        ScalarComposition? library = null, ImmutableArray<GiveModule> modules = default,
        ImmutableArray<string> entries = default, GiveBuildBudget? budget = null,
        ImmutableArray<string> recordEntries = default)
        : this(GiveTextMode.Inline, sources, previous, library, modules, entries, budget, recordEntries) { }

    public GivePackage(GiveTextMode textMode, ImmutableArray<SourceText> sources, GivePackage? previous = null,
        ScalarComposition? library = null, ImmutableArray<GiveModule> modules = default,
        ImmutableArray<string> entries = default, GiveBuildBudget? budget = null,
        ImmutableArray<string> recordEntries = default)
        : this(textMode, sources, previous, library, modules, entries,
            budget ?? (textMode == GiveTextMode.Inline ? GiveBuildBudget.Local : new()), false, recordEntries) { }

    /// <summary>Bind an editor selection for navigation. A verified record-input
    /// scalar consumer can have zero service entries when its helper is pinned.
    /// In that case HasEntries is false and no entry package is emitted.</summary>
    public static GivePackage BindLibraryPair(ImmutableArray<SourceText> sources,
        ImmutableArray<GiveModule> modules, GivePackage? previous = null)
    {
        if (modules.IsDefault || sources.IsDefaultOrEmpty || sources.Length + modules.Length != 2)
            throw new InvalidDataException("Select a caller and one library.");
        return new(GiveTextMode.Inline, sources, previous, null, modules, default,
            new GiveBuildBudget(), false, inspectBinding: true);
    }

    /// <summary>Check editable Give sources together for navigation.
    /// A pure library may export only structured operations. HasEntries
    /// then remains false. A caller must independently select and bind a
    /// component to obtain its checked signature or invoke it.</summary>
    public static GivePackage BindEditableLibraries(ImmutableArray<SourceText> sources,
        GivePackage? previous = null)
    {
        if (sources.IsDefaultOrEmpty)
            throw new InvalidDataException("Select at least one editable Give source.");
        return new(GiveTextMode.Inline, sources, previous, null, [], default,
            new GiveBuildBudget(), false, inspectBinding: true);
    }

    // The names and public surface in a pinned library are a contract, not
    // executable evidence. Bind its full graph with package visibility and
    // all ordinary checks, without selecting or publishing any entry.
    internal static Dictionary<string, ImportedStorage> CheckLibraries(ImmutableArray<GiveModule> modules,
        ConstantBuild build, out HashSet<string> privateCollections)
    {
        privateCollections = new(StringComparer.Ordinal);
        var owners = new Dictionary<string, ImportedStorage>(StringComparer.Ordinal);
        _ = new GivePackage(GiveTextMode.Inline, [], null, null, modules, [],
            new GiveBuildBudget { Cancellation = build.Cancellation }, true, checking: build, boundOwners: owners, nestedStores: privateCollections);
        return owners;
    }

    private GivePackage(GiveTextMode textMode, ImmutableArray<SourceText> sources, GivePackage? previous,
        ScalarComposition? library, ImmutableArray<GiveModule> modules, ImmutableArray<string> entries,
        GiveBuildBudget budget, bool catalog, ImmutableArray<string> recordEntries = default, ConstantBuild? checking = null,
        bool console = false, List<(SourceText Source, ApplicationSites Sites)>? operationSites = null,
        Dictionary<string, ImportedStorage>? boundOwners = null, bool inspectBinding = false,
        ComponentSelection? component = null, HashSet<string>? nestedStores = null,
        IReadOnlyDictionary<SourceText, SyntaxTree>? inputTrees = null, ConsoleBindings? consoleBindings = null)
    {
        budget.Validate();
        suppliedTrees = inputTrees;
        var build = checking ?? new ConstantBuild(budget.Constants, budget.Cancellation);
        if (!Enum.IsDefined(textMode)) throw new ArgumentOutOfRangeException(nameof(textMode));
        TextMode = textMode;
        importedLibrary = library;
        // Reusing an unchanged syntax snapshot must not reuse a different
        // lowering. This also covers private definitions and their callers.
        if (previous?.TextMode != textMode || previous.consoleProject) previous = null;
        if (modules.IsDefault) modules = [];
        if (checking == null && sources.IsDefaultOrEmpty || modules.Length > 63 || modules.Any(m => m == null) ||
            modules.Select(m => m.Name).Distinct().Count() != modules.Length)
            throw new InvalidDataException("Expected source units with up to 63 distinct scoped libraries.");
        GiveModule.ValidateDependencies(modules);
        bool ownerBindings = modules.Any(m => m.RequiresOwnerBindings);
        if (ownerBindings && (textMode != GiveTextMode.Inline || console || library != null ||
            !recordEntries.IsDefaultOrEmpty || catalog && boundOwners == null))
            throw new InvalidDataException(GiveModule.OwnerRequirement);
        if (textMode != GiveTextMode.Inline && modules.Any(m => m.RequiresReadBindings))
            throw new InvalidDataException(GiveModule.ReadRequirement);
        if (textMode != GiveTextMode.Inline && modules.Any(m => m.RequiresRecordProfile))
            throw new InvalidDataException(GiveModule.NestedRequirement);
        if (textMode != GiveTextMode.Inline && modules.Any(m => m.UsesInferredCalls))
            throw new InvalidDataException(GiveModule.InferenceRequirement);
        if (textMode != GiveTextMode.Inline && modules.Any(m => m.UsesExtendedCollections))
            throw new InvalidDataException(GiveModule.CollectionRequirement);
        if (textMode != GiveTextMode.Inline && modules.Any(m => m.UsesPeerHelpers))
            throw new InvalidDataException(GiveModule.PeerRequirement);
        if (textMode != GiveTextMode.Inline && modules.Any(m => !m.Dependencies.IsEmpty))
            throw new InvalidDataException("Pinned dependencies require current Give.");
        long unitsNeeded = sources.Length + modules.Sum(m => (long)m.PackageUnits.Length);
        if (unitsNeeded > budget.Units)
            throw new InvalidDataException($"Source admission needs {unitsNeeded} units including libraries, --units limit {budget.Units}.");
        var closed = modules.Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
        var files = modules.SelectMany(m => m.PackageUnits).ToList();
        var priorFiles = previous?.units.Values.Where(u => !u.Pinned).SelectMany(u => u.Syntax.Files).ToArray();
        long bytes = files.Sum(f => (long)Encoding.UTF8.GetByteCount(f.Source.Text));
        if (bytes > budget.SourceBytes) throw new InvalidDataException($"Pinned units need {bytes} bytes, --source-bytes limit {budget.SourceBytes}.");
        foreach (var source in sources)
        {
            budget.Cancellation.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(source);
            int length = GiveProject.SourceByteCount(source);
            if (textMode == GiveTextMode.LegacyExpansion && length > 1 << 20)
                throw new InvalidDataException($"Source {source.Path} has {length} bytes, unit limit 1048576.");
            if ((bytes += length) > budget.SourceBytes)
                throw new InvalidDataException($"Source admission needs {bytes} bytes including libraries, --source-bytes limit {budget.SourceBytes}.");
        }
        bool privateFields = !catalog && !console && recordEntries.IsDefaultOrEmpty &&
            library == null && textMode == GiveTextMode.Inline;
        files.AddRange(GiveTemplates.ParseSources(sources, priorFiles, budget, closed, files,
            storage: privateFields ? ImportedStorage.Arrays : ImportedStorage.None,
            application: privateFields ? new(entries, ownerBindings) : null, documents: inputTrees));
        // ReadMany can validate unrelated module closures in one batch.
        // The application policy applies when selecting a runnable graph.
        if (component != null && files.Any(f => !f.Hooks.IsEmpty))
            throw new InvalidDataException("A typed component must be pure, including dormant declarations.");
        if (checking == null && files.Any(f => f.HasArrayPorts) &&
            (!privateFields || files.Any(f => !f.Hooks.IsEmpty)))
            throw new InvalidDataException("GV4011: Record array ports require a pure retained package with scalar entries.");
        // Pinned units precede source units, which retain their input order.
        if (build.Recorder?.Documents is { } documents) console = documents.Select(files);
        consoleProject = console;
        string? consoleOwner = console ? PrepareConsole(files, files.Count - sources.Length, consoleBindings) : null;
        if (consoleOwner != null) entries = [consoleOwner + ".main"];
        if (console && operationSites != null) SelectConsoleSites(files, files.Count - sources.Length, operationSites);
        long theoremCount = files.Sum(file => (long)file.Root.Theorems.Length);
        if (theoremCount > 0)
        {
            if (textMode != GiveTextMode.Inline)
                throw new InvalidDataException("GV2114 Theorems require current Give with inline text.");
            if (theoremCount > budget.Declarations)
                throw new InvalidDataException($"Binding {theoremCount} theorems exceeds --declarations limit of {budget.Declarations}.");
            // Always recheck every derivation against this snapshot, even if
            // all ordinary signatures and executable bodies are reusable.
            Theorems = new([.. files], sealedNames: closed);
        }
        if (textMode != GiveTextMode.Inline && files.Any(file => file.HasPrivateTemplates))
            throw new InvalidDataException("GV2133: Private template library helpers require current Give.");
        if (textMode != GiveTextMode.Inline && files.Any(file => file.Root.RequiresRecordSyntax))
            throw new InvalidDataException(GiveModule.NestedRequirement);
        if (textMode != GiveTextMode.Inline && files.Any(file => file.UsesInferredCalls))
            throw new InvalidDataException(GiveModule.InferenceRequirement);
        if (textMode != GiveTextMode.Inline && files.Any(file => file.Root.UsesExtendedCollections))
            throw new InvalidDataException(GiveModule.CollectionRequirement);
        if (textMode != GiveTextMode.Inline && files.Any(file => file.PeerHelpers != null))
            throw new InvalidDataException(GiveModule.PeerRequirement);
        if (textMode != GiveTextMode.Inline && files.Any(file => file.Root.UsesTrailingCommaOrGenericForeach))
            throw new InvalidDataException("GV2123: Trailing commas and generic foreach require current Give.");
        if (textMode != GiveTextMode.Inline && files.Any(file => file.Root.UsesExtendedStatements))
            throw new InvalidDataException("GV2121: Compound updates, unbraced returns, generic guard clauses, char loop headers, explicit loop starts and cursor loops require current Give.");
        if (textMode != GiveTextMode.Inline && files.Any(file => file.Root.UsesTypedLocals))
            throw new InvalidDataException("GV2120: Typed locals require current Give lowering.");
        if (textMode != GiveTextMode.Inline && files.Any(file => file.Root.UsesUpdates))
            throw new InvalidDataException("GV2093: Writable arguments require current Give lowering.");
        if (textMode != GiveTextMode.Inline && files.Any(file => file.Root.UsesGenericPairs))
            throw new InvalidDataException("GV2085: Two-parameter templates require current Give with inline text.");
        if (textMode != GiveTextMode.Inline && files.Any(file => file.Root.UsesArrays))
            throw new InvalidDataException("GV2085: Array source requires current Give with inline text.");
        var parsed = new Dictionary<string, GiveUnit>(StringComparer.Ordinal);
        foreach (var group in files.GroupBy(f => f.Name, StringComparer.Ordinal))
        {
            ImmutableArray<GiveUnit> parts = [.. group.OrderBy(f => f.Source.Text, StringComparer.Ordinal)];
            // Relocation reserves one separator after every source, including
            // the final file. Offsets in a combined namespace are signed ints.
            if (parts.Sum(f => (long)f.Source.Text.Length + 1) > int.MaxValue)
                throw new InvalidDataException($"Namespace '{group.Key}' exceeds the compiler's source offset range.");
            var saved = previous?.units.GetValueOrDefault(group.Key)?.Syntax;
            parsed.Add(group.Key, saved != null && saved.Files.SequenceEqual(parts) ? saved : GiveUnit.Combine(parts));
        }
        var scalarImports = new Dictionary<string, List<Export>>(StringComparer.Ordinal);
        if (library != null)
        {
            foreach (string route in library.Entries.Keys.Order(StringComparer.Ordinal))
            {
                int split = route.LastIndexOf('.');
                if (split < 1) throw new InvalidDataException("Imported scalar entries need a namespace.");
                string owner = route[..split];
                if (parsed.ContainsKey(owner))
                    throw new InvalidDataException($"Scalar namespace '{owner}' conflicts with a source unit.");
                if (!scalarImports.TryGetValue(owner, out var members)) scalarImports.Add(owner, members = []);
                static SyntaxToken Token(string text) => new(TokenKind.Identifier, text, default, []);
                string? input = library.InputPort(route);
                var signature = new FunctionSyntax(Token(route[(split + 1)..]),
                    input == null ? [] : [Token("value")], [], [], default)
                {
                    ParameterTypes = input == null ? [] : [Token(input)],
                    ReturnType = Token(library.OutputPort(route))
                };
                members.Add(new(owner, signature, false, Scalar: true));
            }
        }
        var active = new HashSet<string>(StringComparer.Ordinal);
        var changed = ImmutableArray.CreateBuilder<string>();
        var compiled = new Dictionary<string, DataCompiler.DeferredBody>(StringComparer.Ordinal);
        long count = 0;
        foreach (string root in parsed.Keys)
        {
            var pending = new Stack<(string Name, bool Ready)>();
            pending.Push((root, false));
            while (pending.TryPop(out var frame))
            {
                if (units.ContainsKey(frame.Name)) continue;
                if (!parsed.TryGetValue(frame.Name, out var syntax))
                    throw new InvalidDataException($"Missing import '{frame.Name}'.");
                if (frame.Ready) { Bind(frame.Name); continue; }
                if (!active.Add(frame.Name)) throw new InvalidDataException($"Cyclic import '{frame.Name}'.");
                pending.Push((frame.Name, true));
                foreach (string import in syntax.Imports.Reverse())
                    if (!scalarImports.ContainsKey(import)) pending.Push((import, false));
            }
        }
        Rebound = changed.ToImmutable();
        if (checking != null)
        {
            selected = [];
            return;
        }
        var candidates = units.Values.Where(u => !u.Pinned)
            .SelectMany(u => u.Contracts.Where(e => u.Syntax.Public.Contains(e.Signature.Name.Text)))
            .ToDictionary(e => e.Name, StringComparer.Ordinal);
        if (component != null)
        {
            _ = Candidate(component.Name);
            selected = [component.Name];
            return;
        }
        var results = ImmutableArray.CreateBuilder<EntryRecordResult>();
        if (!recordEntries.IsDefaultOrEmpty)
        {
            if (catalog) throw new InvalidDataException("Catalogs cannot publish record results.");
            if (entries.IsDefault) entries = [];
            foreach (string name in recordEntries)
            {
                var export = Candidate(name);
                if (export.RecordResult == null)
                    throw new InvalidDataException($"'{name}' needs a public record result and owned scalar arguments for --record-entry.");
                results.Add(export.RecordResult.Value);
            }
        }
        bool legacy = entries.IsDefault && textMode == GiveTextMode.LegacyExpansion;
        if (entries.IsDefault)
        {
            entries = [.. candidates.Values.Where(e => e.IsEntry).Select(e => e.Name)];
            // The implicit list includes public library functions. An editable
            // reader must have its own runnable entry, even if all its imports
            // already have one. Use bound types, including inferred returns.
            if (ownerBindings || units.Values.Any(u => u.UsesImportedElements))
                foreach (var unit in units.Values)
                    if (!unit.Syntax.Hooks.IsEmpty && !entries.Any(name => candidates[name].Owner == unit.Syntax.Name))
                        throw new InvalidDataException(GiveModule.OwnerRequirement);
        }
        foreach (var name in entries)
        {
            var export = Candidate(name);
            if (!export.IsEntry) throw Unsupported(export);
        }
        if (results.Count > 0) entries = [.. entries, .. recordEntries];
        // An editable library may supply the only service entry. Sealing it
        // removes that export. Keep the editor's checked source snapshot in
        // either form, without treating a record as a service argument.
        if (inspectBinding && entries.IsEmpty && files.Count == 2 &&
            candidates.Values.Where(e => e.Signature.Name.Text == "main").ToArray() is [var main] &&
            main.Signature.ParameterTypes.Length == 1 && !main.HasEffects &&
            files[0].Name != files[1].Name)
        {
            int caller = files[0].Name == main.Owner ? 0 : 1;
            try
            {
                var helper = modules.IsEmpty ? GiveModule.Create(files[1 - caller].Source) : modules[0];
                var link = GiveModule.LinkForBinding(SyntaxTree.ParseGiveText(files[caller].Source), helper);
                _ = new Monad.MapExecution.ScalarBinding(link.Plan, new Dictionary<string, object>());
                selected = [];
                return;
            }
            catch (Exception error) when (error is InvalidDataException or NotSupportedException)
            {
                // Unsupported scalar profiles keep the normal entry diagnostic.
            }
        }
        // Libraries such as Route(Ticket[]) have a complete public API
        // without any service entry. All declarations have been bound
        // above. Only the editor can keep this snapshot for navigation.
        // The component binder still checks the selected name, type
        // graph and validators before execution.
        if (inspectBinding && modules.IsEmpty && entries.IsEmpty && files.All(f => f.Hooks.IsEmpty) &&
            candidates.Values.Any(e => !e.HasEffects && e.Signature is
                { MutParameter: null, ConstantKeyword: null, ParameterTypes.Length: 1 }))
        {
            selected = [];
            return;
        }
        if (entries.IsEmpty && candidates.Count != 0 && candidates.Values.All(e => !e.IsEntry))
            throw Unsupported(candidates.Values.OrderByDescending(e => e.RecordResult != null)
                .ThenBy(e => e.Name, StringComparer.Ordinal).First());

        Export Candidate(string name) => name != null && candidates.TryGetValue(name, out var export) ? export :
            throw new InvalidDataException($"Unknown or inaccessible application entry '{name}'.");

        static InvalidDataException Unsupported(Export export) => new(export.Signature.MutParameter != null
            ? $"GV2093: Call '{export.Name}' from an ordinary public entry with a writable argument."
            : export.RecordResult != null
            ? $"'{export.Name}' returns a record. Opt in with --record-entry {export.Name}."
            : $"'{export.Name}' is callable but service arguments must be owned scalar values.");
        if (entries.IsEmpty && HasTheorems && !catalog)
        {
            selected = [];
            return;
        }
        if (entries.IsEmpty || entries.Distinct(StringComparer.Ordinal).Count() != entries.Length)
            throw new InvalidDataException("Expected distinct public entry names.");
        selected = entries;
        var definitions = units.Values.SelectMany(u => u.Plans);
        if (!catalog) model = legacy
            ? new(CompleteLoopSteps([.. definitions.SelectMany(d => d.Plans.Value)], library,
                [.. definitions.SelectMany(d => d.Folds)]), entries, previous?.model, library)
            : Emit(definitions, entries, previous?.model, library, results.ToImmutable());

        if (model != null && (ownerBindings || units.Values.Any(u => u.UsesImportedElements)))
        {
            // The exception is for receivers in the selected contract only.
            foreach (var file in files)
            foreach (var hook in file.Hooks)
                if (hook.Effect == Effect.Ordered && !model.Analyze(entries[0]).Requirements.Any(r =>
                    r.Name == $"host.{file.Name}.{hook.Signature.Name.Text}" && r.Effect == Effect.Ordered))
                    throw new InvalidDataException(GiveModule.OwnerRequirement);
        }

        Unit Bind(string name)
        {
            if (units.TryGetValue(name, out var cached)) return cached;
            var syntax = parsed[name];
            count += syntax.Files.Sum(f => (long)f.Root.Theorems.Length) + syntax.Root.Functions.Length +
                syntax.Hooks.Length + syntax.Root.Types.Length + syntax.Root.Types.Sum(t => (long)t.Members.Length + t.Methods.Length);
            if (count > budget.Declarations)
                throw new InvalidDataException($"Binding {count} declarations exceeds --declarations limit of {budget.Declarations} declarations.");
            var imports = syntax.Imports.SelectMany(i => scalarImports.TryGetValue(i, out var exports)
                ? exports.AsEnumerable() : units[i].Contracts.AsEnumerable()).ToArray();
            var types = syntax.Imports.Where(i => !scalarImports.ContainsKey(i)).SelectMany(i => units[i].Types).ToArray();
            string key = string.Join('|', imports.Select(e => e.Key).Concat(types.Select(t => t.Key)));
            var old = previous?.units.GetValueOrDefault(name);
            Unit result;
            bool pinned = closed.Contains(name);
            if (old != null && old.Pinned == pinned && ReferenceEquals(old.Syntax, syntax) && old.Imports == key &&
                old.BuildImports.All(body => ReferenceEquals(compiled.GetValueOrDefault(body.Name), body)) &&
                build.TryReuse(old.Cost))
                result = old;
            else
            {
                var plans = DataCompiler.BindUnit(syntax.Templates.Instantiate(syntax.WithoutTheorems(), imports, types), imports, types, out var exports, out var exposed, textMode,
                    out var info, compiled, out var used, build, out var cost, out bool usesImportedElements, out bool privateCollections, name == consoleOwner,
                    operationSites?.Find(d => ReferenceEquals(d.Source, syntax.Source)).Sites,
                    pinned ? null : component, consoleBindings);
                if (privateCollections) nestedStores?.Add(name);
                // A module contributes its executable dependencies, never its
                // internal API. Exclude private methods even within this build
                // when binding a different namespace.
                result = new(syntax, plans, key,
                    [.. exports.Where(e => syntax.Exposes(e.Signature.Name.Text, !pinned))],
                    [.. exposed.Where(t => syntax.Exposes(t.Type.Name.Text, !pinned))
                        .Select(t => t with { Type = Surface(t.Type, !pinned) })], pinned, info, used, cost, usesImportedElements);
                // CheckLibraries binds the complete graph dependency first,
                // with no warm reuse. Derive the profile from the source
                // and propagate it even through a scalar-only forwarder.
                if (boundOwners != null)
                {
                    // A v37 forwarder could already use a template over
                    // integers. Only direct foreign-element binding needs
                    // the new permission to see an array in a template.
                    var storage = !usesImportedElements ? ImportedStorage.None :
                        syntax.Templates.HasArrayTemplates ? ImportedStorage.Arrays : ImportedStorage.Fields;
                    foreach (string dependency in syntax.Imports)
                        if (boundOwners.TryGetValue(dependency, out var inherited) && inherited > storage)
                            storage = inherited;
                    var collections = GiveUnit.CollectionProfile([syntax]);
                    if (collections > storage) storage = collections;
                    if (storage >= ImportedStorage.RecordArrays)
                    {
                        if (!syntax.Hooks.IsEmpty || result.Contracts.Any(e => e.HasEffects))
                            throw new InvalidDataException(GiveModule.OwnerRequirement);
                        boundOwners.Add(name, storage);
                    }
                    else if (storage != ImportedStorage.None)
                    {
                        if (!syntax.Hooks.IsEmpty || !result.Types.IsEmpty ||
                            result.Contracts.Any(e => !e.IsEntry || e.HasEffects))
                            throw new InvalidDataException(GiveModule.OwnerRequirement);
                        // A local array declaration was excluded even on
                        // the old scalar-only forwarding route.
                        boundOwners.Add(name, syntax.Root.UsesArrays ? ImportedStorage.Arrays : storage);
                    }
                }
                changed.Add(name);
            }
            active.Remove(name);
            units.Add(name, result);
            if (!pinned)
            {
                int offset = 0;
                foreach (var file in syntax.Files)
                {
                    if (!editable.TryAdd(file.Source.Path, new(result, file, offset)))
                        editable[file.Source.Path] = null;
                    offset += file.Source.Text.Length + 1;
                }
            }
            foreach (var body in result.Plans)
                if (!compiled.TryAdd(body.Name, body))
                    throw new InvalidDataException($"GV4015 Conflicting definition '{body.Name}' across namespaces.");
            return result;
        }
    }

    // Bind the whole snapshot once. Assemble independent route families
    // from actual calls, not file names or import lists. A shared dependency
    // unifies the families before publication, so it has one definition.
    public static IEnumerable<EntryPackage> Catalog(GiveTextMode mode, ImmutableArray<SourceText> sources,
        ImmutableArray<GiveModule> modules, ImmutableArray<string> entries, GiveBuildBudget budget)
    {
        var app = new GivePackage(mode, sources, null, null, modules, entries, budget, true);
        var table = app.units.Values.SelectMany(u => u.Plans).ToDictionary(d => d.Name, StringComparer.Ordinal);
        var owners = new Dictionary<string, int>(StringComparer.Ordinal);
        var parent = Enumerable.Range(0, app.selected.Length).ToArray();
        int Find(int i)
        {
            while (parent[i] != i) i = parent[i] = parent[parent[i]];
            return i;
        }
        for (int i = 0; i < app.selected.Length; ++i)
        {
            var pending = new Stack<string>();
            pending.Push(app.selected[i]);
            while (pending.TryPop(out var name))
            {
                if (!owners.TryAdd(name, i))
                {
                    parent[Find(i)] = Find(owners[name]);
                    continue;
                }
                if (!table.TryGetValue(name, out var body))
                    throw new InvalidDataException($"Missing catalog dependency '{name}'.");
                foreach (string target in body.Dependencies) pending.Push(target);
            }
        }
        var groups = owners.ToLookup(p => Find(p.Value), p => table[p.Key]);
        foreach (var group in Enumerable.Range(0, app.selected.Length).GroupBy(Find)
            .OrderBy(g => g.Select(i => app.selected[i]).Min(StringComparer.Ordinal), StringComparer.Ordinal))
            yield return Emit(groups[group.Key], [.. group.Select(i => app.selected[i])]);
    }

    // A namespace binds against imported signatures. Only the selected package
    // knows whether an ordinary call from a private step reaches another loop.
    // Propagate that fact backwards using qualified identities, including calls
    // in dormant arms, just as EntryRegistry validates them. No body expansion.
    private static ImmutableArray<NamedPlan> CompleteLoopSteps(ImmutableArray<NamedPlan> plans,
        ScalarComposition? library, ImmutableArray<DataCompiler.FoldSite> sites)
    {
        static bool SimpleStep(Plan plan) => plan.Steps[plan.Result - 1].Activity.Name == "IterationResult";
        // A signature alone cannot tell if a step still qualifies after an
        // imported body changed. Walk the selected graph before plan reuse.
        bool folds = !sites.IsEmpty;
        if (!folds && !plans.Any(p => SimpleStep(p.Plan))) return plans;

        var scalarLoops = library?.Entries.Values
            .Where(route => route.Calls.Any(part => library.Parts[part].UsesIteration))
            .Select(route => "scalar." + route.Name).ToHashSet(StringComparer.Ordinal);
        var scalarFolds = folds ? library?.Entries.Values
            .Where(route => route.Calls.Any(part => library.Parts[part].HasFoldSteps))
            .Select(route => "scalar." + route.Name).ToHashSet(StringComparer.Ordinal) : null;

        var callers = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var nested = new HashSet<string>(StringComparer.Ordinal);
        HashSet<string>? restricted = folds ? new(StringComparer.Ordinal) : null;
        foreach (var body in plans)
        foreach (var step in body.Plan.Steps)
        {
            string op = step.Activity.Name;
            if (ScalarPlan.FoldName(op) != null || Iteration.StepName(op) != null || scalarLoops?.Contains(op) == true)
                nested.Add(body.Name);
            else if (op.StartsWith("call.", StringComparison.Ordinal))
            {
                string target = op[5..];
                if (!callers.TryGetValue(target, out var parents)) callers.Add(target, parents = []);
                parents.Add(body.Name);
            }
            else if (restricted != null && (op.StartsWith("host.", StringComparison.Ordinal) || scalarFolds?.Contains(op) == true))
                restricted.Add(body.Name);
        }

        // Each definition enters each worklist at most once. Host hooks and
        // linked scalar folds restrict a named fold, but do not by themselves
        // promote an ordinary loop to a structured block.
        void Propagate(HashSet<string> marked)
        {
            var work = new Stack<string>(marked);
            while (work.TryPop(out var target))
                if (callers.TryGetValue(target, out var parents))
                    foreach (string parent in parents)
                        if (marked.Add(parent)) work.Push(parent);
        }
        Propagate(nested);
        if (restricted != null)
        {
            Propagate(restricted);
            foreach (var site in sites)
                if (nested.Contains(site.Target) || restricted.Contains(site.Target))
                    throw site.Error(new("GV4003", $"Fold step '{site.Target}' cannot invoke a host hook, iteration or another fold.", site.Span));
        }

        // Leave cached unit plans untouched. A later build can replace an
        // imported body without changing its signature or rebinding the caller.
        ImmutableArray<NamedPlan>.Builder? changed = null;
        for (int i = 0; i < plans.Length; i++)
        {
            var (name, plan) = plans[i];
            if (!SimpleStep(plan) || !nested.Contains(name)) continue;
            var activities = plan.Steps.Select(s => s.Activity.Id == plan.Result
                ? s.Activity with { Name = "BlockResult" } : s.Activity).ToImmutableArray();
            changed ??= plans.ToBuilder();
            changed[i] = new(name, Plan.Create(activities, plan.Result));
        }
        return changed?.DrainToImmutable() ?? plans;
    }

    // Keep the bound declarations for editor queries and future root changes.
    // Only the selected call closure pays for plan creation and registry checks.
    internal static EntryPackage Emit(IEnumerable<DataCompiler.DeferredBody> definitions,
        ImmutableArray<string> entries, EntryPackage? previous = null, ScalarComposition? library = null,
        ImmutableArray<EntryRecordResult> recordResults = default)
    {
        var plans = SelectPlans(definitions, entries, previous, library, out var selectedLibrary);
        return new(plans, entries, previous, selectedLibrary, recordResults.IsDefault ? [] : recordResults);
    }

    internal static ImmutableArray<NamedPlan> InitializerPlans(IEnumerable<DataCompiler.DeferredBody> definitions,
        string root)
    {
        return SelectPlans(definitions, [root], null, null, out _);
    }

    private static ImmutableArray<NamedPlan> SelectPlans(IEnumerable<DataCompiler.DeferredBody> definitions,
        ImmutableArray<string> entries, EntryPackage? previous, ScalarComposition? library, out ScalarComposition? selectedLibrary)
    {
        var table = new Dictionary<string, DataCompiler.DeferredBody>(StringComparer.Ordinal);
        foreach (var body in definitions)
            if (!table.TryAdd(body.Name, body))
                throw new InvalidDataException($"GV4015 Conflicting definition '{body.Name}' across namespaces.");
        var pending = new Stack<string>(entries);
        var selected = new Dictionary<string, NamedPlan>(StringComparer.Ordinal);
        List<DataCompiler.FoldSite>? foldSites = null;
        bool effectfulCalls = false;
        while (pending.TryPop(out string? name))
        {
            if (selected.ContainsKey(name)) continue;
            if (!table.TryGetValue(name, out var body))
                throw new InvalidDataException($"Missing definition '{name}'.");
            effectfulCalls |= body.EffectfulCalls;
            // Preserve the original source location even if an ordered caller
            // is expanded into its consumer before the fold is validated.
            if (!body.Folds.IsEmpty) (foldSites ??= []).AddRange(body.Folds);
            foreach (var plan in body.Plans.Value)
            {
                if (!selected.TryAdd(plan.Name, plan))
                    throw new InvalidDataException($"Duplicate retained body '{plan.Name}'.");
                foreach (var step in plan.Plan.Steps)
                    if (EntryRegistry.DefinitionTarget(step.Activity.Name) is { } child)
                        pending.Push(child);
            }
        }
        if (effectfulCalls) selected = ExpandEffectful(selected, entries);
        // Keep every imported signature for editor queries. The executable
        // links only called routes, including the exact pinned parts in order.
        if (library != null)
        {
            var routes = selected.Values.SelectMany(p => p.Plan.Steps).Select(s => s.Activity.Name)
                .Where(n => n.StartsWith("scalar.", StringComparison.Ordinal)).Distinct(StringComparer.Ordinal)
                .Select(n => library.Entry(n[7..])).ToImmutableArray();
            var parts = routes.SelectMany(r => r.Calls).Distinct(StringComparer.Ordinal)
                .Select(n => library.Definitions[n]).ToImmutableArray();
            if (routes.IsEmpty) library = null;
            else if (routes.Length != library.Entries.Count || parts.Length != library.Definitions.Count)
            {
                var prior = previous?.Library;
                library = prior != null && prior.Entries.Count == routes.Length && prior.Definitions.Count == parts.Length &&
                    routes.All(r => ReferenceEquals(r, prior.Entries.GetValueOrDefault(r.Name))) &&
                    parts.All(p => ReferenceEquals(p, prior.Definitions.GetValueOrDefault(p.Name)))
                    ? prior : ScalarComposition.Create(parts, routes);
            }
        }
        var plans = CompleteLoopSteps([.. selected.Values], library, foldSites == null ? [] : [.. foldSites]);
        if (previous != null)
        {
            var saved = previous.Definitions.ToDictionary(p => p.Name, StringComparer.Ordinal);
            plans = [.. plans.Select(plan => saved.TryGetValue(plan.Name, out var old) &&
                (ReferenceEquals(plan.Plan, old.Plan) || PlanDocument.WriteEntry(old) == PlanDocument.WriteEntry(plan))
                ? old : plan)];
        }
        selectedLibrary = library;
        return plans;
    }
}
