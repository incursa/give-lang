// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text;
using System.Text.Json;

namespace Monad.Compiler;

public sealed partial class GiveModule
{
    private const string ScopedSchema = "give.module.v4";
    private const string SeparateEqualityOwner =
        "GV2131: Pack the equality declaration in a pure module separate from host reads and imported record storage.";
    private readonly Scope? scoped;
    private GiveModule(Scope scope, Feature feature) =>
        (Name, scoped, this.feature) = (scope.Units[0].Name, scope, feature);

    // Paths are diagnostic metadata. Ordering by content makes the artifact
    // invariant under renames and command-line argument permutations.
    private sealed record Scope(ImmutableArray<GiveUnit> Units, CompilationUnitSyntax Root,
        ImmutableHashSet<string> Public, Dictionary<string, string> Hidden, byte[]? Proofs, bool Predicates)
    {
        internal string Format(Diagnostic issue)
        {
            int start = issue.Span.Start;
            foreach (var unit in Units)
            {
                if (start <= unit.Source.Text.Length)
                    return unit.Source.Format(issue with { Span = new(start, issue.Span.Length) });
                start -= unit.Source.Text.Length + 1;
            }
            return issue.Message;
        }
    }

    /// <summary>Build a single saved library under its declared namespace.</summary>
    public static GiveModule Create(SourceText source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return CreateScoped(null, [source], new(new(), default));
    }

    public static GiveModule Create(string name, ImmutableArray<SourceText> sources) => Create(name, sources, new());

    public static GiveModule Create(string name, ImmutableArray<SourceText> sources, GiveConstantLimits limits,
        CancellationToken cancellation = default) => CreateCore(name, sources, new(limits, cancellation));

    private static GiveModule CreateCore(string name, ImmutableArray<SourceText> sources, ConstantBuild build,
        string? expectedSchema = null, ImmutableArray<GiveModule> imports = default) =>
        CreateScoped(name ?? throw new ArgumentNullException(nameof(name)), sources, build, expectedSchema, imports);

