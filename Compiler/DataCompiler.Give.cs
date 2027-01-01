// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;
using static Monad.Compiler.TextKind;

namespace Monad.Compiler;

/// <summary>Rebuild a pre-constant plan explicitly. The mode applies to all
/// source bodies in this build. Already pinned plans are never translated.</summary>
public enum GiveTextMode { Inline, LegacyExpansion }

/// <summary>A source snapshot checked without choosing a target. Planning
/// can report a capability limit without changing any binding.</summary>
public sealed class GiveBinding
{
    public ImmutableArray<Diagnostic> Diagnostics { get; }
    // A source bundle must also reproduce checking of uncalled definitions
    // and initializers folded to something other than text.
    public bool UsesInlineText { get; internal init; }
    public bool UsesEntryViews { get; internal init; }
    /// <summary>True when a checked standalone console entry can request input from the host.</summary>
    public bool ReadsConsoleInput { get; internal init; }
    public bool UsesBlocks { get; internal init; }
    public bool UsesProjectedCaptures { get; internal init; }
    public bool UsesContextualNames { get; internal init; }
    public bool UsesPrimitives { get; internal init; }
    public bool UsesRecordReturns { get; internal init; }
    public bool UsesRecordState { get; internal init; }
    public bool UsesCharacters { get; internal init; }
    public bool UsesBytesOrCharConcat { get; internal init; }
    /// <summary>Includes a checked text-plus-int join, text range, independent array length or owned array traversal.</summary>
    public bool HasExtendedBinding { get; internal init; }
    public bool UsesBuildEvaluation { get; internal init; }
    public bool UsesLineConstants { get; internal init; }
    internal GiveSourceInfo Info { get; init; } = GiveSourceInfo.Empty;
    /// <summary>Folded constants keyed by declaration name span, available only for successful source bindings.</summary>
    public ImmutableDictionary<TextSpan, GiveConstantInfo> Constants => Info.Constants;
    /// <summary>Return types for nonescaping functions keyed by their local declaration in this source.</summary>
    public ImmutableDictionary<TextSpan, string> LocalResults => Info.Locals;
    /// <summary>Resolved types keyed by local declarations and scalar outcome calls, before pruning or specialization.</summary>
    public ImmutableDictionary<TextSpan, string> LocalTypes => Info.Values;
    public ImmutableDictionary<TextSpan, GiveCallInfo> Calls => Info.Calls;
    /// <summary>Checked type arguments keyed by the callee name span. Explicit calls have no entry.</summary>
    public ImmutableDictionary<TextSpan, string> InferredArguments => Info.InferredArguments;
    /// <summary>Declaring shape or interface at the member name of a contract call. Excludes record-owned members.</summary>
    public ImmutableDictionary<TextSpan, string> OperationContracts => Info.OperationContracts;
    /// <summary>Index classification at the opening bracket and each from-end caret.
    /// For an array, T[] identifies the typed receiver and distinguishes its T
    /// from a byte read (int), scalar text access (char) or numeric bit (bit).
    /// Other entries identify the indexed element or range type.</summary>
    public ImmutableDictionary<TextSpan, string> IndexTypes => Info.IndexTypes;
    public ImmutableDictionary<TextSpan, GiveOperator> Operators => Info.Operators;
    /// <summary>Resolved direct string arguments keyed by the literal's source span.</summary>
    public ImmutableDictionary<TextSpan, GiveTextArgument> TextArguments => Info.Text;
    private readonly Func<GiveAnalysis>? lower;

    internal GiveBinding(ImmutableArray<Diagnostic> diagnostics, Func<GiveAnalysis>? lower = null) =>
        (Diagnostics, this.lower) = (diagnostics, lower);

    public GiveAnalysis Plan() => lower?.Invoke() ?? new(null, Diagnostics);
}

public static partial class DataCompiler
{
    /// <summary>Bind every declaration before choosing a plan representation.
    /// No target, entry point heuristic or fallback parser participates in binding.</summary>
    public static GiveBinding BindGive(SyntaxTree tree) => BindGive(tree, GiveTextMode.Inline);

    public static GiveBinding BindGive(SyntaxTree tree, GiveTextMode textMode) => BindGive(tree, textMode, false);

    // Source archives created before demand-based emission require the original
    // slot numbering, including dormant instructions and console helpers.
    public static GiveBinding BindGive(SyntaxTree tree, GiveTextMode textMode, bool replay) =>
        BindGive(tree, textMode, replay, new());

