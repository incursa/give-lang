// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Monad.Computation;

namespace Monad.Compiler;

/// <summary>One source library, checked in isolation. Names in signatures
/// are relative to this exact module. Legacy modules export all declarations.</summary>
public sealed partial class GiveModule
{
    public const int MaxBytes = 4 << 20;
    private const string PrimitiveSchema = "give.module.v5";
    private const string RecordReturnSchema = "give.module.v6";
    private const string CharacterSchema = "give.module.v7";
    private const string BytesSchema = "give.module.v8";
    private const string BuildSchema = "give.module.v9";
    private const string LinesSchema = "give.module.v10";
    private const string GenericsSchema = "give.module.v11";
    private const string TemplatesSchema = "give.module.v12";
    private const string ArrayTemplatesSchema = "give.module.v13";
    private const string ArrayBodiesSchema = "give.module.v14";
    private const string PairTemplatesSchema = "give.module.v15";
    private const string RecordStateSchema = "give.module.v16";
    private const string ExpressionSchema = "give.module.v21";
    private const string ListSchema = "give.module.v23";
    private const string ListDependencySchema = "give.module.v24";
    private const string ProjectionSchema = "give.module.v25";
    private const string ProjectionDependencySchema = "give.module.v26";
    private const string PeerSchema = "give.module.v27";
    private const string PeerDependencySchema = "give.module.v28";
    private const string CollectionSchema = "give.module.v29";
    private const string CollectionDependencySchema = "give.module.v30";
    private const string InferenceSchema = "give.module.v31";
    private const string InferenceDependencySchema = "give.module.v32";
    private const string NestedSchema = "give.module.v33";
    private const string NestedDependencySchema = "give.module.v34";
    private const string EqualitySchema = "give.module.v39";
    private const string EqualityDependencySchema = "give.module.v40";
    private const string OrdinalSchema = "give.module.v41";
    private const string OrdinalDependencySchema = "give.module.v42";
    private const string RecordArraySchema = "give.module.v43";
    private const string RecordArrayDependencySchema = "give.module.v44";
    private const string ArrayFieldSchema = "give.module.v45";
    private const string ArrayFieldDependencySchema = "give.module.v46";
    private const string NestedArraySchema = "give.module.v47";
    private const string NestedArrayDependencySchema = "give.module.v48";
    private static bool KeySchema(string? schema) =>
        schema is EqualitySchema or EqualityDependencySchema or OrdinalSchema or OrdinalDependencySchema;
    private bool DeclaresEquality => scoped?.Root.UsesFieldEquality == true;
    internal const string NestedRequirement = "GV2128: This module's record declarations require current Give.";
    internal const string InferenceRequirement = "GV2127: Inferred generic calls require current Give.";
    internal const string CollectionRequirement = "GV2126: Guarded generic foreach, integer index arithmetic, fixed int or bool storage and private unary fields require current Give.";
    internal const string PeerRequirement = "GV2125: Cross-file generic helpers require current Give.";
    private static bool HasDependencies(string? schema) =>
        schema is DependencySchema or ListDependencySchema or ProjectionDependencySchema or PeerDependencySchema
            or CollectionDependencySchema or InferenceDependencySchema or NestedDependencySchema
            or ReadDependencySchema or OwnerDependencySchema or ArrayOwnerSchema or RecordArrayDependencySchema
            or ArrayFieldDependencySchema or NestedArrayDependencySchema or EqualityDependencySchema or OrdinalDependencySchema;

    // Owner profiles and declared reads carry dependency requirements.
    // Other syntax is versioned by the module that declares it.
    private string? SyntaxSchema()
    {
        bool imports = !Dependencies.IsEmpty;
        if (OwnerProfile == ImportedStorage.NestedArrays) return imports ? NestedArrayDependencySchema : NestedArraySchema;
        if (OwnerProfile == ImportedStorage.StructuredArrays) return imports ? ArrayFieldDependencySchema : ArrayFieldSchema;
        if (OwnerProfile == ImportedStorage.RecordArrays) return imports ? RecordArrayDependencySchema : RecordArraySchema;
        if (scoped?.Root.UsesFieldOrdinal == true) return imports ? OrdinalDependencySchema : OrdinalSchema;
        if (DeclaresEquality) return imports ? EqualityDependencySchema : EqualitySchema;
        if (OwnerProfile == ImportedStorage.Arrays) return ArrayOwnerSchema;
        if (OwnerProfile == ImportedStorage.Fields) return OwnerDependencySchema;
        if (RequiresReadBindings) return imports ? ReadDependencySchema : ReadSchema;
        if (RequiresRecordProfile) return imports ? NestedDependencySchema : NestedSchema;
        if (UsesInferredCalls) return imports ? InferenceDependencySchema : InferenceSchema;
        if (UsesExtendedCollections) return imports ? CollectionDependencySchema : CollectionSchema;
        if (UsesPeerHelpers) return imports ? PeerDependencySchema : PeerSchema;
        if ((scoped?.Root ?? library.Root).UsesForeachProjection)
            return imports ? ProjectionDependencySchema : ProjectionSchema;
        if (UsesListSyntax) return imports ? ListDependencySchema : ListSchema;
        return imports ? DependencySchema : null;
    }