    private static GiveModule CreateScoped(string? expectedName, ImmutableArray<SourceText> sources, ConstantBuild build,
        string? expectedSchema = null, ImmutableArray<GiveModule> imports = default, SourceFeatures features = SourceFeatures.None)
    {
        if (sources.IsDefaultOrEmpty || sources.Length > 64 || sources.Any(s => s == null) ||
            sources.Sum(s => (long)GiveProject.SourceByteCount(s)) > 1 << 20)
            throw new InvalidDataException("Expected 1..64 module sources totaling at most 1 MiB.");
        var profile = StorageFor(expectedSchema);
        // A v49 envelope uses current source semantics even when the
        // enclosed interface first appeared before feature flags existed.
        bool archived = features == SourceFeatures.None && ArchivedSchema(expectedSchema);
        ImmutableArray<GiveUnit> units;
        try
        {
            var sorted = sources.OrderBy(s => s.Text, StringComparer.Ordinal).ToImmutableArray();
            if (imports.IsDefaultOrEmpty && sorted.Length == 1)
                units = [.. sorted.Select(s => GiveUnit.ParseCore(s, archived ? LexLegacyLoops(s) : null,
                    libraryAllowed: sources.Length == 1))];
            else
            {
                if (imports.IsDefault) imports = [];
                var sealedNames = Index(imports).Keys.ToHashSet(StringComparer.Ordinal);
                units = [.. GiveTemplates.ParseSources(sorted, null, new() { Cancellation = build.Cancellation },
                    sealedNames, imports.SelectMany(m => m.PackageUnits), archived,
                    storage: !imports.IsEmpty && expectedSchema == null ? ImportedStorage.Arrays : profile)];
            }
        }
        catch (GiveSourceError error) { throw error.Invalid(); }
        // The profile is consumed in stages. Keep the fact that we are
        // reopening a pin until the binder has proved the row layout.
        bool reopening = expectedSchema != null;
        bool privateCollections = (features & SourceFeatures.PrivateCollections) != 0;
        if (expectedSchema != null && (features & ~SourceFeatures.PrivateCollections) != Features(units))
            throw new InvalidDataException(FeatureMismatch);
        // An archived concrete body already chose how to obtain lengths.
        // A template pin carries no storage layout until its client binds it.
        if (archived && units is not [{ TemplateLibrary: true }])
        {
            bool columns = units.Any(u => u.Root.UsesArrays);
            units = [.. units.Select(u => u with
            {
                Root = u.Root.WithArchivedCalls() with { LegacyColumns = columns }
            })];
        }
        string name = expectedName ?? units[0].Name;
        if (units.Any(u => u.Name != name))
            throw new InvalidDataException($"Expected library units in namespace '{name}'.");
        if (imports.IsDefault) imports = [];
        // Create(SourceText) seals a single self-contained file. It cannot
        // accept extra pins, unlike a named dependency build.
        if (expectedName == null && units[0] is { Imports.IsEmpty: false, FirstImportSpan.Length: > 0 } saved)
            throw new GiveSourceError(saved.Source, new("GV4001",
                $"The selected library imports '{saved.Imports[0]}'. Choose a self-contained library for this command.",
                saved.FirstImportSpan)).Invalid();
        var dependencies = RequireClosure(units.SelectMany(u => u.Imports), imports);
        var collections = GiveUnit.CollectionProfile(units);
        bool ports = collections != ImportedStorage.None;
        if (ports && dependencies.IsEmpty) profile = collections;
        if (expectedSchema != null && dependencies.IsEmpty && collections != StorageFor(expectedSchema))
            throw new InvalidDataException("GV4011: Incorrect record array module profile.");
        var reads = DeclaredReads(units, imports, dependencies);
        if (expectedSchema != null && (reads.IsEmpty ? expectedSchema is ReadSchema or ReadDependencySchema :
            expectedSchema != (dependencies.IsEmpty ? ReadSchema : ReadDependencySchema)))
            throw new InvalidDataException("GV2129: Library read declarations require give.module.v35, or v36 with dependencies.");
        if (!reads.IsEmpty && (ports || imports.Any(m => m.OwnerProfile >= ImportedStorage.RecordArrays)))
            throw new InvalidDataException("GV4011: Record array ports require pure modules.");
        if (!reads.IsEmpty && (profile != ImportedStorage.None || imports.Any(m => m.RequiresOwnerBindings)))
            throw new InvalidDataException(OwnerRequirement);
        // Only the declaring source needs the new syntax. A consumer uses
        // its existing profile and the exact pin of the declaring module.
        bool equality = units.Any(u => u.Root.UsesFieldEquality);
        if (equality && !reads.IsEmpty) throw new InvalidDataException(SeparateEqualityOwner);
        // A public collection fixes the structural profile. Its exact
        // source and key metadata are checked under the collectionKeys
        // feature. A scalar library retains its equality or ordinal profile.
        bool collectionKeys = ports && equality;
        if (collectionKeys && expectedSchema != null && profile < collections)
            throw new InvalidDataException(FeatureMismatch);
        if (expectedSchema != null && !collectionKeys && units.Any(u => u.Root.UsesFieldOrdinal) !=
            (expectedSchema is OrdinalSchema or OrdinalDependencySchema))
            throw new InvalidDataException("GV2132: An ordinal declaration requires give.module.v41, or v42 with dependencies.");
        if (expectedSchema != null && !collectionKeys && equality != KeySchema(expectedSchema))
            throw new InvalidDataException("GV2131: Field equality requires give.module.v39, or v40 with dependencies.");
        if (expectedSchema != null && !equality && reads.IsEmpty && profile == ImportedStorage.None)
            CheckSyntaxSchema(expectedSchema, RecordProfile(units, !dependencies.IsEmpty), units.Any(u => u.UsesInferredCalls),
                units.Any(u => u.Root.UsesExtendedCollections),
                units.Any(u => u.PeerHelpers != null), units.Any(u => u.Root.UsesForeachProjection),
                units.Any(u => u.Root.UsesTrailingCommaOrGenericForeach));
        if (HasDependencies(expectedSchema) || expectedSchema is ListSchema or ProjectionSchema or PeerSchema or CollectionSchema or InferenceSchema or NestedSchema or ReadSchema or EqualitySchema or OrdinalSchema or RecordArraySchema or ArrayFieldSchema or NestedArraySchema)
            expectedSchema = null;
        // Dispatch before binding. Relabeling a regular library as templates
        // must never start evaluation of its ordinary constant initializers.
        bool locals = units.Any(u => u.Root.UsesTypedLocals);
        bool privateContracts = units.Any(u => u.Root.Types.Any(t => t.Kind is DeclarationKind.Shape or DeclarationKind.Interface));
        if (privateContracts && expectedSchema != null && expectedSchema != ExpressionSchema)
            throw new InvalidDataException("GV2121: Private contracts in a scoped source library require give.module.v21.");
        CheckLocalSchema(locals, units.Any(u => u.Root.UsesExtendedStatements), expectedSchema);
        // The new version carries the same checked ABI for each older
        // feature. The complete canonical re-emission verifies the surface.
        if (locals || expectedSchema == ExpressionSchema) expectedSchema = null;
        bool predicates = units.Any(u => RequiresPredicateSchema(u.Root));
        if (predicates && units.Any(u => u.Root.DescendantNodes().OfType<FunctionSyntax>()
            .Any(f => f.TypeParameter == null && f.ParameterTypes.Any(p => p.Text == "bool(int)"))))
            throw new InvalidDataException("GV2114: Only an open helper can take a predicate callback.");
        bool theorems = CheckProofSchema(units, expectedSchema, predicates);
        // Preserve the source units for package imports. Bind only their
        // executable declarations here, without theorem-only array parameters.
        var ordinary = !theorems ? units : [.. units.Select(u => u.WithoutTheorems())];
        bool arrays = ordinary.Any(u => u.Root.UsesArrays);
        bool pairs = units.Any(u => u.Root.UsesGenericPairs);
        bool templates = units is [{ TemplateLibrary: true }];
        bool updates = units.Any(u => u.Root.UsesUpdates);
        if (updates && templates)
            throw new InvalidDataException("Open template libraries cannot declare updates.");
        // For earlier labels, a pair selects v15 with or without arrays.
        // Predicate and proof syntax was classified before this fallback.
        string? required = updates ? UpdatesSchema : templates && pairs ? PairTemplatesSchema :
            templates ? (arrays ? ArrayTemplatesSchema : TemplatesSchema) :
            arrays ? ArrayBodiesSchema : null;
        // v16 can contain ordinary bodies with or without arrays. Only the
        // checked loop state determines this version, verified by ReadScoped.
        bool possibleRecordState = expectedSchema == RecordStateSchema && !templates && !updates;
        if (!predicates && !theorems && expectedSchema != null && expectedSchema != required && !possibleRecordState &&
            (required != null || expectedSchema is TemplatesSchema or ArrayTemplatesSchema or
                ArrayBodiesSchema or PairTemplatesSchema or UpdatesSchema))
            throw new InvalidDataException("Scoped module schema does not match its source.");
        bool importedString = !dependencies.IsEmpty && imports.Any(m => dependencies.Any(d => d.Name == m.Name) &&
            m.scoped!.Public.Contains("string") && GiveTypeNames.DeclaresString(m.scoped.Root));
        var root = GiveTypeNames.Canonical(Merge(ordinary, 0), importedString);
        if (root.Types.Length > 64 || root.Functions.Length + root.Types.Sum(t => t.Members.Length + t.Methods.Length) > 1024)
            throw new InvalidDataException("Module exceeds 64 types or 1024 functions.");
        var visible = units.SelectMany(u => u.Public).ToImmutableHashSet(StringComparer.Ordinal);
        if (visible.Count + units.Sum(u => u.PublicTheorems.Count) is < 1 or > 64)
            throw new InvalidDataException("Expected 1..64 public declarations in the namespace.");
        var hidden = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string key in root.Types.Select(t => t.Name.Text).Concat(root.Functions.Select(f => f.Name.Text)))
            if (!visible.Contains(key)) hidden[key] = name + "." + key;
        foreach (var t in root.Types)
        {
            if (t.Kind != DeclarationKind.Record)
            {
                if (t.Kind is not (DeclarationKind.Shape or DeclarationKind.Interface) ||
                    visible.Contains(t.Name.Text) || units.Any(u => u.Internal.Contains(t.Name.Text)))
                    throw new InvalidDataException("GV4004: Scoped source libraries export concrete records. Keep contracts private to this namespace.");
                foreach (var method in t.Methods)
                {
                    string key = method.Signature.Name.Text;
                    hidden.TryAdd(key, name + "." + key);
                }
                continue;
            }
            if (privateContracts && (visible.Contains(t.Name.Text) || units.Any(u => u.Internal.Contains(t.Name.Text))) &&
                (t.BaseType != null || !t.Interfaces.IsEmpty || !t.Operations.IsEmpty || !t.Overrides.IsEmpty))
                throw new InvalidDataException("GV4004: A private contract cannot cross a package signature.");
            if (hidden.ContainsKey(t.Name.Text) && !visible.Contains(t.Name.Text + "Result"))
                hidden.TryAdd(t.Name.Text + "Result", hidden[t.Name.Text] + "Result");
        }
        // Check open bodies independently of any derivation. Bind the original
        // units directly, without importing or recursively packing this module.
        bool nestedTemplate = templates && DataCompiler.CheckTemplateLibrary(ordinary[0], build);
        byte[]? proofs = null;
        if (theorems)
            proofs = dependencies.IsEmpty ? new GiveTheorems(units).Model.Write() :
                new GiveTheorems([.. imports.OrderBy(m => m.Name, StringComparer.Ordinal).SelectMany(m => m.PackageUnits), .. units],
                    sealedNames: imports.Select(m => m.Name).ToHashSet(StringComparer.Ordinal)).Model.Write();
        var scope = new Scope(units, root, visible, hidden, proofs, predicates);
        if (templates)
        {
            if (reopening && nestedTemplate != privateCollections)
                throw new InvalidDataException(FeatureMismatch);
            return new(scope, pairs ? Feature.PairTemplates : arrays ? Feature.ArrayTemplates : Feature.Templates)
                { HasPrivateCollections = nestedTemplate };
        }
        if ((!dependencies.IsEmpty || !reads.IsEmpty) && root.Functions.FirstOrDefault(f => f.Name.Text == "main") is { } entry)
            throw new InvalidDataException(scope.Format(new("GV2010", "The consumer supplies main.", entry.Name.Span)));
        var package = units.SelectMany(u => u.Internal).ToImmutableHashSet(StringComparer.Ordinal);
        // Imported names need the whole checked namespace graph. Both public
        // constructors validate it once, before exposing any dependent module.
        var feature = Feature.Original;
        bool extendedBinding = false, bound = false;
        if (dependencies.IsEmpty && reads.IsEmpty && !ports)
        {
            var issues = DataCompiler.CheckScope(root, visible, out feature, out extendedBinding, out bound, build, ordinary);
            if (issues.Length > 0) throw new InvalidDataException(scope.Format(issues[0]));
        }
        GiveUnit.CheckSignatures(root, visible, package, (token, isPublic) =>
        {
            if (GiveTypeNames.Extended(token.Text) && !root.Types.Any(t => t.Name.Text == token.Text)) return;
            if (hidden.ContainsKey(token.Text) && (isPublic || !package.Contains(token.Text)))
            {
                string access = package.Contains(token.Text) ? "Internal" : "Private";
                string contract = isPublic ? "a public" : "an internal";
                throw new InvalidDataException(scope.Format(new("GV4011",
                    $"{access} type '{token.Text}' cannot appear in {contract} signature.", token.Span)));
            }
        });
        if (updates)
            foreach (var fn in root.Functions)
                if (fn.MutParameter != null && visible.Contains(fn.Name.Text) && fn.Name.Text.Length > DataCompiler.MaxPublicNameLength)
                    throw new InvalidDataException(scope.Format(new("MS5204",
                        $"Export names cannot exceed {DataCompiler.MaxPublicNameLength} characters.", fn.Name.Span)));
        var module = new GiveModule(scope, updates ? Feature.Updates : feature)
        {
            HasExtendedBinding = extendedBinding || privateContracts, Dependencies = dependencies, Reads = reads,
            OwnerProfile = profile, HasPrivateCollections = privateCollections
        };
        // The scalar binder cannot validate host calls. Standalone read pins
        // use the same retained binder as dependent libraries, with no roots
        // or providers. The dependency path checks the full graph once.
        if (!dependencies.IsEmpty) return module; // The complete closure checks the bound feature.
        if (!reads.IsEmpty || ports)
        {
            GivePackage.CheckLibraries([module], build, out var nested);
            bound = nested.Contains(name);
        }
        if (reopening && bound != privateCollections) throw new InvalidDataException(FeatureMismatch);
        return module.WithStorage(profile, bound);
    }

    internal ImmutableArray<GiveUnit> PackageUnits => scoped?.Units ??
        throw new InvalidDataException("Retained packages require a scoped library (give.module.v4 through give.module.v49).");

    internal static CompilationUnitSyntax Merge(ImmutableArray<GiveUnit> units, int offset,
        Dictionary<string, string>? hidden = null, IReadOnlySet<string>? importedTypes = null,
        IReadOnlySet<string>? compositeConflicts = null)
    {
        int start = offset;
        var declared = hidden == null ? null : units.SelectMany(u => u.Root.Types)
            .Select(t => t.Name.Text).ToHashSet(StringComparer.Ordinal);
        if (importedTypes != null) declared?.UnionWith(importedTypes);
        var types = ImmutableArray.CreateBuilder<TypeDeclarationSyntax>();
        var functions = ImmutableArray.CreateBuilder<FunctionSyntax>();
        foreach (var unit in units)
        {
            var syntax = offset == 0 && hidden == null ? unit.Root : unit.Relocate(offset, hidden, declared, compositeConflicts);
            if (!ReferenceEquals(syntax, unit.Root) && unit.Root.Functions.Any(f => f.LegacySerialCalls))
                syntax = syntax.WithArchivedCalls();
            if (unit.Parts.IsEmpty) syntax = DataCompiler.InferPrivateCalls(syntax, unit.Root, offset, hidden, unit.Templates, out _);
            types.AddRange(syntax.Types);
            functions.AddRange(syntax.Functions);
            offset += unit.Source.Text.Length + 1;
        }
        var root = new CompilationUnitSyntax(functions.DrainToImmutable(), TextSpan.FromBounds(start, offset - 1))
        {
            Types = types.DrainToImmutable(),
            LegacyColumns = units.Length != 0 && units[0].Root.LegacyColumns,
            UsesTrailingComma = units.Any(u => u.Root.UsesTrailingComma)
        };
        // Reserve all source labels before generating private layouts.
        // Scalar links collect these across all scopes during relocation.
        return hidden == null && (root.UsesArrays || root.UsesGenericRecords || root.UsesNestedRecordFields) ? root with
        {
            RecordSourceNames = units.SelectMany(u => u.Identifiers).ToImmutableHashSet(StringComparer.Ordinal)
        } : root;
    }

    private byte[] WriteTemplates(GiveUnit unit)
    {
        // Pair libraries use lists, including for a unary declaration beside
        // a pair. The parser separated identifier spellings from trivia.
        // Earlier unary exports have no access bit. Keep public fields byte-stable.
        static object UnaryField(FieldSyntax f) => f.IsPrivate
            ? new { name = f.Name.Text, type = f.Type.Text, isPrivate = true }
            : new { name = f.Name.Text, type = f.Type.Text };
        object Type(TypeDeclarationSyntax t)
        {
            string name = t.Name.Text, typeParameter = t.TypeParameter!.Text;
            return feature == Feature.PairTemplates
                ? new
                {
                    name, typeParameters = typeParameter.Split(','),
                    fields = t.Fields.Select(f => new { name = f.Name.Text, type = f.Type.Text, isPrivate = f.IsPrivate })
                }
                : new { name, typeParameter, fields = t.Fields.Select(UnaryField) };
        }
        object Export(FunctionSyntax f)
        {
            string name = f.Name.Text, typeParameter = f.TypeParameter!.Text, result = f.ReturnType!.Text;
            var parameters = f.Parameters.Select((p, i) => new { name = p.Text, type = f.ParameterTypes[i].Text });
            return feature == Feature.PairTemplates
                ? new { name, typeParameters = typeParameter.Split(','), result, parameters }
                : new { name, typeParameter, result, parameters };
        }
        return WriteSurface(new
        {
            schema = SyntaxSchema() ?? (UsesExtendedExpressions ? ExpressionSchema :
                HasTypedLocals ? TypedLocalsSchema : HasPredicates ? PredicateSchema : SourceSchema(ScopedSchema)),
            name = Name, sources = new[] { unit.Source.Text },
            types = unit.Root.Types.Select(Type), exports = unit.Root.Functions.Where(f => unit.Public.Contains(f.Name.Text)).Select(Export)
        });
    }

    private byte[] WriteScoped()
    {
        var scope = scoped!;
        if (IsTemplateLibrary) return WriteTemplates(scope.Units.Single());
        object Signature(FunctionSyntax f)
        {
            var name = f.OperatorToken is { } op ? "operator " + op.Text : f.Name.Text;
            var result = f.ReturnType!.Text;
            bool constant = f.ConstantKeyword != null;
            var parameters = f.Parameters.Select((p, i) => new { name = p.Text, type = f.ParameterTypes[i].Text });
            return UsesUpdates
                ? new { name, result, constant, parameters, mutParameter = f.MutParameter }
                : new { name, result, constant, parameters };
        }
        object Record(TypeDeclarationSyntax t)
        {
            var name = t.Name.Text;
            if (t.IsUnion)
            {
                // The public interface records the ordered cases, never
                // a generated tag or the cells of an inactive alternative.
                return new { name, cases = t.Cases.Select(c => new
                {
                    name = c.Name.Text,
                    fields = c.Parameters.Select(f => new { name = f.Name.Text, type = f.Type.Text })
                }) };
            }
            var fields = t.Fields.Select(f => new { name = f.Name.Text, type = f.Type.Text });
            var validators = t.Requirements.Select(r => r.Text);
            var members = t.Members.Where(m => m.VisibleMember(false)).Select(Signature);
            if (t.OrdinalField is { } code)
                return new { name, fields, validators, members, equality = t.EqualityField!.Text, ordinal = code.Text };
            return t.EqualityField is { } key ? new { name, fields, validators, members, equality = key.Text } :
                new { name, fields, validators, members };
        }
        return WriteSurface(new
        {
            schema = SyntaxSchema() ?? (UsesExtendedExpressions ? ExpressionSchema :
                HasTypedLocals ? TypedLocalsSchema : HasPredicates ? PredicateSchema :
                UsesTheorems ? TheoremSchema : SourceSchema(ScopedSchema)), name = Name,
            sources = scope.Units.Select(u => u.Source.Text),
            types = scope.Root.Types.Where(t => scope.Public.Contains(t.Name.Text)).Select(Record),
            exports = scope.Root.Functions.Where(f => scope.Public.Contains(f.Name.Text)).Select(Signature)
        });
    }

    private byte[] WriteSurface(object surface)
    {
        var bytes = scoped!.Proofs is { } proofs ? WriteTheorems(scoped, surface, proofs) :
            JsonSerializer.SerializeToUtf8Bytes(surface);
        if (!Dependencies.IsEmpty || RequiresReadBindings)
        {
            var document = JsonElement.Parse(bytes);
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                foreach (var property in document.EnumerateObject()) property.WriteTo(writer);
                if (RequiresReadBindings) WriteReads(writer);
                if (!Dependencies.IsEmpty)
                {
                    writer.WritePropertyName("dependencies");
                    JsonSerializer.Serialize(writer, Dependencies.Select(d => new { name = d.Name, sha256 = d.Sha256 }));
                }
                writer.WriteEndObject();
            }
            bytes = stream.ToArray();
        }
        return bytes.Length <= MaxBytes ? bytes : throw new InvalidDataException("Module exceeds 4 MiB.");
    }

    private static GiveModule ReadScoped(JsonElement doc, ReadOnlySpan<byte> bytes, ConstantBuild build,
        ImmutableArray<GiveModule> imports = default)
    {
        if (!doc.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String ||
            !doc.TryGetProperty("sources", out var sources) || sources.ValueKind != JsonValueKind.Array ||
            sources.GetArrayLength() is < 1 or > 64 || sources.EnumerateArray().Any(s => s.ValueKind != JsonValueKind.String))
            throw new InvalidDataException("Expected a scoped module with 1..64 source units.");
        var module = CreateScoped(name.GetString()!, [.. sources.EnumerateArray().Select((s, i) =>
            new SourceText(s.GetString()!, $"{name.GetString()}[{i}].gv"))], build,
            expectedSchema: Profile(doc, GiveTextMode.Inline), imports: imports,
            features: ReadFeatures(doc));
        // Rebuild the source and the complete public surface. A v12+ pin
        // identifies exactly the canonical bytes, including source trivia.
        var expected = module.Write();
        bool exact = module.RequiresReadBindings || !module.Dependencies.IsEmpty || module.IsTemplateLibrary || module.HasArrayBodies || module.UsesRecordState ||
            module.UsesUpdates || module.UsesTheorems || module.HasPredicates || module.HasTypedLocals || module.UsesExtendedExpressions || module.UsesListSyntax ||
            module.UsesPeerHelpers || module.UsesExtendedCollections || module.UsesInferredCalls || module.RequiresRecordProfile;
        if (exact ? !bytes.SequenceEqual(expected) : !JsonElement.DeepEquals(doc, JsonElement.Parse(expected)))
            throw new InvalidDataException(module.UsesTheorems ? "GV2114: Theorem module metadata does not match its source." :
                "Scoped module metadata does not match its source.");
        return module;
    }

    // GivePackage already bound each module in its lexical environment. A
    // single scalar graph still needs those boundaries when unrelated consumer
    // or sibling declarations share a spelling with a local or a parameter.
    // Generated steps and lambdas inherit this same, unforgeable origin.
    internal sealed class LinkOrigin(IReadOnlyDictionary<string, string> owners, GiveModule module,
        IReadOnlyDictionary<string, string> operations)
    {
        internal string Operation(string name) => operations.GetValueOrDefault(name, name);
        internal bool Foreign(string name) => owners.TryGetValue(name, out var owner) &&
            owner != module.Name && !module.Dependencies.Any(d => d.Name == owner);
    }

    public static GiveBinding Link(SyntaxTree consumer, ImmutableArray<GiveModule> modules) =>
        Link(consumer, modules, GiveTextMode.Inline);

    public static GiveBinding Link(SyntaxTree consumer, ImmutableArray<GiveModule> modules, GiveTextMode textMode) =>
        Link(consumer, modules, textMode, new());

    public static GiveBinding Link(SyntaxTree consumer, ImmutableArray<GiveModule> modules, GiveTextMode textMode,
        GiveConstantLimits limits, CancellationToken cancellation = default) =>
        LinkScoped(consumer, modules, textMode, limits, cancellation, null);

    private static GiveBinding LinkScoped(SyntaxTree consumer, ImmutableArray<GiveModule> modules,
        GiveTextMode textMode, GiveConstantLimits limits, CancellationToken cancellation, string? directImport,
        Action<DataGraph>? capture = null)
    {
        ArgumentNullException.ThrowIfNull(consumer);
        if (modules.IsDefaultOrEmpty || modules.Length > 63 || modules.Any(m => m?.scoped == null) ||
            modules.Sum(m => (long)m.scoped!.Root.Span.Length) > 8 << 20 ||
            Encoding.UTF8.GetByteCount(consumer.SourceText.Text) > 1 << 20)
            throw new InvalidDataException("Expected up to 63 scoped modules (8 MiB total) and a 1 MiB consumer.");
        if (modules.Any(m => m.RequiresOwnerBindings)) throw new InvalidDataException(OwnerRequirement);
        if (modules.Any(m => m.RequiresReadBindings)) throw new InvalidDataException(ReadRequirement);
        if (textMode != GiveTextMode.Inline &&
            (consumer.Root.RequiresRecordSyntax || modules.Any(m => m.RequiresRecordProfile)))
            throw new InvalidDataException(NestedRequirement);
        if (textMode != GiveTextMode.Inline &&
            (DataCompiler.UsesInferredCalls(consumer.Root) || modules.Any(m => m.UsesInferredCalls)))
            throw new InvalidDataException(InferenceRequirement);
        if (textMode != GiveTextMode.Inline &&
            (consumer.Root.UsesExtendedCollections || modules.Any(m => m.UsesExtendedCollections)))
            throw new InvalidDataException(CollectionRequirement);
        if (textMode != GiveTextMode.Inline && modules.Any(m => m.UsesPeerHelpers))
            throw new InvalidDataException(PeerRequirement);
        // Check the original units before relocation discards list punctuation.
        if (textMode != GiveTextMode.Inline &&
            (consumer.Root.UsesTrailingCommaOrGenericForeach || modules.Any(m => m.UsesListSyntax)))
            throw new InvalidDataException("GV2123: Trailing commas and generic foreach require current Give.");
        bool linked = modules.Any(m => !m.Dependencies.IsEmpty);
        if (linked && textMode != GiveTextMode.Inline)
            throw new InvalidDataException("Pinned dependencies require current Give.");
        if (RequiresPredicateSchema(consumer.Root) || modules.Any(m => m.HasPredicates))
            throw new InvalidDataException(PredicatePackage);
        if (!consumer.Root.Theorems.IsEmpty || modules.Any(m => m.UsesTheorems))
            throw new InvalidDataException(TheoremPackage);
        if (consumer.Root.UsesUpdates || modules.Any(m => m.UsesUpdates))
            throw new InvalidDataException("Updates require a package before scalar relocation.");
        bool templates = modules.Any(m => m.IsTemplateLibrary);
        if (templates && (textMode != GiveTextMode.Inline ||
            modules.Any(m => !m.IsTemplateLibrary && !m.IsTemplatePartner())))
            throw new InvalidDataException("Template libraries require a package consumer before scalar relocation.");
        var unit = templates ? ParseTemplateClient(consumer.SourceText, modules, cancellation)
            : consumer.Unit ?? GiveUnit.Parse(consumer.SourceText);
        InvalidDataException ImportMismatch(string fallback)
        {
            // Only a single direct pair establishes which names disagree.
            // A missing transitive pin has no such site in the consumer.
            if (!linked && modules is [var supplied] && unit.Imports is [var requested] &&
                requested != supplied.Name && unit.FirstImportSpan.Length > 0)
                return new GiveSourceError(unit.Source, new("GV4001",
                    $"The caller imports '{requested}', but the supplied library declares '{supplied.Name}'. " +
                    "Match the import to the library namespace or choose the matching library.", unit.FirstImportSpan)).Invalid();
            return new InvalidDataException(fallback);
        }
        if (directImport != null && !unit.Imports.Contains(directImport))
            throw ImportMismatch($"The consumer must directly import '{directImport}'.");
        if (unit.HasArrayPorts) throw new InvalidDataException("GV4011: Record array ports require a retained package.");
        if (RequiresPredicateSchema(unit.Root)) throw new InvalidDataException(PredicatePackage);
        if (!unit.Root.Theorems.IsEmpty) throw new InvalidDataException(TheoremPackage);
        const string expected = "Expected a pure public main and one import for each supplied namespace.";
        if (!unit.Hooks.IsEmpty || !unit.Public.Contains("main") || !unit.Root.Functions.Any(f => f.Name.Text == "main"))
            throw new InvalidDataException(expected);
        if (!linked && (modules.Length != unit.Imports.Length || modules.Select(m => m.Name).Distinct().Count() != modules.Length ||
            modules.Any(m => !unit.Imports.Contains(m.Name))))
            throw ImportMismatch(expected);
        if (linked)
        {
            RequireClosure(unit.Imports, modules);
            if (modules.Any(m => m.Name == unit.Name))
                throw new InvalidDataException($"Cannot extend sealed namespace '{unit.Name}'.");
            modules = [.. modules.OrderBy(m => m.Name, StringComparer.Ordinal)];
        }
        // Only ordinary bodies still need relocation. Keep their layouts
        // in their declaring namespaces, even for a call with no arrays.
        var open = unit.Templates;
        Dictionary<string, Dictionary<string, string>>? templateNames = null;
        if (templates)
        {
            if (linked) open = LinkTemplates(unit, modules, out templateNames);
            modules = [.. modules.Where(m => !m.IsTemplateLibrary).OrderBy(m => m.Name, StringComparer.Ordinal)];
        }
        var direct = modules.Where(m => unit.Imports.Contains(m.Name)).ToArray();
        bool recordPartners = templates && modules.Any(m => !m.scoped!.Root.Types.IsEmpty);
        // Check the physical caller before relocation makes imported records
        // look local. The same rule applies to a private helper and to an
        // imported template, even if neither one needs an array layout.
        var partners = direct.SelectMany(m => m.scoped!.Root.Types
            .Where(t => t.Kind == DeclarationKind.Record && m.scoped.Public.Contains(t.Name.Text))
            .Select(t => t.Name.Text)).ToHashSet(StringComparer.Ordinal);
        GiveTemplates.CheckPartnerArguments(unit, partners);
        if (templates)
        {
            GiveTemplates.CheckPartnerFields(unit, partners);
            unit = open.Instantiate(unit, direct.SelectMany(m => m.scoped!.Public));
            open = unit.Templates;
        }
        // Resolve the consumer and each library in their own scopes. A type
        // imported by the consumer must not change a sibling library's ABI.
        bool importsString = direct.Any(m => m.scoped!.Public.Contains("string") &&
            GiveTypeNames.DeclaresString(m.scoped.Root));
        if (!templates && unit.Root.Functions.Any(f => f.TypeParameter != null))
        {
            var visible = GiveTemplates.Evidence([unit], direct.SelectMany(m => m.PackageUnits));
            unit = unit.Templates.WithEvidence(unit, visible);
            if (textMode != GiveTextMode.Inline && unit.UsesInferredCalls)
                throw new InvalidDataException("GV2127: Generic inference requires current Give.");
        }
        var local = GiveTypeNames.Canonical(templates ? unit.Root :
            DataCompiler.InferPrivateCalls(unit.Root, unit.Templates), importsString);
        var conflicts = local.Types.Select(t => t.Name.Text).Concat(
            direct.SelectMany(m => m.scoped!.Root.Types.Where(t => m.scoped.Public.Contains(t.Name.Text))
                .Select(t => t.Name.Text))).Where(GiveTypeNames.Extended).Distinct().ToArray();
        bool arrays = local.UsesArrays || modules.Any(m => m.HasArrayBodies);
        bool layouts = arrays || local.UsesGenericRecords || local.UsesNestedRecordFields ||
            modules.Any(m => m.scoped!.Root.UsesGenericRecords || m.scoped.Root.UsesNestedRecordFields);
        // Relocate type arguments even when the imported template has no
        // storage. A scalar in Box<byte> still belongs to its caller.
        var compositeConflicts = layouts || templates ? conflicts.ToHashSet(StringComparer.Ordinal) : null;
        if (importsString || GiveTypeNames.DeclaresString(local)) compositeConflicts?.Add("string");
        var functions = local.Functions.ToBuilder();
        var types = local.Types.ToBuilder();
        var taken = functions.Select(f => f.Name.Text).Concat(types.Select(t => t.Name.Text)).ToHashSet(StringComparer.Ordinal);
        // A private record needs one layout identifier. A qualified name
        // contains a dot, which separates field names in a descriptor. Keep
        // each replacement fresh even against unresolved names in other files.
        HashSet<string>? occupied = null;
        HashSet<string> SourceNames() => occupied ??= modules.SelectMany(m => m.scoped!.Units).Append(unit)
            .SelectMany(u => u.Identifiers).ToHashSet(StringComparer.Ordinal);
        // Reserve even uncalled template names before allocating hidden record labels.
        if (templates) SourceNames().UnionWith(local.RecordSourceNames!);
        int nextLabel = 0, nextLocal = 0;
        string FreshLocal()
        {
            string label;
            do { label = "GiveLocal" + (++nextLocal).ToString(System.Globalization.CultureInfo.InvariantCulture); }
            while (!SourceNames().Add(label));
            return label;
        }
        Dictionary<string, string> PrivateNames(GiveModule module)
        {
            var scope = module.scoped!;
            var hidden = new Dictionary<string, string>(scope.Hidden, StringComparer.Ordinal);
            // A public declaration reached only through a dependency is
            // private to this link. Give its declaring scope and each direct
            // importer the same replacement. The consumer never sees it.
            if (!unit.Imports.Contains(module.Name))
                foreach (string key in scope.Public)
                    hidden[key] = module.Name + "." + key;
            foreach (string name in scope.Root.Types.Select(t => t.Name.Text).Concat(PrivateOperations(scope)))
            {
                if (!hidden.ContainsKey(name)) continue;
                var sourceNames = SourceNames();
                string label;
                do { label = "GivePrivate" + (++nextLabel).ToString(System.Globalization.CultureInfo.InvariantCulture); }
                while (sourceNames.Contains(label) || sourceNames.Contains(label + "Result"));
                hidden[name] = label;
                if (hidden.ContainsKey(name + "Result")) hidden[name + "Result"] = label + "Result";
            }
            return hidden;
        }
        // A free operation has namespace-wide identity. A record-owned
        // member with the same spelling still resolves on its receiver.
        static IEnumerable<string> PrivateOperations(Scope scope) => scope.Root.Types
            .Where(t => t.Kind is DeclarationKind.Shape or DeclarationKind.Interface)
            .SelectMany(t => t.Operations.Select(o => o.Text).Concat(t.Methods.Select(m => m.Signature.Name.Text)))
            .Where(scope.Hidden.ContainsKey);

        var names = modules.ToDictionary(m => m.Name, PrivateNames, StringComparer.Ordinal);
        // A single library has the same lexical boundary as a dependency
        // graph. Consumer declarations must not capture locals in its bodies.
        var owners = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string name in taken) owners[name] = unit.Name;
        foreach (var type in local.Types)
        {
            owners.TryAdd(type.Name.Text + "Result", unit.Name);
            foreach (var method in type.Methods) owners.TryAdd(method.Signature.Name.Text, unit.Name);
        }
        foreach (var exposed in direct)
        {
            var surface = exposed.scoped!;
            foreach (string name in surface.Public) owners[name] = exposed.Name;
            foreach (var type in surface.Root.Types)
                if (surface.Public.Contains(type.Name.Text)) owners.TryAdd(type.Name.Text + "Result", exposed.Name);
        }
        List<ArraySource>? sources = layouts || recordPartners ? [new(0, 0, local.LegacyColumns)] : null;
        int offset = (templates ? local.Span.End : consumer.SourceText.Text.Length) + 1;
        foreach (var module in modules)
        {
            var scope = module.scoped!;
            if (unit.Imports.Contains(module.Name))
                foreach (string name in scope.Public)
                    if (!taken.Add(name)) throw new InvalidDataException($"Ambiguous imported declaration '{name}'.");
            var localNames = new Dictionary<string, string>(names[module.Name], StringComparer.Ordinal);
            // Resolve type tokens against this library's own imports before
            // relocation. A record called string or byte may be private to
            // this link even though the library imports it by its public name.
            var importedTypes = new HashSet<string>(StringComparer.Ordinal);
            foreach (var edge in module.Dependencies)
            {
                if (templateNames != null && templateNames.TryGetValue(edge.Name, out var aliasesForEdge))
                {
                    foreach (var (name, alias) in aliasesForEdge)
                        if (!localNames.TryAdd(name, alias))
                            throw new InvalidDataException($"Ambiguous imported declaration '{name}' in '{module.Name}'.");
                    continue;
                }
                var parent = modules.Single(m => m.Name == edge.Name).scoped!;
                foreach (var type in parent.Root.Types)
                    if (parent.Public.Contains(type.Name.Text)) importedTypes.Add(type.Name.Text);
                if (unit.Imports.Contains(edge.Name)) continue;
                foreach (string name in parent.Public)
                    if (!localNames.TryAdd(name, names[edge.Name][name]))
                        throw new InvalidDataException($"Ambiguous imported declaration '{name}' in '{module.Name}'.");
            }
            if (sources != null)
            {
                int start = offset;
                foreach (var file in scope.Units)
                {
                    sources.Add(new(start, offset, file.Root.LegacyColumns));
                    start += file.Source.Text.Length + 1;
                }
            }
            // Scalar helpers also have open formals. Protect them from
            // consumer and sibling names before checking the merged scope.
            var files = scope.Units;
            if (scope.Root.UsesClosedGenerics)
            {
                var foreign = owners.Keys.Where(n => owners[n] != module.Name &&
                    !module.Dependencies.Any(d => d.Name == owners[n])).ToHashSet(StringComparer.Ordinal);
                files = [.. files.Select(file => file.AvoidCapture(foreign, FreshLocal))];
            }
            var merged = Merge(files, offset, localNames, importedTypes, compositeConflicts);
            var canonical = GiveTypeNames.Canonical(merged, importedTypes.Contains("string"));
            var root = GiveTypeNames.Protect(canonical, conflicts.Except(importedTypes));
            foreach (var t in root.Types.Where(t => scope.Public.Contains(t.Name.Text)))
                if (!scope.Public.Contains(t.Name.Text + "Result") && !taken.Add(t.Name.Text + "Result"))
                    throw new InvalidDataException($"Conflicting implicit result for '{t.Name.Text}'.");
            // Origin is a capability of this exact closed module. A matching
            // namespace name in another compilation never grants access.
            var aliases = PrivateOperations(scope).ToDictionary(op => op, op => localNames[op], StringComparer.Ordinal);
            var origin = new LinkOrigin(owners, module, aliases);
            functions.AddRange(root.Functions.Select(f => f with { PackageOrigin = origin }));
            types.AddRange(root.Types.Select(t => t with
            {
                PackageOrigin = origin,
                Members = [.. t.Members.Select(m => m with { PackageOrigin = origin })],
                Methods = [.. t.Methods.Select(m => m with { Signature = m.Signature with { PackageOrigin = origin } })]
            }));
            offset = root.Span.End + 1;
        }
        var program = new CompilationUnitSyntax(functions.ToImmutable(), new(0, offset - 1)) { Types = types.ToImmutable() };
        if (layouts || templates)
        {
            program = program with { RecordSourceNames = SourceNames().Concat(types.Select(t => t.Name.Text))
                .ToImmutableHashSet(StringComparer.Ordinal) };
        }
        var binding = DataCompiler.BindScope(program, textMode, new(limits, cancellation), sources,
            templates ? open : null, capture, name => unit.Exposes(name));
        // Ordinary array layouts already diagnose foreign leaves at their
        // element type (GV2087). Keep that precise diagnostic when available.
        if (!templates && binding.Diagnostics.IsEmpty) GiveTemplates.CheckPartnerFields(unit, partners);
        return binding;
    }

    // Private record layouts and helpers relocate with their declaring
    // partner. Keep unrelated column owners and member dispatch separate.
    private bool IsTemplatePartner() =>
        (!HasArrayBodies || scoped!.Units.Any(u => !u.Templates.IsEmpty)) &&
        scoped!.Root.Types.All(t => t.Kind == DeclarationKind.Record && t.BaseType == null &&
            t.Interfaces.IsEmpty && t.Members.IsEmpty && t.Methods.IsEmpty &&
            t.Operations.IsEmpty && t.Overrides.IsEmpty);

    // The dependency pins have been checked and sorted. Share one open
    // definition per pin. If the client did not import that library, give
    // each declaration a name absent from every source, including dormant
    // references. Only its direct importers receive the replacement map.
    private static GiveTemplates LinkTemplates(GiveUnit client, ImmutableArray<GiveModule> modules,
        out Dictionary<string, Dictionary<string, string>> names)
    {
        names = new(StringComparer.Ordinal);
        var hidden = ImmutableArray.CreateBuilder<GiveUnit>();
        var occupied = modules.SelectMany(m => m.PackageUnits).Append(client)
            .SelectMany(u => u.Identifiers).ToHashSet(StringComparer.Ordinal);
        int ordinal = 0;
        foreach (var module in modules.Where(m => m.IsTemplateLibrary))
        {
            var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
            names.Add(module.Name, aliases);
            if (client.Imports.Contains(module.Name)) continue;
            var file = module.PackageUnits.Single();
            foreach (string name in file.Public.Order(StringComparer.Ordinal))
            {
                string label;
                do { label = "GiveTemplate" + (++ordinal).ToString(System.Globalization.CultureInfo.InvariantCulture); }
                while (!occupied.Add(label) || occupied.Contains(label + "Result"));
                aliases.Add(name, label);
            }
            hidden.Add(file.HideTemplates(aliases));
        }
        return client.Templates.Include(hidden.ToImmutable());
    }

    private static GiveUnit ParseTemplateClient(SourceText source, ImmutableArray<GiveModule> modules,
        CancellationToken cancellation)
    {
        // An editor tree may have been parsed without the pinned angle
        // grammar, or against different pins. Trust only the source here.
        var names = Index(modules).Keys.ToHashSet(StringComparer.Ordinal);
        GiveProject.SourceByteCount(source);
        var unit = GiveTemplates.ParseSources([source], null, new() { Cancellation = cancellation },
            names, modules.SelectMany(m => m.PackageUnits)).Single();
        if (unit.Root.UsesUpdates)
            throw new InvalidDataException("Updates require a package.");
        return unit;
    }

    // Physical files govern private signature references. The first file
    // offset identifies a scope even for equal namespace spellings. A
    // concrete pin retains its original array demand rule in a mixed link.
    internal readonly record struct ArraySource(int Start, int Owner, bool LegacyColumns);
}