    public static GiveBinding BindGive(SyntaxTree tree, GiveTextMode textMode, bool replay,
        GiveConstantLimits limits, CancellationToken cancellation = default)
        => BindGiveCore(tree, textMode, replay, new(limits, cancellation));

    private static GiveBinding BindGiveCore(SyntaxTree tree, GiveTextMode textMode, bool replay, ConstantBuild build,
        Action<DataGraph>? capture = null)
    {
        ArgumentNullException.ThrowIfNull(tree);
        if (!Enum.IsDefined(textMode)) throw new ArgumentOutOfRangeException(nameof(textMode));
        if ((replay || textMode == GiveTextMode.LegacyExpansion) && tree.Root.RequiresRecordSyntax)
            return new([new("GV2128", "Constructed record fields, fixed type arguments and record equality require current Give.", tree.Root.Span)]);
        if ((replay || textMode == GiveTextMode.LegacyExpansion) && UsesInferredCalls(tree.Root))
            return new([new("GV2127", "Inferred generic calls require current Give.", tree.Root.Span)]);
        if ((replay || textMode == GiveTextMode.LegacyExpansion) && tree.Root.UsesExtendedCollections)
            return new([new("GV2126", "Guarded generic foreach, integer index arithmetic, fixed int or bool storage and private unary fields require current Give.", tree.Root.Span)]);
        if ((replay || textMode == GiveTextMode.LegacyExpansion) && tree.Root.UsesTrailingCommaOrGenericForeach)
            return new([new("GV2123", "Trailing commas and generic foreach require current Give.", tree.Root.Span)]);
        if ((replay || textMode == GiveTextMode.LegacyExpansion) && tree.Root.UsesExtendedStatements)
            return new([new("GV2121", "Compound updates, unbraced returns, generic guard clauses, char loop headers, explicit loop starts and cursor loops require current Give.", tree.Root.Span)]);
        if ((replay || textMode == GiveTextMode.LegacyExpansion) && tree.Root.UsesTypedLocals)
            return new([new("GV2120", "Typed locals require current Give. Remove --legacy-text or --rebuild-original.", tree.Root.Span)]);
        CompilationUnitSyntax ForBinding(CompilationUnitSyntax root) =>
            replay || textMode != GiveTextMode.Inline ? root : InferPrivateCalls(root);
        if (tree.Tokens[0].Text == "namespace")
        {
            var encoding = CheckEncoding(tree.SourceText);
            if (!encoding.IsEmpty) return new(encoding);
            GiveUnit unit;
            try { unit = tree.Unit ?? GiveUnit.ParseCore(tree.SourceText); }
            catch (GiveSourceError error) { return new([error.Issue]); }
            var at = tree.Tokens[0].Span;
            if (unit.HasArrayPorts)
                return new([new("GV4011", "Record array ports require a retained package.",
                    GiveUnit.ArrayPorts(unit.Root, unit.Public).First().Span)]);
            if (!unit.Root.Theorems.IsEmpty)
            {
                if (textMode != GiveTextMode.Inline || replay)
                    return new([new("GV2114", "Theorems require current Give with inline text.", at)]);
                if (VerifyTheorems(ref unit) is { } failure) return new([failure]);
            }
            if (!unit.Hooks.IsEmpty)
                return new([new("GV4012", "Host declarations need a package. Use give check --package with all units.", at)]);
            if ((IsFrozenSource(tree) || IsCollectionSource(tree)) && unit.Imports.IsEmpty)
                return new([new("GV2081", "This application needs a verified table. Use give freeze SOURCE.gv NEW_DIRECTORY.", at)]);
            if (unit.Imports is ["Give.Console"])
            {
                var root = ForBinding(unit.Root);
                if (!ReferenceEquals(root, unit.Root)) unit = unit with { Root = root };
                return BindConsole(GiveTypeNames.Canonical(unit), at, textMode, replay, build);
            }
            if (unit.Imports.Contains("Give.Console"))
                return new([new("GV4012", "Supply pure Console libraries before the caller. Use give check --source LIBRARY.gv CALLER.gv or give check --module FILE SHA256 CALLER.gv. The same options work with give test and give run.", at)]);
            if (!unit.Imports.IsEmpty)
                return new([new("GV4012", "Supply imports with give check --link MODULE.json SHA256 CONSUMER.gv or give check --package. For local int to int cases, use give inspect --package with the source and pins.", at)]);
            if (!unit.Root.Functions.Any(f => f.Name.Text == "main"))
                return new([new("GV4012", $"Use give check --pack {unit.Name} with all library files or give check --package for a service.", at)]);
            if (!unit.Public.Contains("main"))
                return new([new("GV4012", "A namespaced application must export public main.", at)]);
            return new Analysis(true, [], true, textMode, replay) { Build = build, CaptureLink = capture }
                .BindGive(GiveTypeNames.Canonical(ForBinding(unit.Root)), name => unit.Exposes(name));
        }
        if (!tree.Root.Theorems.IsEmpty)
            return new([new("GV2114", "A theorem needs a Give namespace.", tree.Root.Theorems[0].Name.Span)]);
        var diagnostics = CheckSource(tree);
        return diagnostics.IsEmpty ? new Analysis(true, [], true, textMode, replay) { Build = build, CaptureLink = capture }.BindGive(GiveTypeNames.Canonical(ForBinding(tree.Root))) : new(diagnostics);
    }