    /// <summary>Calls to a private generic helper declared in another file of this namespace.</summary>
    public bool UsesPeerHelpers => scoped?.Units.Any(file =>
        file.PeerHelpers != null || DataCompiler.UsesInferredPeerCalls(file)) == true;
    /// <summary>Inference in a physical file of this module, excluding imported definitions.</summary>
    public bool UsesInferredCalls => scoped?.Units.Any(u => u.UsesInferredCalls) == true;
    /// <summary>Constructed field syntax present in this module's own source files.</summary>
    public bool UsesNestedRecordFields => scoped?.Units.Any(u => u.Root.UsesNestedRecordFields) == true;
    /// <summary>Requires the current record source reader, including field equality declarations.</summary>
    public bool RequiresRecordProfile => scoped != null && RecordProfile(scoped.Units, !Dependencies.IsEmpty);

    // Preserve the existing profiles of public template libraries and of
    // previously valid array bodies and dependent unary helpers. A private
    // pair or a new scalar-only layout previously had no module encoding.
    private static bool RecordProfile(ImmutableArray<GiveUnit> units, bool dependencies)
    {
        if (units.Any(u => u.Root.RequiresRecordSyntax)) return true;
        if (units is [{ TemplateLibrary: true }]) return false;
        return units.Any(u => u.Root.UsesGenericPairs) || !dependencies &&
            units.Any(u => u.Root.UsesGenericRecords) && !units.Any(u => u.Root.UsesArrays);
    }

    internal bool UsesExtendedCollections => (scoped?.Root ?? library.Root).UsesExtendedCollections;
    private bool UsesListSyntax => (scoped?.Root ?? library.Root).UsesTrailingCommaOrGenericForeach;

    // Source versions name the syntax a reader needs, even when the executable
    // graph is unchanged. Check both directions before evaluating initializers.
    private static void CheckSyntaxSchema(string? schema, bool nested, bool inferred, bool collections, bool peer, bool projection, bool lists)
    {
        if (schema == null) return;
        if (nested != (schema is NestedSchema or NestedDependencySchema))
            throw new InvalidDataException("GV2128: Nested fields, fixed type arguments and private module layouts require give.module.v33, or v34 with dependencies.");
        if (nested) return;
        if (inferred != (schema is InferenceSchema or InferenceDependencySchema))
            throw new InvalidDataException("GV2127: Inferred generic calls require give.module.v31, or v32 with dependencies.");
        if (inferred) return;
        if (collections != (schema is CollectionSchema or CollectionDependencySchema))
            throw new InvalidDataException("GV2126: Guarded generic foreach, integer index arithmetic, fixed int or bool storage and private unary fields require give.module.v29, or v30 with dependencies.");
        if (collections) return;
        if (peer != (schema is PeerSchema or PeerDependencySchema))
            throw new InvalidDataException("GV2125: Cross-file generic helpers require give.module.v27, or v28 with dependencies.");
        if (peer) return;
        if (projection != (schema is ProjectionSchema or ProjectionDependencySchema))
            throw new InvalidDataException("GV2124: Projected generic foreach requires give.module.v25, or v26 with dependencies.");
        if (!projection && lists != (schema is ListSchema or ListDependencySchema))
            throw new InvalidDataException("GV2123: Trailing commas and generic foreach require give.module.v23, or v24 with dependencies.");
    }

    // Text + int and scalar ranges are identified from the binding, even in dormant functions.
    // Do not classify every '+' or rewrite the version of earlier arithmetic.
    private bool HasExtendedBinding { get; init; }
    public bool UsesExtendedExpressions => HasExtendedBinding || (scoped?.Root ?? library.Root).UsesExtendedStatements;
    private const string TypedLocalsSchema = "give.module.v20";
    private bool HasTypedLocals => (scoped?.Root ?? library.Root).UsesTypedLocals;

