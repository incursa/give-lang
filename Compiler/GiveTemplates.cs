// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Monad.Compiler;

// Both stronger profiles are retained-only. Order by the minimum
// binding rules required to validate a complete dependency graph.
internal enum ImportedStorage { None, Fields, Arrays, RecordArrays, StructuredArrays, NestedArrays }

// Only direct imports add foreign names to the angle grammar. A library
// contains open declarations alone. Its bodies are checked at the definition
// site even if no consumer supplies a concrete type argument.
internal sealed class GiveTemplates
{
    internal static readonly GiveTemplates None = new([]);
    internal ImmutableArray<GiveUnit> Libraries { get; }
    internal bool HasArrayTemplates => Libraries.Any(f => f.Root.UsesArrays);
    internal ImmutableHashSet<string> Records { get; }
    internal ImmutableHashSet<string> Helpers { get; }
    internal bool IsEmpty => Libraries.IsEmpty;
    // Ordinary exports provide exact declaration evidence only. They never
    // extend the angle grammar or confer ownership of a foreign record.
    internal sealed record OrdinaryScope(ImmutableArray<TypeDeclarationSyntax> Records,
        ImmutableArray<FunctionSyntax> Functions, ImmutableHashSet<string> ContextualTypes)
    {
        // Pure retained callers can use these directly imported public
        // records in private storage. Inference and the layout binder must use
        // the same set, including when the last template disappears on edit.
        internal ImmutableHashSet<string> RetainedElements { get; init; } = ImmutableHashSet<string>.Empty;

        // Signatures in the same source namespace are visible to a peer
        // caller. These declarations never become imports or type evidence.
        internal ImmutableDictionary<string, FunctionSyntax?> Peers { get; init; } =
            ImmutableDictionary<string, FunctionSyntax?>.Empty;

        internal ImmutableDictionary<string, FunctionSyntax?> PeerValues { get; init; } =
            ImmutableDictionary<string, FunctionSyntax?>.Empty;
        internal ImmutableDictionary<string, FunctionSyntax?> Reads { get; init; } =
            ImmutableDictionary<string, FunctionSyntax?>.Empty;
        internal ImmutableDictionary<string, TypeDeclarationSyntax?> PeerRecords { get; init; } =
            ImmutableDictionary<string, TypeDeclarationSyntax?>.Empty;

        private static bool Same<T>(ImmutableDictionary<string, T?> left, ImmutableDictionary<string, T?> right)
            where T : class => ReferenceEquals(left, right) || left.Count == right.Count &&
                left.All(entry => right.TryGetValue(entry.Key, out var node) && ReferenceEquals(node, entry.Value));

        internal bool SameAs(OrdinaryScope other) =>
            RetainedElements.SetEquals(other.RetainedElements) && Same(Peers, other.Peers) &&
            Same(PeerValues, other.PeerValues) && Same(PeerRecords, other.PeerRecords) &&
            Same(Reads, other.Reads) && ContextualTypes.SetEquals(other.ContextualTypes) &&
            Records.SequenceEqual<TypeDeclarationSyntax>(other.Records, ReferenceEqualityComparer.Instance) &&
            Functions.SequenceEqual<FunctionSyntax>(other.Functions, ReferenceEqualityComparer.Instance);
    }

    internal OrdinaryScope Scope { get; private init; } = new([], [], ImmutableHashSet<string>.Empty);

    internal GiveUnit WithEvidence(GiveUnit file, OrdinaryScope scope)
    {
        if (file.TemplateLibrary || Scope.SameAs(scope)) return file;
        if (Helpers.Count == 0 && Scope.Peers.IsEmpty && scope.Peers.IsEmpty &&
            !file.Root.Functions.Any(f => f.TypeParameter != null))
        {
            if (Scope.RetainedElements.SetEquals(scope.RetainedElements)) return file;
            // A concrete field needs the permissions but no inference facts.
            scope = None.Scope with { RetainedElements = scope.RetainedElements };
        }
        return file with { Templates = new GiveTemplates(Libraries) { Scope = scope } };
    }