public static partial class DataCompiler
{
    internal static bool CheckTemplateLibrary(GiveUnit unit, ConstantBuild build)
    {
        // Check every open declaration in its own lexical environment.
        // No consumer, imported layout or host callable is available.
        var plans = BindUnit(unit, [], [], out var exports, out var records, GiveTextMode.Inline,
            out _, ImmutableDictionary<string, DeferredBody>.Empty, out var dependencies, build, out _, out _, out bool nested);
        if (!plans.IsEmpty && !unit.HasScalarHelpers || !exports.IsEmpty || !records.IsEmpty || !dependencies.IsEmpty)
            throw new InvalidDataException("Only open declarations can be exported by template modules.");
        return nested;
    }

    internal static ImmutableArray<Diagnostic> CheckScope(CompilationUnitSyntax root,
        ImmutableHashSet<string>? visible, out GiveModule.Feature feature, out bool extendedBinding,
        out bool privateCollections, ConstantBuild build, ImmutableArray<GiveUnit> files = default)
    {
        var analysis = new Analysis(true, [], unified: true) { Build = build };
        var result = analysis.CheckModule(root, visible, files);
        extendedBinding = analysis.HasExtendedBinding;
        privateCollections = analysis.UsesPrivateCollections;
        feature = analysis.UsesRecordState ? GiveModule.Feature.RecordState :
            root.UsesArrays ? GiveModule.Feature.ArrayBodies :
            root.UsesClosedGenerics ? GiveModule.Feature.Generics :
            analysis.UsesLineConstants ? GiveModule.Feature.Lines :
            analysis.UsesBuildEvaluation ? GiveModule.Feature.Build :
            analysis.UsesBytesOrCharConcat ? GiveModule.Feature.BytesOrCharConcat :
            analysis.UsesCharacters ? GiveModule.Feature.Character :
            analysis.UsesRecordReturns ? GiveModule.Feature.RecordReturn :
            analysis.UsesPrimitives ? GiveModule.Feature.Primitive : GiveModule.Feature.Original;
        return result;
    }

    internal static GiveBinding BindScope(CompilationUnitSyntax root, GiveTextMode textMode, ConstantBuild build,
        List<GiveModule.ArraySource>? sources = null, GiveTemplates? templates = null, Action<DataGraph>? capture = null,
        Func<string, bool>? exposedTypes = null)
    {
        if (!Enum.IsDefined(textMode)) throw new ArgumentOutOfRangeException(nameof(textMode));
        var analysis = new Analysis(true, [], unified: true, textMode) { Build = build, CaptureLink = capture };
        if (sources != null) analysis.SetArraySources(sources);
        if (templates != null) analysis.SetTemplateScope(templates);
        return analysis.BindGive(root, exposedTypes: exposedTypes);
    }

    private sealed partial class Analysis
    {
        // Layouts belong to the consumer, private representation access to
        // the declaring template library, just as in ClosePackageRecords.
        internal void SetTemplateScope(GiveTemplates templates) => templateScope = templates;
    }
}