    // A source pin must name a reader which checks declarations, even when
    // their values do not survive selection. Runtime plans stay unchanged.
    private static void CheckLocalSchema(bool present, bool statements, string? expectedSchema)
    {
        if (expectedSchema == ExpressionSchema) return; // Exact tag checked again after binding.
        if (statements && expectedSchema != null)
            throw new InvalidDataException("GV2121: Compound updates, unbraced returns, generic guard clauses and char loop headers require give.module.v21.");
        if (expectedSchema != null && present != (expectedSchema == TypedLocalsSchema))
            throw new InvalidDataException("GV2120: Typed local module schema does not match its source.");
    }
    private const string UpdatesSchema = "give.module.v17";
    internal enum Feature { Original, Primitive, RecordReturn, Character, BytesOrCharConcat, Build, Lines, Generics, Templates, ArrayTemplates, ArrayBodies, PairTemplates, RecordState, Updates }
    private readonly Feature feature;
    public bool UsesUpdates => feature == Feature.Updates;
    public bool UsesRecordState => feature == Feature.RecordState;
    private bool HasArrayBodies => !IsTemplateLibrary && scoped?.Root.UsesArrays == true;
    private bool IsTemplateLibrary => feature is Feature.Templates or Feature.ArrayTemplates or Feature.PairTemplates;
    private string SourceSchema(string original) => feature switch
    {
        Feature.Original => original,
        Feature.Primitive => PrimitiveSchema,
        Feature.RecordReturn => RecordReturnSchema,
        Feature.Character => CharacterSchema,
        Feature.BytesOrCharConcat => BytesSchema,
        Feature.Build => BuildSchema,
        Feature.Lines => LinesSchema,
        Feature.Generics => GenericsSchema,
        Feature.Templates => TemplatesSchema,
        Feature.ArrayTemplates => ArrayTemplatesSchema,
        Feature.ArrayBodies => ArrayBodiesSchema,
        Feature.PairTemplates => PairTemplatesSchema,
        Feature.RecordState => RecordStateSchema,
        Feature.Updates => UpdatesSchema,
        _ => throw new InvalidOperationException("Unknown module feature.")
    };
    private const string DispatchSchema = "give.module.v3";
    private const string ContractSchema = "give.module.v2";
    private const string Schema = "give.module.v1";
    private readonly SyntaxTree? legacy;
    private SyntaxTree library => legacy ?? throw new InvalidOperationException("Expected a legacy module.");
    public string Name { get; }

    // Bind library-declared record ports to this module snapshot. Local
    // consumer records have only their explicit transport descriptors.
    public ScalarPart DescribePart(string name, ScalarPlan plan)
    {
        // Open records do not own any concrete scalar port. A consumer may
        // declare a record with the same short name in a different namespace.
        if (RequiresOwnerBindings) throw new InvalidDataException(OwnerRequirement);
        if (HasPredicates) throw new InvalidDataException(PredicatePackage);
        if (UsesTheorems) throw new InvalidDataException(TheoremPackage);
        if (UsesUpdates)
            throw new InvalidDataException("Update modules require a package consumer.");
        if (IsTemplateLibrary)
            throw new InvalidDataException("A template library cannot identify a concrete scalar part.");
        string? pin = null;
        string? Origin(string? descriptor)
        {
            if (descriptor?.StartsWith("record.", StringComparison.Ordinal) != true) return null;
            if (!RecordLayout.Ports(descriptor).Any(port => (scoped?.Root ?? library.Root).Types.Any(t =>
                t.Kind == DeclarationKind.Record && t.Name.Text == port.Layout.Name &&
                (scoped == null || scoped.Public.Contains(t.Name.Text))))) return null;
            return pin ??= Convert.ToHexStringLower(SHA256.HashData(Write()));
        }
        return new(name, plan, Origin(plan.Input), Origin(plan.Output));
    }

    private GiveModule(string name, SyntaxTree tree, Feature feature) =>
        (Name, legacy, this.feature) = (name, tree, feature);

    public static GiveModule Create(string name, SyntaxTree tree) => Create(name, tree, new());

    public static GiveModule Create(string name, SyntaxTree tree, GiveConstantLimits limits,
        CancellationToken cancellation = default) => CreateCore(name, tree, new(limits, cancellation));

