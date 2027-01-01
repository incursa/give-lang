// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.MapExecution;

namespace Monad.Compiler;

/// <summary>Only an independently approved query pin authenticates the program,
/// its typed windows and the ordered table. No providers are supplied at run time.</summary>
public sealed record GiveCollectionResult(GiveBinding Binding, FrozenIndex? Index, FrozenQuery? Query)
{
    public ImmutableArray<Diagnostic> Diagnostics => Binding.Diagnostics;
}

public static partial class DataCompiler
{
    private static FrozenKind? CollectionKind(string? name) => name switch
    {
        "FrozenArray" => FrozenKind.Array,
        "FrozenSet" => FrozenKind.Set,
        "FrozenMap" => FrozenKind.Map,
        _ => null
    };

    /// <summary>Syntax-only detection. This performs no build or input acquisition.</summary>
    public static bool IsCollectionSource(SyntaxTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        return tree.Root.Functions.Any(f => f.ConstantKeyword != null && CollectionKind(f.ReturnType?.Text) != null &&
            !tree.Root.Types.Any(t => t.Name.Text == f.ReturnType!.Text));
    }

    /// <summary>Produce checked rows and a closed read-only query. Supply a fresh private
    /// destination and discard it on failure. Stream.Null verifies without retaining the data.</summary>
    public static GiveCollectionResult FreezeCollections(SyntaxTree tree, Stream destination,
        GiveConstantLimits? limits = null, FrozenTableLimits? tableLimits = null,
        FrozenCollectionLimits? collectionLimits = null, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(destination);
        var build = new ConstantBuild(limits ?? new(), cancellation);
        tableLimits ??= new();
        tableLimits.CheckCounts(0, 0);
        if (!tree.Diagnostics.IsEmpty) return new(new(tree.Diagnostics), null, null);
        var encoding = CheckEncoding(tree.SourceText);
        if (!encoding.IsEmpty) return new(new(encoding), null, null);
        if (tree.Unit is not { } unit || !unit.Imports.IsEmpty || !unit.Hooks.IsEmpty ||
            !unit.Public.Contains("main") || !IsCollectionSource(tree) || IsFrozenSource(tree))
            return new(new([new("GV2088", "Use private frozen collections in one namespace with public main, without imports, host operations or page tables.",
                tree.Tokens[0].Span)]), null, null);
        if (VerifyTheorems(ref unit) is { } failure) return new(new([failure]), null, null);
        var analysis = new Analysis(true, [], unified:true) { Build = build };
        return analysis.BuildCollections(unit, destination, tableLimits, collectionLimits ?? new());
    }

    private sealed partial class Analysis
    {
        private sealed record CollectionSource(FunctionSyntax Declaration, FrozenKind Kind, SyntaxToken First,
            SyntaxToken? Second, int Slot)
        {
            internal string Prefix => "host.Tables.C" + Slot.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".";
            internal string Output => (Second ?? First).Text;
        }

        private Dictionary<string, CollectionSource>? collections;

        // The count retains the declaration's owner, ordinary expression, original
        // source span and constant quotas. Its private int must never be readable
        // as a source value. Table reads bind separately to the sealed resolver.
        private GiveUnit ExtractCollections(GiveUnit unit)
        {
            collections = new(StringComparer.Ordinal);
            var root = GiveTypeNames.Canonical(unit.Root);
            var types = root.Types.Select(t => t.Name.Text).ToHashSet(StringComparer.Ordinal);
            var functions = ImmutableArray.CreateBuilder<FunctionSyntax>();
            foreach (var fn in root.Functions)
            {
                if (fn.ConstantKeyword == null || CollectionKind(fn.ReturnType?.Text) is not { } kind ||
                    types.Contains(fn.ReturnType!.Text))
                {
                    functions.Add(fn);
                    continue;
                }
                string builder = "Freeze" + kind;
                bool map = kind == FrozenKind.Map;
                if (unit.Exposes(fn.Name.Text) || fn.Name.Text == "main" ||
                    Ungroup(fn.ReturnExpression) is not InvocationSyntax
                    { IsMember:false, IsCall:false, TypeArgument:null } call ||
                    call.Name.Text != builder || call.Arguments.Length != (map ? 3 : 2) ||
                    CollectionName(call.Arguments[1]) is not { } first ||
                    map && CollectionName(call.Arguments[2]) == null)
                {
                    string form = map ? "(count, KeyAt, ValueAt)" : "(count, ItemAt)";
                    Error("GV2088", fn.Span, $"Expected private const {fn.ReturnType.Text} Name = {builder}{form}.");
                    continue;
                }
                if (!collections.TryAdd(fn.Name.Text, new(fn, kind, first,
                    map ? CollectionName(call.Arguments[2]) : null, collections.Count)))
                {
                    Error("MS5103", fn.Name.Span, $"Duplicate collection '{fn.Name.Text}'.");
                    continue;
                }
                var count = call.Arguments[0];
                functions.Add(fn with
                {
                    ReturnType = fn.ReturnType with { Text = "int" },
                    ReturnExpression = count is ComputedArgumentSyntax expression
                        ? expression.Expression : new ReferenceExpressionSyntax((ReferenceSyntax)count, count.Span)
                });
            }
            foreach (var f in root.Functions)
                if (f.Name.Text is "FreezeArray" or "FreezeSet" or "FreezeMap")
                    Error("GV2088", f.Name.Span, "A collection builder name cannot be redeclared in a frozen application.");
            return unit with { Root = root with { Functions = functions.ToImmutable() } };
        }