    private static Diagnostic? VerifyTheorems(ref GiveUnit unit)
    {
        if (unit.Root.Theorems.IsEmpty) return null;
        try { _ = new GiveTheorems([unit]); }
        catch (InvalidDataException e) when (e.InnerException is GiveSourceError source)
        { return source.Issue; }
        catch (InvalidDataException e) { return new("GV2112", e.Message, unit.Root.Theorems[0].Name.Span); }
        unit = unit.WithoutTheorems();
        return null;
    }

    public static GiveAnalysis AnalyzeGive(SyntaxTree tree) => BindGive(tree).Plan();

    private static readonly Dictionary<string, TextKind> GiveTypes =
        Enum.GetValues<TextKind>().Where(t => t != Record).ToDictionary(t => t.ToString().ToLowerInvariant(), StringComparer.Ordinal);

    private enum Operand { Values, Decoder, Function }
    private sealed record Builtin(TextKind Source, TextKind Result, int Arity, Operand Last = Operand.Values);
    private sealed record BoundBuiltin(TextKind Type, int[] Inputs, string? Binding);

    // The first operand always has ordinary value semantics. Decoder contracts
    // and stage functions are names, never calls to execute during binding.
    private static readonly Dictionary<string, Builtin> Builtins = new(StringComparer.Ordinal)
    {
        ["CodePoint"] = new(Int, Text, 1),
        ["CodePointAt"] = new(Text, Int, 2),
        ["CodePointCount"] = new(Text, Int, 1),
        ["ReplaceByte"] = new(Bytes, Bytes, 3),
        ["Decode"] = new(Lines, Ints, 2, Operand.Decoder),
        ["Segments"] = new(Bytes, Slices, 2),
        ["Packets"] = new(Bytes, Slices, 2),
        ["Slice"] = new(Slices, Slices, 3),
        ["CountWhere"] = new(Slices, Ints, 2, Operand.Function),
        ["WrappingCountWhere"] = new(Slices, Ints, 2, Operand.Function),
        ["SumBytes"] = new(Slices, Ints, 1),
        ["Lengths"] = new(Slices, Ints, 1),
        ["Map"] = new(Ints, Ints, 2, Operand.Function),
        ["Filter"] = new(Ints, Ints, 2, Operand.Function),
        ["CheckedMap"] = new(Ints, Ints, 2, Operand.Function),
        ["CheckedFilter"] = new(Ints, Ints, 2, Operand.Function),
        ["WrappingMap"] = new(Ints, Ints, 2, Operand.Function),
        ["WrappingFilter"] = new(Ints, Ints, 2, Operand.Function),
        ["Take"] = new(Ints, Ints, 2),
        ["Widen"] = new(Int, Long, 1),
        ["Narrow"] = new(Long, Int, 1),
        ["Byte"] = new(Int, Bytes, 1),
        ["ByteAt"] = new(Bytes, Int, 2),
        ["Retain"] = new(View, Bytes, 1),
        ["Sum"] = new(Ints, Long, 1),
        ["Histogram"] = new(Ints, Counts, 2),
        ["Indexed"] = new(Ints, Indexed, 1)
    };