    internal static OrdinaryScope Evidence(IEnumerable<GiveUnit> files, IEnumerable<GiveUnit> direct)
    {
        var group = files.ToArray();
        var visible = direct.Where(f => !f.TemplateLibrary).ToArray();
        var types = visible.SelectMany(f => f.Root.Types.Where(t => f.Public.Contains(t.Name.Text))).ToArray();
        var contextual = group.SelectMany(f => f.Root.Types).Concat(types)
            .Where(t => t.Kind != DeclarationKind.Static).Select(t => t.Name.Text)
            .Where(n => n == "string" || GiveTypeNames.Extended(n)).ToImmutableHashSet(StringComparer.Ordinal);
        // Build one index per source namespace, outside the per-file binder.
        // A private record application in a signature stays in its declaring
        // file. Duplicates supply no evidence before normal name checking.
        var peers = ImmutableDictionary.CreateBuilder<string, FunctionSyntax?>(StringComparer.Ordinal);
        var values = ImmutableDictionary.CreateBuilder<string, FunctionSyntax?>(StringComparer.Ordinal);
        var rows = ImmutableDictionary.CreateBuilder<string, TypeDeclarationSyntax?>(StringComparer.Ordinal);
        if (group.Length > 1)
        {
            foreach (var file in group)
            {
                var hidden = file.Templates.PrivateRows(file.Root);
                foreach (var row in file.Root.Types)
                {
                    if (row.Kind != DeclarationKind.Record || row.TypeParameter != null || hidden?.Contains(row.Name.Text) == true) continue;
                    if (!rows.TryAdd(row.Name.Text, row)) rows[row.Name.Text] = null;
                }
                foreach (var fn in file.Root.Functions)
                {
                    if (fn.ReturnType == null || file.Templates.FileSignature(fn, hidden)) continue;
                    if (fn.TypeParameter?.Text.Contains(',') == true) continue;
                    var table = fn.TypeParameter == null ? values : peers;
                    if (!table.TryAdd(fn.Name.Text, fn)) table[fn.Name.Text] = null;
                }
            }
        }
        // Hook names belong to their declaring namespace, never to its
        // consumers. Keep declarations for arity and incremental identity
        // without materializing a call or granting a provider.
        var reads = ImmutableDictionary.CreateBuilder<string, FunctionSyntax?>(StringComparer.Ordinal);
        foreach (var file in group)
            foreach (var hook in file.Hooks)
            {
                if (!hook.PlainRead) continue;
                string name = hook.Signature.Name.Text;
                if (!reads.TryAdd(name, hook.Signature)) reads[name] = null;
            }
        return new([.. types.Where(t => t.TypeParameter == null && t.Kind == DeclarationKind.Record)],
            [.. visible.SelectMany(f => f.Root.Functions.Where(fn =>
                fn.TypeParameter == null && fn.ReturnType != null && f.Public.Contains(fn.Name.Text)))], contextual)
        {
            Peers = peers.ToImmutable(), PeerValues = values.ToImmutable(),
            PeerRecords = rows.ToImmutable(), Reads = reads.ToImmutable()
        };
    }

    private readonly Dictionary<string, string> owners = new(StringComparer.Ordinal);
    internal string? OwnerOf(string declaration) => owners.GetValueOrDefault(declaration);

    private GiveTemplates(ImmutableArray<GiveUnit> libraries, bool binding = false)
    {
        Libraries = libraries;
        var names = new HashSet<string>(StringComparer.Ordinal);
        var types = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        var functions = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        foreach (var library in libraries)
        {
            void Register(SyntaxToken name, ImmutableHashSet<string>.Builder set)
            {
                if (!names.Add(name.Text))
                    throw library.Error(new("GV2086", $"Ambiguous imported template '{name.Text}'.", name.Span));
                set.Add(name.Text);
                owners.Add(name.Text, library.Name);
            }
            foreach (var type in library.Root.Types) Register(type.Name, types);
            foreach (var fn in library.Root.Functions)
                if (fn.TypeParameter == null)
                {
                    if (binding) owners.Add(fn.Name.Text, library.Name);
                }
                else if (binding || library.Public.Contains(fn.Name.Text)) Register(fn.Name, functions);
        }
        Records = types.ToImmutable();
        Helpers = functions.ToImmutable();
    }