    private static GiveModule CreateCore(string name, SyntaxTree tree, ConstantBuild build)
    {
        ArgumentNullException.ThrowIfNull(tree);
        if (tree.Tokens[0].Text == "namespace") return CreateCore(name, [tree.SourceText], build);
        if (RequiresPredicateSchema(tree.Root)) throw new InvalidDataException(PredicatePackage);
        if (!tree.Root.Theorems.IsEmpty) throw new InvalidDataException(TheoremPackage);
        if (tree.Root.UsesUpdates)
            throw new InvalidDataException("Updates require a scoped module and a package consumer.");
        if (tree.Root.UsesGenericPairs)
            throw new InvalidDataException("Two-parameter templates require a standalone public template library.");
        if (tree.Root.UsesArrays)
            throw new InvalidDataException("Array storage in a library requires a scoped module.");
        if (name is not { Length: <= 200 } || !SyntaxFacts.IsValidIdentifier(name))
            throw new InvalidDataException("Expected a Give module identifier of at most 200 characters.");
        if (GiveProject.SourceByteCount(tree.SourceText) > 1 << 20 || tree.Root.Types.Length > 64)
            throw new InvalidDataException("Module exceeds 1 MiB of source or 64 type declarations.");
        if (tree.Root.UsesFieldEquality)
            throw new InvalidDataException("GV2131: Pack a record declaring equality in a named namespace.");
        if (tree.Root.Types.Any(t => !t.Members.IsEmpty ||
            t.Kind == DeclarationKind.Record && !t.Requirements.IsEmpty))
            throw new InvalidDataException("Record operations and validators require a namespace in packed modules.");
        var issues = DataCompiler.CheckModule(tree, out var feature, out bool extendedBinding, build);
        if (!issues.IsEmpty) throw new GiveSourceError(tree.SourceText, issues[0]).Invalid();
        return new(name, tree, feature) { HasExtendedBinding = extendedBinding };
    }

    /// <summary>Export field and parameter order, nominal declarations, structural
    /// views, explicit claims and requirements before any scalar lowering.</summary>
    public byte[] Write() => WithFeatures(WriteProfile());