    private sealed partial class Analysis
    {
        private async Traversal<BoundBuiltin?> BindBuiltin(InvocationSyntax call, Builtin signature,
            Func<ArgumentSyntax, Traversal<Value>> bind,
            Func<Value, TextKind, TextSpan, Value> convert)
        {
            var args = call.Arguments;
            var name = call.Name.Text;
            if (args.Length != signature.Arity)
            {
                Error("MS5107", call.Name.Span, $"'{name}' expects {signature.Arity} argument(s), got {args.Length}.");
                return null;
            }
            int[] slots = new int[signature.Last == Operand.Values ? args.Length : args.Length - 1];
            for (int i = 0; i < slots.Length; i++)
            {
                var value = await bind(args[i]);
                if (i == 0 && name == "Slice" && value.Kind is { } kind &&
                    GiveCollection.ByteAccess(kind, CollectionAccess.Slice))
                    signature = new(kind, View, 3);
                if (i == 0 && name == "ByteAt" && value.Kind is { } source &&
                    GiveCollection.ByteAccess(source, CollectionAccess.Index))
                    signature = new(source, Int, 2);
                if (i == 0 && name == "Widen" && value.Kind == Ints) signature = new(Ints, Longs, 1);
                if (i == 0 && name is "Sum" or "Indexed" && value.Kind == Longs)
                    signature = signature with { Source = Longs };
                var expected = i == 0 ? signature.Source : Int;
                value = convert(value, expected, args[i].Span);
                if (value.Kind is { } actual && actual != expected)
                    Error("MS5108", args[i].Span,
                        $"Argument {i + 1} of '{name}' expects {Name(expected)}, got {Name(actual)}." +
                        RetainHint(expected, actual));
                slots[i] = value.Slot;
            }
            string? binding = null;
            if (signature.Last == Operand.Decoder)
            {
                if (args[^1] is ReferenceSyntax { Port: { } port } reference)
                    binding = reference.Name.Text + "." + port.Text;
                if (binding is not ("Http.Status" or "Numbers.Int32"))
                    Error("GV2001", args[^1].Span, "Expected Http.Status or Numbers.Int32.");
            }
            if (signature.Last == Operand.Function)
            {
                binding = args[^1].Name.Text;
                if (args[^1] is not ReferenceSyntax { Port: null } ||
                    !functions.TryGetValue(binding, out var f) || f.Parameters is not [Int] || f.Result != Int)
                    Error("GV2002", args[^1].Span, "Expected the name of an int function with one int parameter.");
            }
            return new(signature.Result, slots, binding);
        }

        public bool UsesInlineText { get; private set; }
        public bool UsesBlocks { get; private set; }
        public bool UsesContextualNames { get; private set; }

        // Source capabilities are needed even when a body is pruned. Collect
        // them once for scalar, retained and console bundle reconstruction.
        public GiveBinding SuccessfulBinding(Func<GiveAnalysis> lower, bool entryViews = false, bool readsConsoleInput = false) =>
            new([], lower)
            {
                UsesInlineText = UsesInlineText, UsesBlocks = UsesBlocks,
                UsesProjectedCaptures = UsesProjectedCaptures, UsesContextualNames = UsesContextualNames,
                UsesRecordReturns = UsesRecordReturns, UsesRecordState = UsesRecordState,
                UsesCharacters = UsesCharacters,
                UsesBytesOrCharConcat = UsesBytesOrCharConcat, UsesBuildEvaluation = UsesBuildEvaluation,
                HasExtendedBinding = HasExtendedBinding, UsesLineConstants = UsesLineConstants,
                UsesEntryViews = entryViews, ReadsConsoleInput = readsConsoleInput,
                UsesPrimitives = UsesPrimitives, Info = SourceInfo()
            };

        public GiveBinding BindGive(CompilationUnitSyntax root, Func<string, bool>? exposes = null,
            Func<string, bool>? exposedTypes = null)
        {
            exposedArrayType = exposedTypes ?? exposes;
            root = CloseGenerics(root);
            if (errors.Count != 0) return new(Diagnostics());
            CheckFunctions(root, exposes ?? (name => name == "main"));
            if (errors.Count != 0 && root.UsesUpdates) return new(Diagnostics());
            CheckExports(["main"]);
            if (errors.Count != 0) return new(Diagnostics());
            var main = functions["main"];
            if (main.Parameters.Contains(View) || main.Result == View)
                return new([new("GV2005", "A borrowed view cannot cross main. Return Retain(view) for owned bytes.", main.Syntax.Span)]);
            SizeEntry(main);
            if (main.Size is { } size && size.Nodes > MaxSteps - main.Parameters.Length)
                Error("MS5111", main.Syntax.Name.Span, $"Export 'main' exceeds {MaxSteps} nodes including parameters.");
            if (errors.Count != 0)
            {
                var issues = Diagnostics();
                if (OriginalLayout ||
                    issues.Any(d => d.Code is not ("MS5111" or "MS5112" or "MS5113")))
                    return new(issues);
                return SuccessfulBinding(() => RetainedTransform(main, issues));
            }
            return SuccessfulBinding(() => Lower(main));
        }