    internal ParseResult Parse(LexResult tape, IReadOnlyDictionary<string, string>? labels = null,
        ImmutableHashSet<string>? peers = null)
    {
        if (IsEmpty && peers is not { Count: > 0 }) return Parser.Parse(tape, allowTypesOnly: true, give: true);
        // Reapply the same header environment when the linker relocates a file.
        ImmutableHashSet<string> Names(ImmutableHashSet<string> set) => labels == null ? set :
            set.Select(s => labels.GetValueOrDefault(s, s)).ToImmutableHashSet(StringComparer.Ordinal);
        return Parser.ParseGive(tape, true, Names(Records), Names(peers == null ? Helpers : Helpers.Union(peers)));
    }

    internal GiveTemplates Include(ImmutableArray<GiveUnit> hidden) =>
        hidden.IsEmpty ? this : new([.. Libraries, .. hidden]);

    // Keep syntax in its original file and use a temporary unit exclusively
    // for checking. The resulting functions belong to the consuming namespace
    // so local element types and validator identities do not change owners.
    internal GiveUnit Instantiate(GiveUnit consumer, GivePackage.Export[] imports, GivePackage.RecordExport[] types) =>
        Instantiate(consumer, imports.Select(i => i.Signature.Name.Text).Concat(types.Select(t => t.Type.Name.Text)));

    internal GiveUnit Instantiate(GiveUnit consumer, IEnumerable<string> importedNames)
    {
        if (IsEmpty) return consumer;
        foreach (var token in consumer.Root.Types.Select(t => t.Name)
            .Concat(consumer.Root.Functions.Select(f => f.Name)))
            if (Records.Contains(token.Text) || Helpers.Contains(token.Text))
                throw consumer.Error(new("GV2086", $"Declaration conflicts with imported template '{token.Text}'.", token.Span));

        // An importer's private names must not capture library formals.
        // Only the binding copy is renamed. The syntax used by the editor
        // and the syntax authenticated by the module pin stay byte-exact.
        var conflicts = consumer.Root.Types.Select(t => t.Name.Text)
            .Concat(consumer.Root.Functions.Select(f => f.Name.Text))
            .Concat(consumer.Hooks.Select(h => h.Signature.Name.Text))
            .Concat(importedNames)
            .Concat(Records).Concat(Helpers).ToHashSet(StringComparer.Ordinal);
        var names = consumer.Files.Concat(Libraries).SelectMany(f => f.Identifiers).ToHashSet(StringComparer.Ordinal);
        names.UnionWith(conflicts);
        int ordinal = 0;
        string Fresh()
        {
            string name;
            do { name = "GiveLocal" + (++ordinal).ToString(System.Globalization.CultureInfo.InvariantCulture); }
            while (!names.Add(name));
            return name;
        }
        // Keep internal names out of the importer's angle grammar and
        // inference. The checking copy needs their original owners for
        // private field access, even through transitive template pins.
        var bound = Libraries.Any(l => l.HasPrivateTemplates)
            ? new GiveTemplates([.. Libraries.Select(l => l.BindPrivateTemplates(Fresh))], binding: true) { Scope = Scope }
            : this;
        var root = GiveModule.Merge([consumer, .. bound.Libraries.Select(l => l.AvoidCapture(conflicts, Fresh))], 0);
        return consumer with
        {
            Templates = bound,
            Root = root with { RecordSourceNames = names.ToImmutableHashSet(StringComparer.Ordinal) }
        };
    }

    internal static void CheckPartnerArguments(GiveUnit consumer, HashSet<string> foreign)
    {
        if (foreign.Count == 0) return;
        // A scalar-only helper never reaches layout specialization. Inspect
        // normalized type arguments before merging open definitions, so a
        // library formal with the same spelling retains its lexical identity.
        foreach (var call in consumer.Root.DescendantNodes().OfType<InvocationSyntax>())
        {
            if (call.TypeArgument is not { } argument) continue;
            foreach (var name in argument.Text.Split(['<', '>', ',', '[', ']'], StringSplitOptions.RemoveEmptyEntries))
                if (foreign.Contains(name))
                    throw consumer.Error(new("GV2084",
                        $"Imported record '{name}' cannot be a private type argument in a scalar link. " +
                        "Project an owned field first or use private storage in a pure entry package without arrays.",
                        argument.Span));
        }
    }