    private byte[] WriteProfile()
    {
        if (scoped != null) return WriteScoped();
        var declarations = GiveTypeNames.Canonical(library.Root);
        bool usesDispatch = declarations.Types.Any(t => !t.Methods.IsEmpty || !t.Overrides.IsEmpty);
        bool usesContracts = declarations.GiveContractDiagnostic() != null ||
            declarations.Types.Any(t => t.Kind == DeclarationKind.Record && (t.BaseType != null ||
                t.Interfaces.Any(id => declarations.Types.Any(other => other.Name.Text == id.Text &&
                    other.Kind == DeclarationKind.Shape))));
        string? Clause(ConditionSyntax? predicate) => predicate == null ? null :
            library.SourceText.Text.Substring(predicate.Span.Start, predicate.Span.Length);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = SyntaxSchema() ?? (UsesExtendedExpressions ? ExpressionSchema :
                HasTypedLocals ? TypedLocalsSchema : SourceSchema(usesDispatch ? DispatchSchema : usesContracts ? ContractSchema : Schema)),
            name = Name,
            types = declarations.Types.Select(t => new
            {
                name = t.Name.Text,
                kind = t.Kind.ToString().ToLowerInvariant(),
                extends = t.BaseType?.Text,
                implements = t.Interfaces.Select(i => i.Text),
                requires = t.Requirements.Select(r => r.Text),
                fields = t.Fields.Select(f => new { name = f.Name.Text, type = f.Type.Text })
            }),
            exports = declarations.Functions.Select(f => new
            {
                name = f.Name.Text,
                parameters = f.Parameters.Select((p, i) => new { name = p.Text, type = f.ParameterTypes[i].Text }),
                result = f.ReturnType!.Text
            }),
            source = library.SourceText.Text
        });
        if (usesContracts)
        {
            // Preserve the existing v1 serialization and pins for unchanged sources.
            var metadata = System.Text.Json.Nodes.JsonNode.Parse(bytes)!;
            if (declarations.Functions.Any(f => f.ConstantKeyword != null))
                metadata["constants"] = JsonSerializer.SerializeToNode(declarations.Functions
                    .Where(f => f.ConstantKeyword != null).Select(f => f.Name.Text));
            metadata["contracts"] = JsonSerializer.SerializeToNode(new
            {
                receivers = declarations.Types.Where(t => !t.Operations.IsEmpty)
                    .Select(t => new { type = t.Name.Text, operations = t.Operations.Select(o => o.Text) }),
                functions = declarations.Functions.Where(f => f.Requires != null || f.Ensures != null)
                    .Select(f => new { name = f.Name.Text, requires = Clause(f.Requires), ensures = Clause(f.Ensures) })
            });
            if (usesDispatch)
            {
                metadata["dispatch"] = JsonSerializer.SerializeToNode(new
                {
                    declarations = declarations.Types.SelectMany(t => t.Methods.Select(m => new
                    {
                        owner = t.Name.Text, name = m.Signature.Name.Text,
                        parameters = m.Signature.ParameterTypes.Skip(1).Select(p => p.Text),
                        result = m.Signature.ReturnType!.Text,
                        requires = Clause(m.Signature.Requires), ensures = Clause(m.Signature.Ensures),
                        fallback = m.Default?.Text
                    })),
                    providers = declarations.Types.SelectMany(t => t.Overrides.Select(o => new
                    {
                        owner = t.Name.Text, operation = o.Operation.Text, implementation = o.Implementation.Text
                    }))
                });
            }
            bytes = JsonSerializer.SerializeToUtf8Bytes(metadata);
        }
        return bytes.Length <= MaxBytes ? bytes : throw new InvalidDataException("Module exceeds 4 MiB.");
    }

    /// <summary>Validate a caller-pinned snapshot. Always regenerate the metadata from
    /// source so even an updated pin cannot bless conflicting declarations.</summary>
    public static GiveModule Read(ReadOnlySpan<byte> bytes, string expectedSha256) =>
        Read(bytes, expectedSha256, new());

    public static GiveModule Read(ReadOnlySpan<byte> bytes, string expectedSha256, GiveConstantLimits limits,
        CancellationToken cancellation = default) => ReadCore(bytes, expectedSha256, new(limits, cancellation));

    /// <summary>Check a batch of pinned libraries under one validation budget.
    /// The subsequent package bind independently checks the linked snapshot.</summary>
    public static ImmutableArray<GiveModule> ReadMany(
        IEnumerable<(ReadOnlyMemory<byte> Document, string Pin)> modules, GiveConstantLimits limits,
        CancellationToken cancellation = default) => ReadMany(GiveTextMode.Inline, modules, limits, cancellation);

    /// <summary>Check the source profile before replaying a pinned initializer.</summary>
    public static ImmutableArray<GiveModule> ReadMany(GiveTextMode mode,
        IEnumerable<(ReadOnlyMemory<byte> Document, string Pin)> modules, GiveConstantLimits limits,
        CancellationToken cancellation = default)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        ArgumentNullException.ThrowIfNull(modules);
        var build = new ConstantBuild(limits, cancellation);
        return ReadSet(mode, modules, build);
    }

    // Only replay source from a verified historical pin. Keep fresh inputs,
    // including the consumer of such a pin, under current header checking.
    private static bool ArchivedSchema(string? schema) => schema is
        Schema or ContractSchema or DispatchSchema or ScopedSchema or PrimitiveSchema or RecordReturnSchema or
        CharacterSchema or BytesSchema or BuildSchema or LinesSchema or GenericsSchema or TemplatesSchema or
        ArrayTemplatesSchema or ArrayBodiesSchema or PairTemplatesSchema or RecordStateSchema or UpdatesSchema or
        TheoremSchema or PredicateSchema or TypedLocalsSchema;

    internal static LexResult LexLegacyLoops(SourceText source)
    {
        var lex = Lexer.LexGive(source.Text);
        ImmutableArray<SyntaxToken>.Builder? tokens = null;
        for (int i = 0; i + 2 < lex.Tokens.Length; i++)
            if (lex.Tokens[i].Text == "foreach" && lex.Tokens[i + 1].Kind == TokenKind.OpenParen &&
                lex.Tokens[i + 2].Text == "int")
            {
                tokens ??= lex.Tokens.ToBuilder();
                tokens[i] = tokens[i] with { LegacyForeach = true };
            }
        return tokens == null ? lex : lex with { Tokens = tokens.DrainToImmutable() };
    }

    private static GiveModule ReadCore(ReadOnlySpan<byte> bytes, string expectedSha256, ConstantBuild build,
        GiveTextMode mode = GiveTextMode.Inline, ImmutableArray<GiveModule> imports = default)
    {
        if (bytes.Length > MaxBytes || Convert.ToHexStringLower(SHA256.HashData(bytes)) != expectedSha256)
            throw new InvalidDataException("Oversize module or incorrect SHA-256 pin.");
        try
        {
            var doc = JsonElement.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
            if (doc.ValueKind != JsonValueKind.Object ||
                !doc.TryGetProperty("schema", out var tag) || tag.ValueKind != JsonValueKind.String)
                throw new InvalidDataException("Expected a Give module document.");
            string schema = Profile(doc, mode);
            if (doc.TryGetProperty("source", out _) && doc.TryGetProperty("sources", out _))
                throw new InvalidDataException("Cannot mix flat and scoped module sources.");
            if (mode != GiveTextMode.Inline && StorageFor(schema) != ImportedStorage.None)
                throw new InvalidDataException(OwnerRequirement);
            if (mode != GiveTextMode.Inline && schema is ReadSchema or ReadDependencySchema)
                throw new InvalidDataException(ReadRequirement);
            if (mode != GiveTextMode.Inline && (schema is NestedSchema or NestedDependencySchema || KeySchema(schema)))
                throw new InvalidDataException(NestedRequirement);
            if (mode != GiveTextMode.Inline && schema is InferenceSchema or InferenceDependencySchema)
                throw new InvalidDataException(InferenceRequirement);
            if (mode != GiveTextMode.Inline && schema is CollectionSchema or CollectionDependencySchema)
                throw new InvalidDataException(CollectionRequirement);
            if (mode != GiveTextMode.Inline && schema is PeerSchema or PeerDependencySchema)
                throw new InvalidDataException(PeerRequirement);
            if (HasDependencies(schema))
            {
                if (mode != GiveTextMode.Inline || imports.IsDefaultOrEmpty)
                    throw new InvalidDataException("A module with imports requires current Give and all pinned dependencies.");
                return ReadScoped(doc, bytes, build, imports);
            }
            if (schema == ProjectionSchema && mode != GiveTextMode.Inline)
                throw new InvalidDataException("GV2124: Projected generic foreach requires current Give.");
            if (schema == ListSchema && mode != GiveTextMode.Inline)
                throw new InvalidDataException("GV2123: Trailing commas and generic foreach require current Give.");
            if (schema == ExpressionSchema && mode != GiveTextMode.Inline)
                throw new InvalidDataException("GV2121: Expression modules require current Give.");
            if (schema == TypedLocalsSchema && mode != GiveTextMode.Inline)
                throw new InvalidDataException("GV2120: Typed local modules require current Give.");
            if (schema == PredicateSchema && mode != GiveTextMode.Inline)
                throw new InvalidDataException(PredicatePackage);
            if (schema == TheoremSchema && mode != GiveTextMode.Inline)
                throw new InvalidDataException(TheoremPackage);
            if (schema is not (TheoremSchema or PredicateSchema or TypedLocalsSchema or ExpressionSchema or ListSchema or ProjectionSchema or PeerSchema or CollectionSchema or InferenceSchema or NestedSchema or ReadSchema or EqualitySchema or OrdinalSchema or RecordArraySchema or ArrayFieldSchema or NestedArraySchema) &&
                (doc.TryGetProperty("proofs", out _) || doc.TryGetProperty("theorems", out _)))
                throw new InvalidDataException("GV2114: Theorem metadata requires a compatible module version from give.module.v18 onward.");
            if (mode != GiveTextMode.Inline && schema == UpdatesSchema)
                throw new InvalidDataException("GV2093: Updates require current lowering.");
            if (mode != GiveTextMode.Inline && schema == RecordStateSchema)
                throw new InvalidDataException("GV2092: Record loop state requires current lowering.");
            bool shared = schema is PrimitiveSchema or RecordReturnSchema or CharacterSchema or BytesSchema or
                BuildSchema or LinesSchema or RecordStateSchema or TypedLocalsSchema or ExpressionSchema or ListSchema or ProjectionSchema or CollectionSchema;
            if (schema is NestedArraySchema or ArrayFieldSchema or RecordArraySchema or OrdinalSchema or EqualitySchema or ReadSchema or NestedSchema or InferenceSchema or PeerSchema or PredicateSchema or TheoremSchema or ScopedSchema or GenericsSchema or TemplatesSchema or ArrayTemplatesSchema or
                ArrayBodiesSchema or PairTemplatesSchema or UpdatesSchema || shared && doc.TryGetProperty("sources", out _))
            {
                if (mode != GiveTextMode.Inline && schema == PairTemplatesSchema)
                    throw new InvalidDataException("GV2085: Two-parameter templates require current Give with inline text.");
                if (mode != GiveTextMode.Inline && schema is ArrayTemplatesSchema or ArrayBodiesSchema)
                    throw new InvalidDataException("GV2085: Array modules require current Give with inline text.");
                var original = ReadScoped(doc, bytes, build);
                original.originalPin = expectedSha256;
                return original;
            }
            if (!shared && schema is not (Schema or ContractSchema or DispatchSchema) ||
                !doc.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String ||
                !doc.TryGetProperty("source", out var source) || source.ValueKind != JsonValueKind.String)
                throw new InvalidDataException("Expected a Give module document.");
            var file = new SourceText(source.GetString()!, "module.gv");
            var tree = ReadFeatures(doc) == SourceFeatures.None && ArchivedSchema(schema)
                ? SyntaxTree.ParseArchivedGive(file) : SyntaxTree.ParseGiveText(file);
            if (tree.Tokens[0].Text == "namespace")
                throw new InvalidDataException("A scoped module requires a sources array.");
            if (ReadFeatures(doc) != Features(tree.Root))
                throw new InvalidDataException(FeatureMismatch);
            CheckSyntaxSchema(schema, tree.Root.RequiresRecordSyntax, DataCompiler.UsesInferredCalls(tree.Root), tree.Root.UsesExtendedCollections, false, tree.Root.UsesForeachProjection,
                tree.Root.UsesTrailingCommaOrGenericForeach);
            if (schema is not (ListSchema or ProjectionSchema or CollectionSchema))
                CheckLocalSchema(tree.Root.UsesTypedLocals, tree.Root.UsesExtendedStatements, schema);
            var module = CreateCore(name.GetString()!, tree, build);
            var expected = module.Write();
            if (module.UsesRecordState || module.HasTypedLocals || module.UsesExtendedExpressions || module.UsesListSyntax || module.UsesExtendedCollections ? !bytes.SequenceEqual(expected) : !JsonElement.DeepEquals(doc, JsonElement.Parse(expected)))
                throw new InvalidDataException("Module metadata does not match its source.");
            return module;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            throw new InvalidDataException("Invalid Give module document.", e);
        }
    }

    /// <summary>The consumer and library share one declaration space. The ordinary
    /// Give binder checks all conversions before any record projections are erased.</summary>
    public GiveBinding Link(SyntaxTree consumer) => Link(consumer, GiveTextMode.Inline);

    public GiveBinding Link(SyntaxTree consumer, GiveTextMode textMode) => Link(consumer, textMode, new());

    public GiveBinding Link(SyntaxTree consumer, GiveTextMode textMode, GiveConstantLimits limits,
        CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(consumer);
        if (scoped == null && textMode != GiveTextMode.Inline && consumer.Root.RequiresRecordSyntax)
            throw new InvalidDataException(NestedRequirement);
        if (scoped == null && textMode != GiveTextMode.Inline && DataCompiler.UsesInferredCalls(consumer.Root))
            throw new InvalidDataException(InferenceRequirement);
        if (scoped == null && textMode != GiveTextMode.Inline &&
            (consumer.Root.UsesExtendedCollections || UsesExtendedCollections))
            throw new InvalidDataException(CollectionRequirement);
        if (scoped == null && textMode != GiveTextMode.Inline &&
            (consumer.Root.UsesTrailingCommaOrGenericForeach || UsesListSyntax))
            throw new InvalidDataException("GV2123: Trailing commas and generic foreach require current Give.");
        if (scoped == null && RequiresPredicateSchema(consumer.Root)) throw new InvalidDataException(PredicatePackage);
        if (!consumer.Root.Theorems.IsEmpty) throw new InvalidDataException(TheoremPackage);
        return scoped == null ? DataCompiler.LinkModule(consumer, library, textMode, new(limits, cancellation))
            : Link(consumer, [this], textMode, limits, cancellation);
    }

    public string Format(SyntaxTree consumer, Diagnostic diagnostic)
    {
        int offset = consumer.SourceText.Text.Length + 1;
        if (diagnostic.Span.Start < offset) return consumer.SourceText.Format(diagnostic);
        var span = new TextSpan(diagnostic.Span.Start - offset, diagnostic.Span.Length);
        if (scoped != null) return scoped.Format(diagnostic with { Span = span });
        return library.SourceText.Format(diagnostic with { Span = span });
    }
}