        // Final projection and boundary checks can exhaust a scalar plan even
        // when the initial expansion estimate fits. Only that capacity limit
        // permits trying the same bound entry as a retained transform.
        private sealed class RecordCapacityException(string message) : Exception(message);

        // Optional source evidence for the precise graph just compiled.
        // Ordinary links and serialized plans do not retain this graph.
        public Action<DataGraph>? CaptureLink { get; init; }

        private GiveAnalysis Lower(Definition main)
        {
            if (main.Parameters.Length > 1)
                return Unsupported(main.Syntax, "The runner accepts at most one input.");
            string? publish = main.ResultProduct;
            string? receive = main.Parameters.Length == 1 ? main.ParameterProduct(0) : null;
            if (receive != null && (records[receive].Kind != DeclarationKind.Record ||
                records[receive].Fields.IsEmpty || IsResult(receive) || IsOption(receive)))
                return Unsupported(main.Syntax, "A record input requires a concrete record of owned scalar fields.");
            if (publish != null && (records[publish].Kind != DeclarationKind.Record || records[publish].Fields.IsEmpty))
                return Unsupported(main.Syntax, "The process boundary requires a built-in or concrete record output.");
            try
            {
                var entry = receive == null ? ExpandEntry(main) : ExpandRecordEntry(main, receive);
                var graph = ProjectEntry(entry, publish, receive);
                if (graph.Nodes.Any(CollectionNode))
                    return LowerCollection(main, graph);
                var steps = new Dictionary<string, DataGraph>(StringComparer.Ordinal);
                var pending = new Queue<DataGraph>();
                pending.Enqueue(graph);
                while (pending.TryDequeue(out var parent))
                    foreach (var node in parent.Nodes)
                    {
                        if (node.Op is not ("Fold" or "FoldBytes") && !Iteration.IsOperation(node.Op)) continue;
                        string name = node.Resource!;
                        if (steps.ContainsKey(name)) continue;
                        var step = loopSteps.GetValueOrDefault(name) ?? functions[name];
                        var child = ProjectFields(ExpandEntry(step), step);
                        steps.Add(name, child);
                        pending.Enqueue(child);
                    }
                // A hidden imported step has a qualified binder name. Scalar
                // plans have one local namespace, so give it a fresh key in
                // both the definition and every reference, including traces.
                Dictionary<string, string>? names = null;
                int next = 0;
                foreach (string key in steps.Keys.Where(k => k.Contains('.')).Order(StringComparer.Ordinal))
                {
                    string label;
                    do label = "FoldStep" + (++next).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    while (steps.ContainsKey(label));
                    (names ??= new(StringComparer.Ordinal)).Add(key, label);
                }
                string Key(string name) => names?.GetValueOrDefault(name) ?? name;
                var scalar = new ScalarPlan(PurePlan(graph, names),
                    [.. steps.Select(pair => new NamedPlan(Key(pair.Key), PurePlan(pair.Value, names)))]);
                steps.Add("main", graph);
                CaptureLink?.Invoke(graph);
                return new(null, []) { Scalar = scalar, Locations = steps.ToImmutableDictionary(
                    pair => Key(pair.Key), pair => pair.Value.Nodes.Select(n => n.Span).ToImmutableArray()) };
            }
            catch (RecordCapacityException e)
            {
                var failure = Unsupported(main.Syntax, e.Message);
                if (OriginalLayout) return failure;
                return RetainedTransform(main, failure.Diagnostics);
            }
            catch (Exception e) when (e is InvalidDataException or ArithmeticException)
            {
                return Unsupported(main.Syntax, e.Message);
            }
        }