    internal static void CheckPartnerFields(GiveUnit consumer, HashSet<string> foreign)
    {
        if (foreign.Count == 0) return;
        // As in package binding, a local wrapper cannot take ownership of
        // a foreign record merely by nesting it in an otherwise local layout.
        foreach (var type in consumer.Root.Types.Where(t => t.TypeParameter == null))
        foreach (var field in type.Fields)
            if (foreign.Contains(field.Type.Text))
                throw consumer.Error(new("GV4004", "A nested field requires an owned value or a local record.", field.Type.Span));
    }

    // Ordinary wrappers can hide a file-private template behind several
    // fields or arrays. Traverse the reverse edges once, including dormant
    // declarations. Imported public templates do not restrict their clients.
    internal HashSet<string>? PrivateRows(CompilationUnitSyntax root)
    {
        if (!root.UsesNestedRecordFields) return null;
        var queue = new Queue<string>(root.Types.Where(t => t.TypeParameter != null && !Records.Contains(t.Name.Text))
            .Select(t => t.Name.Text));
        if (queue.Count == 0) return null;
        var parents = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var type in root.Types)
        {
            if (type.TypeParameter != null || type.Kind != DeclarationKind.Record) continue;
            foreach (var member in type.Fields)
            foreach (var name in member.Type.Text.Split(['<', '>', ',', '[', ']'], StringSplitOptions.RemoveEmptyEntries))
            {
                if (!parents.TryGetValue(name, out var rows)) parents[name] = rows = [];
                rows.Add(type.Name.Text);
            }
        }
        var result = new HashSet<string>(StringComparer.Ordinal);
        while (queue.TryDequeue(out var dependency))
            if (parents.TryGetValue(dependency, out var rows))
                foreach (var name in rows)
                    if (result.Add(name)) queue.Enqueue(name);
        return result.Count == 0 ? null : result;
    }

    internal static bool ContainsRow(string type, HashSet<string>? rows) =>
        rows != null && type.Split(['<', '>', ',', '[', ']'], StringSplitOptions.RemoveEmptyEntries).Any(rows.Contains);

    // A generic helper may use a private product internally. Its peers
    // cannot receive or pass that product, even via an inferred local.
    internal bool FileSignature(FunctionSyntax function, HashSet<string>? rows = null)
    {
        bool Local(SyntaxToken? token)
        {
            if (token == null) return false;
            // Even a slot absent from the layout is part of a product's
            // identity. Check each application in the normalized spelling.
            var type = token.Text;
            for (int open = type.IndexOf('<'); open > 0; open = type.IndexOf('<', open + 1))
            {
                int start = type.AsSpan(0, open).LastIndexOfAny('<', ',') + 1;
                if (!Records.Contains(type[start..open])) return true;
            }
            return ContainsRow(type, rows);
        }
        return Local(function.ReturnType) || function.ParameterTypes.Any(Local);
    }

    private static void CheckPeerCalls(IEnumerable<GiveUnit> files)
    {
        var local = new Dictionary<string, GiveUnit>(StringComparer.Ordinal);
        foreach (var file in files)
        foreach (var fn in file.Root.Functions)
            if (fn.TypeParameter != null && file.Templates.FileSignature(fn))
                local.TryAdd(fn.Name.Text, file);
        if (local.Count == 0) return;
        foreach (var file in files)
        {
            if (file.PeerHelpers == null) continue;
            foreach (var call in file.Root.DescendantNodes().OfType<InvocationSyntax>())
                if (call.TypeArgument != null && local.TryGetValue(call.Name.Text, out var owner) &&
                    !ReferenceEquals(owner, file))
                    throw file.Error(new("GV2084",
                        "A private record application on a signature requires its declaring file.", call.Span));
        }
    }

    private sealed record Input(SourceText Source, string Name, ImmutableArray<string> Imports,
        GiveUnit? Previous, LexResult? Tokens, GiveUnit? Supplied = null);

    // Imported fields belong to pure libraries. A retained application can
    // supply a read as an ordinary lazy argument without moving the binding
    // into a library. Decide this once after parsing all declaration files,
    // before giving any namespace imported-element evidence.
    internal sealed record StorageApplication(ImmutableArray<string> Entries, bool HasStoragePins);

    private static bool PermitStorage(IEnumerable<GiveUnit> editable, IEnumerable<GiveUnit> pinned,
        StorageApplication? application, out string? reader)
    {
        reader = null;
        if (pinned.Any(f => !f.Hooks.IsEmpty || f.Imports.Contains("Give.Console"))) return false;
        foreach (var file in editable)
        {
            if (file.Imports.Contains("Give.Console")) return false;
            if (file.Hooks.IsEmpty) continue;
            // A plain receiver may belong to the explicitly selected application
            // itself. Never grant this profile to a module or an editable peer.
            if (file.Hooks.Any(h => !h.PlainRead) &&
                (application == null || application.Entries.IsDefault || application.Entries.Length != 1 ||
                 editable.Count(f => f.Name == file.Name) != 1 ||
                 file.Hooks.Any(h => !h.PlainRead &&
                     (h.Effect != Monad.Computation.Effect.Ordered || h.Resource == null || !h.Groups.IsDefault))))
                return false;
            reader ??= file.Name;
            if (file.Name != reader) return false;
        }
        if (reader == null) return true;
        if (application == null) return false;

        // A reader cannot itself be a dependency. In particular, a second
        // physical file must not smuggle a hook into a storage namespace.
        var owner = reader;
        var imported = editable.SelectMany(f => f.Imports).ToHashSet(StringComparer.Ordinal);
        if (imported.Contains(owner)) return false;
        var entries = application.Entries;
        if (entries.IsDefault)
            return editable.All(f => f.Name == owner || imported.Contains(f.Name));
        return !entries.IsEmpty && entries.All(name => name != null &&
            name.LastIndexOf('.') == owner.Length && name.StartsWith(owner, StringComparison.Ordinal));
    }

    internal static IEnumerable<GiveUnit> ParseSources(ImmutableArray<SourceText> sources,
        GiveUnit[]? previous, GiveBuildBudget budget, HashSet<string> sealedNames, IEnumerable<GiveUnit> pinned, bool archived = false,
        ImportedStorage storage = ImportedStorage.None, StorageApplication? application = null,
        IReadOnlyDictionary<SourceText, SyntaxTree>? documents = null)
    {
        var inputs = new List<Input>();
        foreach (var source in sources)
        {
            budget.Cancellation.ThrowIfCancellationRequested();
            var prior = previous?.FirstOrDefault(f => f.Source.Text == source.Text && f.Source.Path == source.Path);
            // Supplying syntax is authoritative even when two documents have
            // identical printed text. Never replace a new tree with an old
            // parse or let an import change trigger a parse of a supplied tree.
            if (documents != null)
            {
                var supplied = documents[source].Unit!;
                if (!ReferenceEquals(prior?.Root, supplied.Root)) prior = null;
                inputs.Add(new(source, supplied.Name, supplied.Imports, prior, null, supplied));
                continue;
            }
            if (prior != null)
            {
                inputs.Add(new(source, prior.Name, prior.Imports, prior, null));
                continue;
            }
            var tokens = archived ? GiveModule.LexLegacyLoops(source) : Lexer.LexGive(source.Text);
            try
            {
                var header = GiveUnit.Header(source, tokens);
                inputs.Add(new(source, header.Name, header.Imports, null, tokens));
            }
            catch (GiveSourceError e) { throw e.Invalid(); }
        }
        var groups = inputs.GroupBy(i => i.Name, StringComparer.Ordinal)
            .Select(g => (g.Key, Files: g.ToArray(), Imports: g.SelectMany(i => i.Imports)
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray())).ToArray();
        var libraries = pinned.Where(u => u.TemplateLibrary).ToDictionary(u => u.Name, StringComparer.Ordinal);
        var results = new Dictionary<Input, GiveUnit>(ReferenceEqualityComparer.Instance);
        long expanded = 0;
        foreach (var group in groups.OrderBy(g => g.Imports.Length > 0))
        {
            if (sealedNames.Contains(group.Key)) throw new InvalidDataException($"Cannot extend sealed namespace '{group.Key}'.");
            var imported = group.Imports.Where(libraries.ContainsKey).Select(n => libraries[n]).ToImmutableArray();
            // Bound actual template replication independently from unique
            // source admission. No part of a failed expansion reaches Emit.
            foreach (var library in imported)
            {
                expanded += GiveProject.SourceByteCount(library.Source);
                if (expanded > budget.SourceBytes)
                    throw new InvalidDataException("Imported template expansion exceeds --source-bytes.");
            }
            var environment = imported.IsEmpty ? None : new GiveTemplates(imported);
            // Collect headers once, and only if a caller needed the extra
            // names. A changed declaration set invalidates that syntax even
            // when the calling file itself is byte-for-byte unchanged.
            ImmutableHashSet<string>? headers = null;
            ImmutableHashSet<string> PeerHeaders() => headers ??= group.Files.SelectMany(input =>
                (input.Supplied ?? input.Previous) is { } tree ? tree.Root.Functions
                    .Where(f => f.TypeParameter != null).Select(f => f.Name.Text) :
                    Parser.HelperHeaders(input.Tokens!)).ToImmutableHashSet(StringComparer.Ordinal);
            foreach (var input in group.Files)
            {
                budget.Cancellation.ThrowIfCancellationRequested();
                var unit = input.Previous;
                if (unit == null || unit.TemplateLibrary && (group.Files.Length != 1 || group.Imports.Length != 0) ||
                    unit.PeerHelpers is { } old && (group.Files.Length == 1 || !old.SetEquals(PeerHeaders())) ||
                    !unit.Templates.Libraries.SequenceEqual<GiveUnit>(imported, ReferenceEqualityComparer.Instance))
                {
                    try
                    {
                        bool library = group.Imports.Length == 0 && group.Files.Length == 1;
                        unit = input.Supplied != null
                            ? input.Supplied.InEnvironment(environment, library)
                            : GiveUnit.ParseCore(input.Source, input.Tokens, environment, library,
                                group.Files.Length == 1 ? null : PeerHeaders);
                    }
                    catch (GiveSourceError e) { throw e.Invalid(); }
                }
                if (unit.TemplateLibrary) libraries.Add(unit.Name, unit);
                results.Add(input, unit);
            }
            if (group.Files.Any(i => results[i].PeerHelpers != null))
                CheckPeerCalls(group.Files.Select(i => results[i]));
        }
        // Resolve ordinary imports after parsing every physical file. A
        // dependency can follow its caller or change between warm binds.
        string? reader = null;
        bool retainedFields = storage != ImportedStorage.None &&
            PermitStorage(results.Values, pinned, application, out reader);
        if (!retainedFields && application is { HasStoragePins: true })
            throw new InvalidDataException(GiveModule.OwnerRequirement);
        var namespaces = pinned.Concat(results.Values).ToLookup(f => f.Name, StringComparer.Ordinal);
        foreach (var group in groups)
        {
            var direct = group.Imports.SelectMany(name => namespaces[name]).ToArray();
            var users = group.Files.Select(i => results[i]).ToArray();
            var scope = Evidence(users, direct);
            if (retainedFields && group.Key != reader && !scope.Records.IsEmpty && (storage >= ImportedStorage.Arrays ||
                users.All(f => !f.Root.UsesArrays) && !users[0].Templates.HasArrayTemplates))
                scope = scope with
                {
                    RetainedElements = scope.Records.Select(r => r.Name.Text).ToImmutableHashSet(StringComparer.Ordinal)
                };
            foreach (var input in group.Files)
            {
                var file = results[input];
                results[input] = file.Templates.WithEvidence(file, scope);
            }
        }
        foreach (var input in inputs) yield return results[input];
    }
}