        private static ExpressionSyntax? Ungroup(ExpressionSyntax? expression)
        {
            while (expression is ParenthesizedExpressionSyntax group) expression = group.Expression;
            return expression;
        }

        private static SyntaxToken? CollectionName(ArgumentSyntax arg) => arg switch
        {
            ReferenceSyntax { Port:null } reference => reference.Name,
            ComputedArgumentSyntax value when Ungroup(value.Expression) is
                ReferenceExpressionSyntax { Reference.Port:null } reference => reference.Reference.Name,
            _ => null
        };

        private void CheckCollectionSignatures()
        {
            foreach (var source in collections!.Values)
            {
                Check(source.First, source.Kind != FrozenKind.Array);
                if (source.Second != null) Check(source.Second, false);
            }

            void Check(SyntaxToken token, bool key)
            {
                if (functions.TryGetValue(token.Text, out var body) && body.Syntax.ConstantKeyword == null &&
                    body.Syntax.MutParameter == null &&
                    body.Parameters is [TextKind.Int] && (OwnedScalar(body.Result) ||
                        !key && body.Result == TextKind.Record && body.Syntax.ReturnType is { } result &&
                        records.ContainsKey(result.Text) && !ContainsArray(result.Text))) return;
                string resultType = key ? "a scalar key" : "an owned scalar or concrete record";
                Error("GV2088", token.Span, $"Expected a function from int to {resultType}.");
            }
        }

        // Inspect the unpruned graph, including captured arguments, validators,
        // nested iterations, uncalled closures and declarations with zero rows.
        private void CheckCollectionDependencies()
        {
            var roots = dependencyOrder.Where(f => f.Syntax.ConstantKeyword != null).ToList();
            foreach (var source in collections!.Values)
            {
                roots.Add(functions[source.First.Text]);
                roots.Add(functions[source.Output]);
            }
            foreach (var dependency in Closure(roots, includeDeclarations:true))
            foreach (var step in dependency.Steps)
                if (step.Target == null && step.Op.StartsWith("host.Tables.", StringComparison.Ordinal))
                    Error("GV2088", step.Span, "A constant or row producer cannot read a frozen collection during its build.");
        }

        private CollectionSource? Collection(ArgumentSyntax arg) =>
            collections != null && CollectionName(arg) is { } token
                ? collections.GetValueOrDefault(token.Text) : null;

        private CollectionSource? Collection(ExpressionSyntax receiver) =>
            collections != null && Ungroup(receiver) is ReferenceExpressionSyntax
                { Reference.Port:null } name ? collections.GetValueOrDefault(name.Reference.Name.Text) : null;

        private Value CollectionCount(CollectionSource source, TextSpan span, Context scope, EmitValue emit) =>
            emit(source.Prefix + "Count", TextKind.Int, [], span, scope);

        private Value CollectionLookup(CollectionSource source, Value key, bool contains,
            TextSpan keySpan, TextSpan span, Context scope, EmitValue emit)
        {
            var input = source.Kind == FrozenKind.Array ? TextKind.Int : functions[source.First.Text].Result!.Value;
            key = ConvertPrimitive(key, input, keySpan, scope, emit);
            if (key.Kind != input)
            {
                Error("GV2088", keySpan, $"Expected {Name(input)} for '{source.Declaration.Name.Text}'.");
                return default;
            }
            if (contains)
                return emit(source.Prefix + "Contains", TextKind.Bool, [key.Slot], span, scope);

            var result = functions[source.Output].Syntax.ReturnType!;
            return Read(result, source.Prefix + "Get");

            // All rows came through the producer's checked publication. The
            // independently approved query pin binds definitions, types and
            // exact bytes. Rebuild nominal records from the demanded columns
            // without running the producer or repeating validator bodies.
            Value Read(SyntaxToken type, string operation)
            {
                if (records.TryGetValue(type.Text, out var row))
                {
                    int[] fields = [.. row.Fields.Select(field =>
                        Read(field.Type, operation + "." + field.Name.Text).Slot)];
                    return emit("Record", TextKind.Record, fields, span, scope, resource:type.Text)
                        with { Product = type.Text };
                }
                return emit(operation, TypeOf(type), [key.Slot], span, scope);
            }
        }