        // An incoming layout proves field types only. Re-establish the concrete
        // record's inherited invariants before granting the body its usual facts.
        // Even an identity return, unused argument or recovery owes this gate.
        private DataGraph ExpandRecordEntry(Definition main, string receive)
        {
            var span = main.Syntax.Parameters[0].Span;
            var nodes = ImmutableArray.CreateBuilder<DataNode>();
            nodes.Add(new(1, "Parameter", Record, [], span) { Literal = 0 });
            ImmutableArray<int> gate = [];
            // The host validates and owns the entire incoming snapshot.
            // Only project children needed to run a source validator here.
            var checkedTypes = new Dictionary<string, bool>(StringComparer.Ordinal);
            bool NeedsChecks(string type)
            {
                if (checkedTypes.TryGetValue(type, out bool needed)) return needed;
                return checkedTypes[type] = !validators[type].IsEmpty ||
                    boundFields[type].Any(f => f.Product is { } child && NeedsChecks(child));
            }
            if (OriginalLayout || NeedsChecks(receive)) Check(receive, 1);
            if (gate.IsEmpty) return ExpandEntry(main);

            // Every nested value is an untrusted input too. Validate children
            // before the enclosing contract, even when main ignores its input.
            void Check(string type, int source)
            {
                var fields = boundFields[type];
                var checks = validators[type];
                if (checks.IsEmpty && !Nested(type)) return;
                var ids = new int[fields.Length];
                for (int i = 0; i < fields.Length; i++)
                {
                    var field = fields[i];
                    bool descend = field.Product != null && (OriginalLayout || NeedsChecks(field.Product));
                    if (!descend && !checks.Any(c => c.Parameters.Length > i)) continue;
                    if (nodes.Count == MaxSteps)
                        throw new RecordCapacityException("Record input projections exceed 256 slots.");
                    nodes.Add(new(nodes.Count + 1, "Field", field.Kind!.Value, [source], span)
                        { Literal = field.Offset, Resource = field.Product });
                    ids[i] = nodes.Count;
                    if (descend) Check(field.Product!, ids[i]);
                }
                foreach (var check in checks)
                {
                    if (nodes.Count + check.Size!.Value.Nodes + (check.Result == Bool ? 2 : 1) > MaxSteps)
                        throw new RecordCapacityException("Record input checks exceed 256 slots.");
                    int test = Expand(check, ids[..check.Parameters.Length], nodes, gate, [], [span]);
                    if (check.Result == Bool)
                    {
                        nodes.Add(new(nodes.Count + 1, "Flag", Int, [test], span) { After = gate });
                        test = nodes.Count;
                    }
                    nodes.Add(new(nodes.Count + 1, "Require", Int, [test, test], span) { After = gate });
                    gate = [nodes.Count];
                }
            }
            if (nodes.Count + main.Size!.Value.Nodes + 1 > MaxSteps)
                throw new RecordCapacityException("Record input and body exceed 256 slots.");
            int result = Expand(main, [1], nodes, gate, [], []);
            nodes.Add(new(nodes.Count + 1, "Copy", main.Result!.Value, [result], span) { After = gate });
            return new(nodes.ToImmutable(), nodes.Count);
        }

        private static GiveAnalysis Unsupported(SyntaxNode at, string message) =>
            new(null, [new("GV3000", message, at.Span)]);

        private static bool CollectionNode(DataNode n) =>
            n.Kind is Ints or Longs or Slices or Indexed or Counts ||
            n.Op is "Sum" or "Histogram" or "Indexed";

        private static Plan PurePlan(DataGraph graph, Dictionary<string, string>? stepNames = null) =>
            Plan.Create([.. graph.Nodes.Select(n =>
            new Activity(n.Id, n.Op switch
            {
                "Parameter" => Form.Argument, "Const" or "Text" or "Bytes" or "Lines" => Form.Constant,
                "Select" => Form.Select, _ => Form.Apply
            }, n.Op is "Fold" or "FoldBytes" || Iteration.IsOperation(n.Op) ? n.Op + "." + (stepNames?.GetValueOrDefault(n.Resource!) ?? n.Resource) : n.Op,
                n.Op is "IterationResult" or "BlockResult" ?
                    "iteration." + (n.Kind == Record ? graph.Nodes[n.Inputs[1] - 1].Resource! : Name(n.Kind)) :
                n.Kind != Record ? Name(n.Kind) : n.Op is "Fold" or "FoldBytes" || Iteration.IsOperation(n.Op)
                    ? graph.Nodes[n.Inputs[1] - 1].Resource! : n.Resource!, n.Inputs, n.Guards, n.After, Literal: n.Literal)
                    { Text = n.Text, Bytes = n.Bytes })], graph.Result);
    }
}