public static partial class DataCompiler
{
    // Parse each unit independently. Joining raw text would put module types
    // after consumer functions and change the meaning of otherwise valid files.
    // Shift library spans beyond consumer EOF for unambiguous diagnostics.
    internal static GiveBinding LinkModule(SyntaxTree consumer, SyntaxTree library, GiveTextMode textMode, ConstantBuild build)
    {
        if (consumer.Root.UsesUpdates || library.Root.UsesUpdates)
            throw new InvalidDataException("Updates require a package before scalar relocation.");
        if (consumer.Root.UsesGenericPairs || library.Root.UsesGenericPairs)
            throw new InvalidDataException("Two-parameter templates require a package before scalar relocation.");
        var errors = CheckSource(consumer);
        if (!errors.IsEmpty) return new(errors);
        if (Encoding.UTF8.GetByteCount(consumer.SourceText.Text) > 1 << 20)
            throw new InvalidDataException("Consumer exceeds 1 MiB of source.");
        // A user declaration in the consumer cannot replace a library's
        // implicit RResult. Rebinding an identity helper could otherwise
        // silently change both its parameter and its return type.
        var implicitResults = library.Root.Types.Where(t => t.Kind == DeclarationKind.Record)
            .Select(t => t.Name.Text + "Result").ToHashSet(StringComparer.Ordinal);
        implicitResults.ExceptWith(library.Root.Types.Select(t => t.Name.Text));
        implicitResults.ExceptWith(library.Root.Functions.Select(f => f.Name.Text));
        foreach (var name in consumer.Root.Types.Select(t => t.Name)
            .Concat(consumer.Root.Functions.Select(f => f.Name)))
            if (implicitResults.Contains(name.Text))
                return new([new("GV2010", $"'{name.Text}' is a library result type.", name.Span)]);
        int offset = consumer.SourceText.Text.Length + 1;
        var source = new SourceText(new string(' ', offset) + library.SourceText.Text);
        var relocated = library.Root.Functions.Any(f => f.LegacySerialCalls) || library.Tokens.Any(t => t.LegacyForeach)
            ? SyntaxTree.ParseArchivedGive(source)
            : SyntaxTree.ParseGiveText(source);
        var shifted = GiveTypeNames.Canonical(relocated.Root);
        var local = GiveTypeNames.Canonical(InferPrivateCalls(consumer.Root), GiveTypeNames.DeclaresString(shifted));
        shifted = GiveTypeNames.Protect(shifted, local.Types.Select(t => t.Name.Text));
        var root = new CompilationUnitSyntax([.. shifted.Functions, .. local.Functions], new(0, shifted.Span.End))
        {
            Types = [.. shifted.Types, .. local.Types]
        };
        if (!local.UsesArrays && !local.UsesNestedRecordFields && !local.UsesGenericRecords) return BindScope(root, textMode, build);
        var names = consumer.Tokens.Concat(library.Tokens).Where(t => t.Kind == TokenKind.Identifier)
            .Select(t => t.Text).ToImmutableHashSet(StringComparer.Ordinal);
        return BindScope(root with { RecordSourceNames = names }, textMode, build,
            [new(0, 0, local.LegacyColumns), new(offset, offset, false)]);
    }