        public GiveCollectionResult BuildCollections(GiveUnit unit, Stream destination, FrozenTableLimits limits,
            FrozenCollectionLimits policy)
        {
            var at = unit.Root.Span;
            GiveCollectionResult Failed() => new(new(Diagnostics()), null, null);
            try
            {
                unit = ExtractCollections(unit);
                if (errors.Count != 0) return Failed();
                var declarations = collections!.Values.ToArray();
                if (declarations.Length is < 1 or > 64)
                    throw new InvalidDataException("Expected 1 to 64 frozen collections.");
                at = declarations[0].Declaration.Name.Span;
                limits.CheckCounts(0, declarations.Length);
                BeginBuild(new Dictionary<string, DeferredBody>(StringComparer.Ordinal));
                var definitions = BindUnit(unit, [], [], out var exports, out _);
                var main = exports.SingleOrDefault(e => e.Signature.Name.Text == "main");
                if (main == null || !main.IsEntry && main.RecordResult == null)
                    throw new InvalidDataException("Frozen main needs owned scalar inputs and a scalar or public record result.");
                at = main.Signature.Name.Span;
                var program = GivePackage.Emit(definitions, [main.Name], recordResults:
                    main.RecordResult == null ? [] : [main.RecordResult.Value]);
                var sources = new FrozenSource[declarations.Length];
                // Distinguish a shared producer from independently checked
                // producers whose canonical bytes happen to agree.
                var producers = new Dictionary<(FrozenKind, string, string?, int), FrozenSource>();
                var schemas = ImmutableArray.CreateBuilder<FrozenCollectionSchema>();
                foreach (var declaration in declarations)
                {
                    Build.Cancellation.ThrowIfCancellationRequested();
                    var label = declaration.Declaration.Name;
                    at = declaration.Declaration.ReturnExpression!.Span;
                    var countBody = functions[label.Text];
                    int count = countBody.Steps[countBody.Output].Literal!.Value;
                    string first = declaration.First.Text;
                    string? second = declaration.Second?.Text;
                    var id = (declaration.Kind, first, second, count);
                    if (!producers.TryGetValue(id, out var source))
                    {
                        var roots = second == null || second == first ? new[] { first } : [first, second];
                        var results = ImmutableArray.CreateBuilder<EntryRecordResult>();
                        foreach (string name in roots)
                        {
                            var f = functions[name];
                            if (f.Result == TextKind.Record)
                                results.Add(new(unit.Name + "." + name, ["int"], buildPort!(f.Syntax.ReturnType!.Text)));
                        }
                        var package = GivePackage.Emit(definitions, [.. roots.Select(n => unit.Name + "." + n)],
                            recordResults:results.ToImmutable());
                        source = FrozenProducer.Create(package, declaration.Kind, count, unit.Name + "." + first,
                            second == null ? null : unit.Name + "." + second, Build.Meter, Build.Cancellation);
                        FrozenCollection.CheckMinimum(source, policy, limits);
                        // Keep the current declaration available for quota and
                        // storage diagnostics, including an encoder failure after
                        // a successful row and an alias of a previous producer.
                        source = source with { Items = Rows(source, declaration) };
                        producers.Add(id, source);
                    }
                    sources[declaration.Slot] = source;
                    schemas.Add(source.Schema);
                    (constantInfo ??= [])[label.Span] = new(TextKind.Record, null, null) { ItemCount = count };
                }

                // A combined minimum (several slots or distinct blobs) belongs
                // to the whole snapshot. Enumeration resets the location for
                // the actual producer before charging its very first row.
                at = unit.Root.Span;
                var index = FrozenCollection.CreateQueryTable(destination, sources, policy, limits, Build.Cancellation);
                at = main.Signature.Name.Span;
                var query = FrozenQuery.Create(program, schemas.ToImmutable(), index);
                return new(SuccessfulBinding(() => Unsupported(main.Signature, "Use give freeze and an approved frozen query.")),
                    index, query);

                IEnumerable<FrozenItem> Rows(FrozenSource source, CollectionSource item)
                {
                    at = item.Declaration.ReturnExpression!.Span;
                    foreach (var row in source.Items) yield return row;
                }
            }
            catch (InvalidDataException e) when (e.InnerException is GiveSourceError source)
            {
                errors.Clear();
                errors.Add(source.Issue);
            }
            catch (CheckedWorkLimitException e)
            {
                string name = collections!.Values.FirstOrDefault(t => t.Declaration.ReturnExpression?.Span == at)
                    ?.Declaration.Name.Text ?? "collection";
                errors.Add(ConstantBuild.Exhausted(name, at, e));
            }
            catch (FrozenTableLimitException e) { Error("GV2080", at, Explain(e)); }
            catch (Exception e) when (e is InvalidDataException or ArithmeticException)
            {
                Error("GV2088", at, Explain(e));
            }
            return Failed();

            string Explain(Exception error)
            {
                var source = collections?.Values.FirstOrDefault(s => s.Declaration.ReturnExpression?.Span == at);
                return source == null ? error.Message : $"Collection '{source.Declaration.Name.Text}': {error.Message}";
            }
        }
    }
}
