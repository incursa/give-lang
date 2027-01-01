// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;
using static Monad.Compiler.TokenKind;

namespace Monad.Compiler;

/// <summary>A source-local parse or binding failure. Package loaders preserve it
/// as the inner exception of InvalidDataException for diagnostic consumers.</summary>
public sealed class GiveSourceError : Exception
{
    public SourceText File { get; }
    public Diagnostic Issue { get; }

    internal GiveSourceError(SourceText file, Diagnostic issue) : base(file.Format(issue)) =>
        (File, Issue) = (file, issue);

    internal InvalidDataException Invalid() => new(Message, this);
}

/// <summary>The optional package header on a Give source unit. Preserve the original
/// token spans when handing ordinary function declarations to the shared parser.</summary>
internal sealed record GiveUnit(SourceText Source, string Name, ImmutableArray<string> Imports,
    ImmutableArray<GiveHook> Hooks, ImmutableHashSet<string> Public, CompilationUnitSyntax Root)
{
    internal ImmutableHashSet<string> Internal { get; private init; } = ImmutableHashSet<string>.Empty;
    internal ImmutableHashSet<string> PublicTheorems { get; private init; } = ImmutableHashSet<string>.Empty;
    internal ImmutableHashSet<string> InternalTheorems { get; private init; } = ImmutableHashSet<string>.Empty;

    // The proof vocabulary is never a runtime signature or overload.
    internal GiveUnit WithoutTheorems() => Root.Theorems.IsEmpty ? this :
        this with { Root = Root with { Theorems = [] } };

    internal bool Exposes(string name, bool samePackage = true) =>
        Public.Contains(name) || samePackage && Internal.Contains(name);

    // The retained binder checks the complete element and its owner. Public
    // records can carry these same typed collections through a larger value.
    private static IEnumerable<FieldSyntax> CollectionFields(TypeDeclarationSyntax type) =>
        type.IsUnion ? type.Cases.SelectMany(option => option.Parameters) : type.Fields;

    internal static IEnumerable<SyntaxToken> ArrayFields(CompilationUnitSyntax root, ImmutableHashSet<string> visible) =>
        root.Types.Where(t => visible.Contains(t.Name.Text) && t.Kind == DeclarationKind.Record && t.TypeParameter == null)
            .SelectMany(t => CollectionFields(t).Where(f => !f.IsPrivate).Select(f => f.Type))
            .Where(t => t.Text.EndsWith("[]", StringComparison.Ordinal) && SyntaxFacts.IsValidIdentifier(t.Text.AsSpan()[..^2]));

    // Choose the profile from the whole namespace, including dormant
    // declarations and types in sibling files. A flat T[] keeps its old pin.
    internal static ImportedStorage CollectionProfile(IEnumerable<GiveUnit> files)
    {
        var elements = new Stack<string>();
        var profile = ImportedStorage.RecordArrays;
        foreach (var file in files)
        {
            if (file.TemplateLibrary) continue;
            foreach (var port in FunctionArrays(file.Root, file.Public)) elements.Push(port.Text[..^2]);
            foreach (var field in ArrayFields(file.Root, file.Public))
            {
                profile = ImportedStorage.StructuredArrays;
                elements.Push(field.Text[..^2]);
            }
        }
        if (elements.Count == 0) return ImportedStorage.None;
        var types = files.SelectMany(f => f.Root.Types).ToLookup(t => t.Name.Text, StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (elements.TryPop(out var element))
        {
            if (!visited.Add(element)) continue;
            foreach (var type in types[element])
            foreach (var field in CollectionFields(type))
            {
                if (field.Type.Text.EndsWith("[]", StringComparison.Ordinal)) return ImportedStorage.NestedArrays;
                if (!types.Contains(field.Type.Text)) continue;
                profile = ImportedStorage.StructuredArrays;
                elements.Push(field.Type.Text);
            }
        }
        return profile;
    }

    internal static IEnumerable<SyntaxToken> FunctionArrays(CompilationUnitSyntax root, ImmutableHashSet<string> visible) =>
        root.Functions.Where(f => visible.Contains(f.Name.Text) && f.Name.Text != "main" && f.MutParameter == null &&
            f.ConstantKeyword == null && f.TypeParameter == null)
        .SelectMany(f => f.ParameterTypes.Append(f.ReturnType!))
        .Where(t => t.Text.EndsWith("[]", StringComparison.Ordinal) && SyntaxFacts.IsValidIdentifier(t.Text.AsSpan()[..^2]));

    internal static IEnumerable<SyntaxToken> ArrayPorts(CompilationUnitSyntax root, ImmutableHashSet<string> visible) =>
        FunctionArrays(root, visible).Concat(ArrayFields(root, visible));

    internal bool HasArrayPorts => !TemplateLibrary && ArrayPorts(Root, Public).Any();

    // A method can narrow the enclosing type's visibility, never widen it.
    // Hidden methods are implementation details. Fields have the visibility
    // of the constructor and projection until a separate field rule exists.
    internal static void CheckSignatures(CompilationUnitSyntax root, ImmutableHashSet<string> visible,
        ImmutableHashSet<string> package, Action<SyntaxToken, bool> check)
    {
        void Signature(FunctionSyntax fn, bool isPublic)
        {
            if (fn.MutParameter == null) check(fn.ReturnType!, isPublic);
            foreach (var p in fn.ParameterTypes) check(p, isPublic);
        }
        foreach (var type in root.Types)
        {
            bool isPublic = visible.Contains(type.Name.Text);
            if (!isPublic && !package.Contains(type.Name.Text)) continue;
            foreach (var field in type.Fields) check(field.Type, isPublic);
            foreach (var member in type.Members)
                if (member.VisibleMember(true))
                    Signature(member, isPublic && member.VisibleMember(false));
        }
        foreach (var fn in root.Functions)
            if (visible.Contains(fn.Name.Text) || package.Contains(fn.Name.Text))
                Signature(fn, visible.Contains(fn.Name.Text));
    }

    internal GiveTemplates Templates { get; init; } = GiveTemplates.None;
    internal bool UsesInferredCalls => DataCompiler.UsesInferredCalls(Root, Templates);
    internal bool TemplateLibrary { get; private init; }
    internal bool HasPrivateTemplates => TemplateLibrary && Root.Functions.Any(f => !Public.Contains(f.Name.Text));
    internal bool HasScalarHelpers => TemplateLibrary && Root.Functions.Any(f => f.TypeParameter == null);
    internal ImmutableHashSet<string>? PeerHelpers { get; private init; }
    private ImmutableArray<SyntaxToken> Body { get; init; }
    // Combined namespaces retain the token tapes in their physical files.
    internal IEnumerable<string> Identifiers => Parts.IsEmpty
        ? Body.Where(t => t.Kind == Identifier).Select(t => t.Text)
        : Parts.SelectMany(file => file.Identifiers);

    internal ImmutableArray<GiveUnit> Parts { get; private init; } = [];
    internal IEnumerable<GiveUnit> Files => Parts.IsEmpty ? [this] : Parts;

    // A package binds once per namespace. Assemble immutable syntax, never
    // re-lex a concatenation of unrelated headers or resolve names by path.
    internal static GiveUnit Combine(ImmutableArray<GiveUnit> files)
    {
        if (files.Length == 1) return files[0];
        var first = files[0];
        var root = GiveModule.Merge(files, 0);
        // Angle syntax is parsed separately in each file. Only a source
        // package can close layouts here. Keep module merging unchanged.
        if (root.UsesGenericRecords || root.UsesArrays)
            root = root with { RecordSourceNames = files.SelectMany(f => f.Identifiers)
                .ToImmutableHashSet(StringComparer.Ordinal) };
        var imports = files.SelectMany(f => f.Imports).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        // Headers are parsed separately from the bodies relocated in Merge.
        // The binder must see the same offsets for both. Keep per-file syntax
        // unchanged for lookup, diagnostics and reuse after a source edit.
        var hooks = ImmutableArray.CreateBuilder<GiveHook>();
        int offset = 0;
        foreach (var file in files)
        {
            foreach (var hook in file.Hooks) hooks.Add(hook.Relocate(offset));
            offset += file.Source.Text.Length + 1;
        }
        var visible = files.SelectMany(f => f.Public).ToImmutableHashSet(StringComparer.Ordinal);
        return new(new(string.Join("\n", files.Select(f => f.Source.Text)), first.Name),
            first.Name, [.. imports], hooks.DrainToImmutable(), visible, root)
            { Parts = files, Templates = first.Templates, Internal = files.SelectMany(f => f.Internal).ToImmutableHashSet(StringComparer.Ordinal) };
    }

    internal InvalidDataException Error(Diagnostic issue)
    {
        int start = issue.Span.Start;
        foreach (var file in Files.Concat(Templates.Libraries))
        {
            if (start <= file.Source.Text.Length)
            {
                // A diagnostic about the entire combined unit can extend
                // into later files. Only the first part belongs to this file.
                int length = Math.Min(issue.Span.Length, file.Source.Text.Length - start);
                return new GiveSourceError(file.Source, issue with { Span = new(start, length) }).Invalid();
            }
            start -= file.Source.Text.Length + 1;
        }
        return new InvalidDataException(issue.Message);
    }

    internal static GiveUnit Parse(SourceText source)
    {
        try { return ParseCore(source); }
        catch (GiveSourceError error) { throw error.Invalid(); }
    }

    // Only a physical header can identify the single import in a direct link.
    internal TextSpan FirstImportSpan { get; private init; }

    internal static (string Name, ImmutableArray<string> Imports, int After, TextSpan FirstImport)
        Header(SourceText source, LexResult lex)
    {
        if (!lex.Diagnostics.IsEmpty) throw new GiveSourceError(source, lex.Diagnostics[0]);
        var tokens = lex.Tokens;
        int index = 0;
        SyntaxToken Here() => tokens[index];
        GiveSourceError Error(string message) => new(source, new("GV4001", message, Here().Span));
        SyntaxToken Take(TokenKind kind) => Here().Kind == kind ? tokens[index++] : throw Error($"Expected {kind}.");
        bool Eat(string text)
        {
            if (Here().Text != text) return false;
            index++;
            return true;
        }
        string Path(out TextSpan span)
        {
            var first = Take(Identifier);
            string path = first.Text;
            while (Eat("."))
            {
                path += "." + Take(Identifier).Text;
                if (path.Length > 198) throw Error("Namespace exceeds 198 characters.");
            }
            span = TextSpan.FromBounds(first.Span.Start, tokens[index - 1].Span.End);
            Take(Semicolon);
            return path;
        }
        if (!Eat("namespace")) throw Error("Expected a namespace declaration.");
        string name = Path(out _);
        TextSpan firstImport = default;
        var imports = ImmutableArray.CreateBuilder<string>();
        while (Eat("import"))
        {
            string other = Path(out var span);
            if (other == name || imports.Contains(other) || imports.Count == 63)
                throw Error("Expected distinct imported namespaces.");
            imports.Add(other);
            if (imports.Count == 1) firstImport = span;
        }
        return (name, imports.ToImmutable(), index, firstImport);
    }

    // Keep the source span for standalone editor and project diagnostics.
    internal static GiveUnit ParseCore(SourceText source, LexResult? tokensAndTrivia = null,
        GiveTemplates? environment = null, bool libraryAllowed = false,
        Func<ImmutableHashSet<string>>? peerHeaders = null)
    {
        bool standalone = environment == null;
        environment ??= GiveTemplates.None;
        var lex = tokensAndTrivia ?? Lexer.LexGive(source.Text);
        var (name, imports, index, firstImport) = Header(source, lex);
        var tokens = lex.Tokens;
        SyntaxToken Here() => tokens[index];
        GiveSourceError Error(string message) => new(source, new("GV4001", message, Here().Span));
        SyntaxToken Take(TokenKind kind) => Here().Kind == kind ? tokens[index++] : throw Error($"Expected {kind}.");
        bool Eat(string text)
        {
            if (Here().Text != text) return false;
            index++;
            return true;
        }
        var hooks = ImmutableArray.CreateBuilder<GiveHook>();
        while (Here().Text is "read" or "ordered")
        {
            var start = Take(Identifier);
            string? resource = start.Text == "ordered" ? Take(Identifier).Text : null;
            ImmutableArray<string> groups = default;
            if (resource != null && Eat("("))
            {
                var claims = ImmutableArray.CreateBuilder<string>();
                do
                {
                    string group = Take(Identifier).Text;
                    if (claims.Count == 16 || claims.Contains(group))
                        throw Error("Expected 1..16 distinct resource groups.");
                    claims.Add(group);
                } while (Eat(","));
                Take(CloseParen);
                groups = claims.ToImmutable();
            }
            var result = Take(Identifier);
            var method = Take(Identifier);
            Take(OpenParen);
            var types = ImmutableArray.CreateBuilder<SyntaxToken>();
            var parameters = ImmutableArray.CreateBuilder<SyntaxToken>();
            if (!Eat(")"))
            {
                do
                {
                    types.Add(Take(Identifier));
                    parameters.Add(Take(Identifier));
                } while (Eat(","));
                Take(CloseParen);
            }
            var end = Take(Semicolon);
            if (parameters.Select(p => p.Text).Distinct().Count() != parameters.Count)
                throw Error("Repeated host parameter.");
            var signature = new FunctionSyntax(method, parameters.ToImmutable(), [], [],
                TextSpan.FromBounds(start.Span.Start, end.Span.End))
                { ParameterTypes = types.ToImmutable(), ReturnType = result };
            hooks.Add(new(signature, resource == null ? Effect.Read : Effect.Ordered, resource, groups));
        }

        var body = ImmutableArray.CreateBuilder<SyntaxToken>();
        var starts = new HashSet<int>();
        var packageStarts = new HashSet<int>();
        int depth = 0;
        bool begin = true;
        while (Here().Kind != EndOfFile)
        {
            // A previously legal result type named internal is still a type
            // in "internal Make(...)". The modifier needs another declaration.
            if (begin && (Here().Text is "public" or "private" ||
                Here().Text == "internal" && index + 2 < tokens.Length && tokens[index + 2].Kind != OpenParen))
            {
                string access = tokens[index++].Text;
                if (Here().Kind == EndOfFile) throw Error("Expected a declaration after visibility.");
                if (access == "public") starts.Add(Here().Span.Start);
                if (access == "internal") packageStarts.Add(Here().Span.Start);
            }
            var t = tokens[index++];
            body.Add(t);
            if (t.Kind == OpenBrace) depth++;
            if (t.Kind == CloseBrace) depth--;
            begin = depth == 0 && t.Kind is CloseBrace or Semicolon;
        }
        body.Add(Here());
        var tape = new LexResult(body.DrainToImmutable(), []);
        var parsed = environment.Parse(tape);
        // Give an old valid expression its original interpretation. Only a
        // failed parse can opt a file into the namespace helper grammar.
        ImmutableHashSet<string>? peers = null;
        if (!parsed.Diagnostics.IsEmpty && peerHeaders?.Invoke() is { Count: > 0 } names)
        {
            // Report errors in the grammar that knows the declaration.
            // Otherwise a valid Id<int> can obscure a later missing argument.
            peers = names;
            parsed = environment.Parse(tape, peers: peers);
        }
        if (!parsed.Diagnostics.IsEmpty) throw new GiveSourceError(source, parsed.Diagnostics[0]);
        var unit = Complete(source, name, imports, firstImport, hooks.ToImmutable(), tape.Tokens,
            parsed.Root, starts, packageStarts, environment, libraryAllowed, peers);
        // A single source with no imports may be packed directly. It needs
        // the same hook evidence that ParseSources builds for a namespace.
        return standalone && !unit.Hooks.IsEmpty && imports.IsEmpty
            ? environment.WithEvidence(unit, GiveTemplates.Evidence([unit], []))
            : unit;
    }

    // Both frontends supply syntax. Visibility, template and storage
    // validation belongs here, irrespective of how the nodes were produced.
    internal static GiveUnit Complete(SourceText source, string name, ImmutableArray<string> imports,
        TextSpan firstImport, ImmutableArray<GiveHook> hooks, ImmutableArray<SyntaxToken> body,
        CompilationUnitSyntax root, HashSet<int> starts, HashSet<int> packageStarts,
        GiveTemplates environment, bool libraryAllowed = false, ImmutableHashSet<string>? peers = null)
    {
        GiveSourceError Error(string message) => new(source, new("GV4001", message, body[^1].Span));
        ImmutableHashSet<string> Select(HashSet<int> offsets) =>
            root.Functions.Where(f => offsets.Contains(f.Span.Start)).Select(f => f.Name.Text)
            .Concat(root.Types.Where(t => offsets.Contains(t.Span.Start)).Select(t => t.Name.Text))
            .ToImmutableHashSet(StringComparer.Ordinal);
        // A private scalar helper stays in its original template file. It
        // can neither instantiate open definitions nor introduce a new port.
        var templates = root.Functions.Where(f => f.TypeParameter != null).Select(f => f.Name.Text)
            .Concat(root.Types.Where(t => t.TypeParameter != null).Select(t => t.Name.Text))
            .ToHashSet(StringComparer.Ordinal);
        bool IsScalarHelper(FunctionSyntax f) =>
            f.Name.Text != "main" && f.ConstantKeyword == null && f.MutKeyword == null &&
            f.SerialKeyword == null && f.ReturnType != null &&
            f.ParameterTypes.Append(f.ReturnType).All(p => p.Text is "int" or "text" or "string" or "bool" || DataCompiler.FixedWord(p.Text)) &&
            !f.DescendantNodes().OfType<InvocationSyntax>().Any(c => c.TypeArgument != null || templates.Contains(c.Name.Text));
        bool library = libraryAllowed && hooks.Length == 0 && imports.IsEmpty && root.UsesClosedGenerics &&
            root.Types.All(t => t.TypeParameter != null && starts.Contains(t.Span.Start)) &&
            root.Functions.All(f => !packageStarts.Contains(f.Span.Start) &&
                (f.TypeParameter != null || !starts.Contains(f.Span.Start) && IsScalarHelper(f))) &&
            (root.Functions.IsEmpty || root.Functions.Any(f => starts.Contains(f.Span.Start)));
        if (library)
            foreach (var token in root.Types.SelectMany(t => new[] { t.Name, t.TypeParameter! })
                .Concat(root.Functions.SelectMany(f => new[] { f.Name, f.TypeParameter }).OfType<SyntaxToken>()))
                if (token.Text.Split(',').Any(part => part.Length > DataCompiler.MaxPublicNameLength))
                    throw new GiveSourceError(source, new("GV2085",
                        $"Template names and type parameters cannot exceed {DataCompiler.MaxPublicNameLength} characters.", token.Span));
        foreach (var f in root.Functions)
            if (!library && f.TypeParameter != null && (starts.Contains(f.Span.Start) || packageStarts.Contains(f.Span.Start)))
                throw new GiveSourceError(source, new("GV2085", "Generic helpers must be private.", f.Name.Span));
        var exposed = Select(starts);
        var local = Select(packageStarts);
        ImmutableHashSet<string> Proofs(HashSet<int> offsets) =>
            root.Theorems.Where(t => offsets.Contains(t.Span.Start)).Select(t => t.Name.Text)
                .ToImmutableHashSet(StringComparer.Ordinal);
        var published = Proofs(starts);
        var internalProofs = Proofs(packageStarts);
        var runtime = root.Theorems.IsEmpty ? root : root with { Theorems = [] };
        if (!library && (runtime.UsesGenericRecords || runtime.UsesArrays || !environment.Records.IsEmpty))
        {
            foreach (var type in root.Types)
                if (type.TypeParameter != null && (exposed.Contains(type.Name.Text) || local.Contains(type.Name.Text)))
                    throw new GiveSourceError(source, new("GV2085", "Generic records must be private.", type.Name.Span));
            var ports = ArrayPorts(root, exposed).ToHashSet();
            CheckSignatures(root, exposed, local, (token, _) =>
            {
                if (token?.Text.EndsWith("[]", StringComparison.Ordinal) == true && (hooks.Length != 0 || !ports.Contains(token)))
                    throw new GiveSourceError(source, new("GV4011", "An owned array cannot cross this signature. Export a checked operation on its elements.", token.Span));
                if (token?.Text.Contains('<') == true)
                    throw new GiveSourceError(source, new("GV4011", "A private generic record cannot cross this signature.", token.Span));
            });
            // Recheck the merged unit during closure. Its hook, private
            // storage and any local template can live in different files.
            if (hooks.Length != 0 && (hooks.Any(h => !h.PlainRead) ||
                runtime.Types.Any(t => t.TypeParameter != null)))
                throw new GiveSourceError(source, new("GV2085", GiveHook.StorageConflict, hooks[0].Signature.Name.Span));
        }
        if (exposed.Count + published.Count != starts.Count) throw Error("Expected distinct public declarations.");
        if (local.Count + internalProofs.Count != packageStarts.Count) throw Error("Expected distinct internal declarations.");
        return new(source, name, imports, hooks, exposed, root)
            { FirstImportSpan = firstImport, Body = body, Internal = local, Templates = environment, TemplateLibrary = library,
              PeerHelpers = peers,
              PublicTheorems = published, InternalTheorems = internalProofs };
    }

    // A tree supplied to a new project retains its exact declarations.
    // Recheck its interfaces under the actual set of imports.
    internal GiveUnit InEnvironment(GiveTemplates environment, bool libraryAllowed)
    {
        var exposed = new HashSet<int>();
        var local = new HashSet<int>();
        foreach (var (token, span) in Root.Functions.Select(f => (f.Name, f.Span))
            .Concat(Root.Types.Select(t => (t.Name, t.Span)))
            .Concat(Root.Theorems.Select(t => (t.Name, t.Span))))
        {
            if (Public.Contains(token.Text) || PublicTheorems.Contains(token.Text)) exposed.Add(span.Start);
            if (Internal.Contains(token.Text) || InternalTheorems.Contains(token.Text)) local.Add(span.Start);
        }
        return Complete(Source, Name, Imports, FirstImportSpan, Hooks, Body, Root, exposed, local,
            environment, libraryAllowed, PeerHelpers);
    }

    // The library was already checked with no consumer scope. Mark just
    // the bound occurrences. A field called T or items stays a field even
    // when a variable of the same spelling needs a new binding name.
    internal GiveUnit AvoidCapture(HashSet<string> conflicts, Func<string> fresh)
    {
        var edits = new Dictionary<int, string>();
        Dictionary<int, int>? positions = null;

        Dictionary<string, string> Renames(IEnumerable<string> bindings)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var key in bindings)
                if (conflicts.Contains(key) && !map.ContainsKey(key)) map.Add(key, fresh());
            return map;
        }

        void Reference(SyntaxToken? token, Dictionary<string, string> map)
        {
            if (token != null && map.TryGetValue(token.Text, out string? name)) edits[token.Span.Start] = name;
        }

        // Open slots can contain two variables, comments and a merged >>
        // token. Match identifiers in the original span only. A field name
        // outside that span must retain its original spelling.
        void TypeSlot(SyntaxToken token, Dictionary<string, string> variables)
        {
            if (variables.Count == 0) return;
            positions ??= Body.Index().ToDictionary(p => p.Item.Span.Start, p => p.Index);
            for (int p = positions[token.Span.Start]; p < Body.Length && Body[p].Span.Start < token.Span.End; p++)
                if (Body[p].Kind == Identifier) Reference(Body[p], variables);
        }

        foreach (var type in Root.Types)
        {
            if (type.TypeParameter is not { } parameter) continue;
            var variables = Renames(parameter.Text.Split(','));
            TypeSlot(parameter, variables);
            foreach (var field in type.Fields) TypeSlot(field.Type, variables);
        }
        foreach (var fn in Root.Functions)
        {
            var variables = Renames(fn.TypeParameter?.Text.Split(',') ?? []);
            if (fn.TypeParameter is { } parameter) TypeSlot(parameter, variables);
            foreach (var type in fn.ParameterTypes.Append(fn.ReturnType!)) TypeSlot(type, variables);
            var bindings = fn.Parameters.Select(p => p.Text).Concat(fn.DescendantNodes()
                .OfType<StatementSyntax>().Where(s => s is LetSyntax or RepeatSyntax or LoopSyntax).Select(s => s.Name.Text));
            var values = Renames(bindings);
            if (variables.Count == 0 && values.Count == 0) continue;
            foreach (var arg in fn.Parameters) Reference(arg, values);
            foreach (var node in fn.DescendantNodes())
                switch (node)
                {
                    case ReferenceSyntax r: Reference(r.Name, values); break;
                    case LetSyntax { DeclaredType: { } type } declaration:
                        TypeSlot(type, variables);
                        Reference(declaration.Name, values);
                        break;
                    case LetSyntax or AssignmentSyntax when node is StatementSyntax local:
                        Reference(local.Name, values);
                        break;
                    case RepeatSyntax loop:
                        if (loop.DeclaredType is { } itemType) TypeSlot(itemType, variables);
                        Reference(loop.Name, values);
                        Reference(loop.TestName, values);
                        Reference(loop.IncrementName, values);
                        break;
                    case LoopSyntax loop:
                        if (loop.DeclaredType is { } loopType) TypeSlot(loopType, variables);
                        Reference(loop.Name, values);
                        Reference(loop.TestName, values);
                        Reference(loop.IncrementName, values);
                        Reference(loop.Target, values);
                        break;
                    case InvocationSyntax { TypeArgument: { } actual }: TypeSlot(actual, variables); break;
                    case InvocationSyntax { IsMember: false } call when values.ContainsKey(call.Name.Text):
                        Reference(call.Name, values);
                        break;
                    case InvocationSyntax call when call.Name.Text.EndsWith("[]", StringComparison.Ordinal):
                        TypeSlot(call.Name, variables);
                        break;
                }
        }
        if (edits.Count == 0) return this;
        return this with { Body = [.. Body.Select(t => edits.TryGetValue(t.Span.Start, out var name)
            ? t with { Text = name } : t)] };
    }

    // Preserve source coordinates when sharing one semantic snapshot. Only
    // resolved names change. Field labels and member selectors stay untouched.
    internal CompilationUnitSyntax Relocate(int offset, IReadOnlyDictionary<string, string>? names,
        IReadOnlySet<string>? declaredTypes, IReadOnlySet<string>? compositeConflicts = null)
        => RelocateCore(offset, names, declaredTypes, compositeConflicts).Root;

    // A private helper is checked in the original library. Only its
    // declaration and calls in that same file receive a binding-local name.
    // Keep spelling, positions and the public environment of the source
    // snapshot intact for inference, diagnostics and the editor.
    internal GiveUnit BindPrivateTemplates(Func<string> fresh)
    {
        if (!HasPrivateTemplates) return this;
        var labels = Root.Functions.Where(f => !Public.Contains(f.Name.Text))
            .ToDictionary(f => f.Name.Text, _ => fresh(), StringComparer.Ordinal);
        var sites = new Dictionary<int, string>();
        foreach (var f in Root.Functions)
        {
            if (labels.TryGetValue(f.Name.Text, out var label)) sites.Add(f.Name.Span.Start, label);
            foreach (var call in f.DescendantNodes().OfType<InvocationSyntax>())
                if (!call.IsMember && labels.TryGetValue(call.Name.Text, out var target))
                    sites[call.Name.Span.Start] = target;
        }
        ImmutableArray<SyntaxToken> tape = [.. Body.Select(t => sites.TryGetValue(t.Span.Start, out var label)
            ? t with { Text = label } : t)];
        var parsed = Templates.Parse(new(tape, []));
        if (!parsed.Diagnostics.IsEmpty) throw Error(parsed.Diagnostics[0]);
        return this with { Root = parsed.Root, Body = tape };
    }

    // Private copies of open dependencies must keep their token tape in
    // sync with the bound names. Later capture avoidance reads both.
    internal GiveUnit HideTemplates(IReadOnlyDictionary<string, string> labels)
    {
        var renamed = RelocateCore(0, labels, Root.Types.Select(t => t.Name.Text)
            .ToHashSet(StringComparer.Ordinal), null);
        return this with { Root = renamed.Root, Body = renamed.Body,
            Public = labels.Values.ToImmutableHashSet(StringComparer.Ordinal) };
    }

    private (CompilationUnitSyntax Root, ImmutableArray<SyntaxToken> Body) RelocateCore(int offset,
        IReadOnlyDictionary<string, string>? names, IReadOnlySet<string>? declaredTypes,
        IReadOnlySet<string>? compositeConflicts)
    {
        var references = new Dictionary<int, string>();
        void Mark(SyntaxToken? token)
        {
            if (token != null && names?.TryGetValue(token.Text, out var label) == true)
                references[token.Span.Start] = label;
        }
        Dictionary<int, int>? positions = null;
        void MarkType(SyntaxToken? token, bool argument = false)
        {
            if (token == null) return;
            if (token.Text.Contains('<') || argument && token.Text.Contains(',') ||
                token.Text.EndsWith("[]", StringComparison.Ordinal))
            {
                // Composite names can contain comments and arbitrary spacing.
                // Resolve the original identifiers, including the argument
                // in a closed annotation such as Series<Amount>.
                positions ??= Body.Index().ToDictionary(p => p.Item.Span.Start, p => p.Index);
                for (int i = positions[token.Span.Start]; i < Body.Length && Body[i].Span.Start < token.Span.End; i++)
                    if (Body[i].Kind == Identifier) MarkPart(Body[i], true);
            }
            else MarkPart(token, argument);
        }
        void MarkPart(SyntaxToken part, bool composite)
        {
            // A hidden helper can have the same spelling as a contextual type.
            if ((part.Text == "string" || Integral.Extended(part.Text)) && declaredTypes?.Contains(part.Text) != true)
            {
                if (composite && compositeConflicts?.Contains(part.Text) == true)
                    references[part.Span.Start] = part.Text == "string" ? "text" : "#" + part.Text;
                return;
            }
            Mark(part);
        }
        if (names != null)
        {
            foreach (var fn in Root.Functions) Mark(fn.Name);
            foreach (var node in Root.DescendantNodes())
                switch (node)
                {
                    case TypeDeclarationSyntax type:
                        Mark(type.Name);
                        Mark(type.BaseType);
                        foreach (var token in type.Interfaces.Concat(type.Requirements).Concat(type.Operations)) Mark(token);
                        break;
                    case FieldSyntax field: MarkType(field.Type); break;
                    case LetSyntax local: MarkType(local.DeclaredType); break;
                    case LoopSyntax loop: MarkType(loop.DeclaredType); break;
                    case RepeatSyntax repeat: MarkType(repeat.DeclaredType); break;
                    case FunctionSyntax f:
                        if (f.MutParameter == null) MarkType(f.ReturnType);
                        foreach (var token in f.ParameterTypes) MarkType(token);
                        break;
                    case LambdaSyntax lambda:
                        foreach (var token in lambda.ParameterTypes) MarkType(token);
                        break;
                    case ConditionSyntax test: Mark(test.TestType); break;
                    case TypeTestExpressionSyntax test: Mark(test.Target); break;
                    case ReferenceSyntax reference: Mark(reference.Name); break;
                    case InvocationSyntax { IsMember: false } call:
                        if (call.Name.Text.EndsWith("[]", StringComparison.Ordinal)) MarkType(call.Name);
                        else Mark(call.Name);
                        MarkType(call.TypeArgument, argument: true);
                        break;
                    case OverrideSyntax provider: Mark(provider.Operation); Mark(provider.Implementation); break;
                    case OperationSyntax operation: Mark(operation.Signature.Name); Mark(operation.Default); break;
                }
        }
        ImmutableArray<SyntaxToken> tape = [.. Body.Select(t => t with
        {
            Span = new(t.Span.Start + offset, t.Span.Length),
            Text = references.GetValueOrDefault(t.Span.Start, t.Text)
        })];
        var result = Templates.Parse(new(tape, []), names, PeerHelpers);
        if (!result.Diagnostics.IsEmpty) throw new InvalidDataException(result.Diagnostics[0].Message);
        return (result.Root, tape);
    }
}

internal sealed record GiveHook(FunctionSyntax Signature, Effect Effect, string? Resource, ImmutableArray<string> Groups)
{
    internal const string StorageConflict =
        "Keep ordered hooks and local record templates separate from storage in a read library.";

    internal bool PlainRead => Effect == Effect.Read && Resource == null && Groups.IsDefault;

    internal GiveHook Relocate(int offset)
    {
        if (offset == 0) return this;
        TextSpan Shift(TextSpan span) => new(span.Start + offset, span.Length);
        SyntaxToken Move(SyntaxToken token) => token with
        {
            Span = Shift(token.Span),
            LeadingTrivia = [.. token.LeadingTrivia.Select(t => t with { Span = Shift(t.Span) })]
        };
        return this with
        {
            Signature = Signature with
            {
                Span = Shift(Signature.Span),
                Name = Move(Signature.Name),
                ReturnType = Move(Signature.ReturnType!),
                Parameters = [.. Signature.Parameters.Select(Move)],
                ParameterTypes = [.. Signature.ParameterTypes.Select(Move)]
            }
        };
    }
}