    internal static ImmutableArray<Diagnostic> CheckModule(SyntaxTree tree, out GiveModule.Feature feature, out bool extendedBinding, ConstantBuild build)
    {
        var diagnostics = CheckSource(tree);
        extendedBinding = false;
        feature = GiveModule.Feature.Original;
        return diagnostics.IsEmpty ? CheckScope(GiveTypeNames.Canonical(tree.Root), null, out feature, out extendedBinding, out _, build) : diagnostics;
    }

    private sealed partial class Analysis
    {
        public ImmutableArray<Diagnostic> CheckModule(CompilationUnitSyntax root, ImmutableHashSet<string>? visible = null,
            ImmutableArray<GiveUnit> files = default)
        {
            if (root.UsesArrays && visible == null)
                return [new("GV4011", "Array storage requires a scoped package.", root.Span)];
            if ((root.UsesArrays || root.UsesGenericRecords || root.UsesNestedRecordFields) && !files.IsDefault && files.Length > 1)
            {
                // Keep private applications in the file that introduced them.
                recordFileStarts = new int[files.Length];
                for (int i = 1; i < files.Length; i++)
                    recordFileStarts[i] = recordFileStarts[i - 1] + files[i - 1].Source.Text.Length + 1;
            }
            if (root.UsesClosedGenerics || root.UsesArrays)
            {
                if (visible == null && root.Types.FirstOrDefault(t => t.TypeParameter != null) is { } template)
                    return [new("GV2085", "A library with generic records requires a namespace.", template.Name.Span)];
                if (visible == null)
                    return [new("GV2085", "Generic helpers require a private declaration in a scoped module.",
                        root.Functions.First(f => f.TypeParameter != null).Name.Span)];
                root = CloseGenerics(root);
                if (errors.Count != 0) return Diagnostics();
            }
            var exposed = files.IsDefault ? visible : visible?.Union(files.SelectMany(file => file.Internal));
            CheckFunctions(root, exposed == null ? null : exposed.Contains);
            // An update is callable by Give clients, never a scalar entry.
            var exported = root.Functions.Where(f => f.MutParameter == null).Select(f => f.Name.Text).Concat(dispatch.Keys)
                .Where(name => visible == null || visible.Contains(name)).ToImmutableArray();
            if (visible == null || !exported.IsEmpty) CheckExports(exported, scopedModule: visible != null);
            foreach (var function in functions.Values)
            {
                if (function.Syntax.Name.Text == "main")
                    Error("GV2010", function.Syntax.Name.Span, "The consumer supplies main.");
                if (function.Parameters.Contains(TextKind.View) || function.Result == TextKind.View)
                    Error("GV2005", function.Syntax.Name.Span, "A borrowed view cannot cross an export.");
            }
            return Diagnostics();
        }
    }
}
