// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;
using Monad.MapExecution;
using System.Text;
using System.Text.Json;

namespace Monad.Compiler;

/// <summary>Check all mixed data functions before expanding program or library entry points.</summary>
public static partial class DataCompiler
{
    private const int MaxSteps = Plan.MaxActivities, MaxBindings = 1024, MaxDepth = 128;

    /// <summary>Decode a Give string token without normalizing its Unicode scalars.
    /// Incomplete or invalid tokens in an editor buffer have no value.</summary>
    public static string? DecodeTextLiteral(SyntaxToken token)
    {
        if (token.IsMissing) return null;
        if (token.Kind == TokenKind.TemplateText) return token.Fragment?.Value;
        if (token.Kind != TokenKind.QuotedText) return null;
        try { return JsonSerializer.Deserialize<string>(token.Text); }
        catch (Exception e) when (e is JsonException or ArgumentException) { return null; }
    }

    /// <summary>Bind a data program whose text main receives its source via implicit slot zero.</summary>
    public static DataAnalysis Analyze(SyntaxTree tree)
    {
        var diagnostics = CheckSource(tree);
        if (!diagnostics.IsEmpty) return new(null, diagnostics);
        return new Analysis(library: false, clrImports: []).Run(tree.Root);
    }

    private static ImmutableArray<Diagnostic> CheckSource(SyntaxTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        if (!tree.Diagnostics.IsEmpty) return tree.Diagnostics;
        if (tree.Unit != null)
            return [new("GV4012", "A scoped source needs the Give v3 binder.", tree.Tokens[0].Span)];
        return CheckEncoding(tree.SourceText);
    }

    private static ImmutableArray<Diagnostic> CheckEncoding(SourceText source)
    {
        // The lexer permits arbitrary trivia. Even a comment must survive a
        // strict UTF-8 round trip when the source is packaged with the plan.
        var text = source.Text;
        for (int i = 0; i < text.Length; i++)
        {
            if (!char.IsSurrogate(text[i])) continue;
            if (!char.IsSurrogatePair(text, i))
                return [new("MS5114", "Unpaired surrogate in source.", new(i, 1))];
            i++;
        }
        return [];
    }

    private delegate Value EmitValue(string op, TextKind? kind, int[] inputs, TextSpan span, Context scope,
        Definition? target = null, int? literal = null, string? resource = null, string? text = null);
    private readonly record struct Value(int Slot, TextKind? Kind, string? Product = null,
        Int128? Constant = null, Int128? Upper = null)
    {
        // The domain is available only on an integer literal or a choice
        // whose every arm is such a literal. A local has its inferred type.
        public Value Bound => this with { Constant = null, Upper = null };
    }
    // The interval [Start, End) identifies the preceding sibling's instructions.
    // Guard uses signed (local slot + 1) since parameter zero may be an int.
    private readonly record struct Context(int Start = 0, int End = 0, ImmutableArray<int> Guards = default, bool Required = false)
    {
        public Context Under(int guard) => this with { Guards = Guards.IsDefault ? [guard] : Guards.Add(guard) };
    }
    private sealed record Instruction(string Op, TextKind? Kind, int[] Inputs, TextSpan Span, Context Context,
        Definition? Target, int? Literal, string? Resource, int PrivateUntil = 0, string? Text = null, ByteConstant? Bytes = null)
    {
        // Loop bodies are private definitions. Their calls carry completion
        // dependencies like ordinary calls but are never expanded inline.
        public Definition? IterationBody { get; init; }
        // A named fold dispatches only after a valid source and a successful
        // seed. It is neither a direct call nor an inlined step.
        public Definition? FoldStep { get; init; }
        public Definition? Callee => Target ?? IterationBody;
    }

    private sealed class Definition(FunctionSyntax syntax, TextKind? result, TextKind?[] parameters)
    {
        public FunctionSyntax Syntax { get; private set; } = syntax;
        public LoopSyntax? Loop { get; init; }
        public BlockStep? Step { get; init; }
        public bool IsStep => Loop != null || Step != null;
        public bool IsLambda { get; init; }
        public Definition? LexicalOwner { get; init; }
        // A lifted body has its own call frame, but its type arguments and
        // span-indexed annotations belong to the original specialization.
        public FunctionSyntax LexicalSyntax => (LexicalOwner ?? this).Syntax;
        public TextSpan? LocalExpansionLimit { get; set; }
        public TextKind? Result { get; private set; } = result;
        public string? ResultProduct { get; private set; } = result == TextKind.Record ? syntax.ReturnType?.Text : null;
        private readonly string?[]? parameterProducts = parameters.Contains(TextKind.Record)
            ? parameters.Select((kind, i) => kind == TextKind.Record ? syntax.ParameterTypes[i].Text : null).ToArray()
            : null;
        public string? ParameterProduct(int index) => parameterProducts?[index];
        public void InferResult(Value value)
        {
            Output = value.Slot;
            Result = value.Kind;
            ResultProduct = value.Kind == TextKind.Record ? value.Product : null;
            if (Result == null) return;
            string type = value.Product ?? Result.Value.ToString().ToLowerInvariant();
            Syntax = Syntax with { ReturnType = Syntax.Name with { Text = type } };
        }
        public void NameGeneratedBody(string key)
        {
            if (!IsStep && !IsLambda) throw new InvalidOperationException("Cannot rename a source declaration.");
            Syntax = Syntax with { Name = Syntax.Name with { Text = key } };
        }
        public void SetStepType(string type)
        {
            if (Result == TextKind.Record) ResultProduct = parameterProducts![0] = type;
            var token = Syntax.Name with { Text = type };
            Syntax = Syntax with { ReturnType = token, ParameterTypes = Syntax.ParameterTypes.SetItem(0, token) };
        }
        public TextKind?[] Parameters => parameters;
        public List<Instruction> Steps { get; } = [];
        public int Bindings { get; set; } = parameters.Length + 1;
        public int Output { get; set; }
        public TextSpan? Barrier { get; set; } = syntax.SerialKeyword?.Span;
        public TextSpan? TailCall { get; set; }
        public bool Visited { get; set; }
        public bool Active { get; set; }
        public Cost? Size { get; set; }
        public bool SerialCallResults { get; set; }
    }

    private sealed partial class Analysis(bool library, ImmutableArray<ClrImport> clrImports, bool unified = false,
        GiveTextMode textMode = GiveTextMode.Inline, bool replay = false)
    {
        // Only this compilation can see the supplied callbacks. Reuse the
        // normal operation signature checks without changing DataCatalog.
        private readonly Dictionary<string, TextOp>? importedOps = clrImports.IsEmpty ? null :
            clrImports.ToDictionary(i => i.Name,
                i => new TextOp(i.Name, i.Input, i.Output, Right: i.SecondInput), StringComparer.Ordinal);
        private readonly Dictionary<string, Definition> functions = new(StringComparer.Ordinal);
        private readonly List<Diagnostic> errors = [];
        private readonly HashSet<string> statics = new(StringComparer.Ordinal);
        private readonly HashSet<string> statementCalls = new(StringComparer.Ordinal);

        private void Error(string code, TextSpan span, string message) => errors.Add(new(code, message, span));

        private ImmutableArray<Diagnostic> Diagnostics() => [.. errors.OrderBy(e => e.Span.Start)];

        public DataAnalysis Run(CompilationUnitSyntax root)
        {
            CheckFunctions(root);
            if (errors.Count > 0) return new(null, Diagnostics());

            return new(ExpandEntry(functions["main"]), []);
        }

        // A program's sole parameter maps to slot zero. Library exports instead
        // own one node per parameter. Inlined calls always reuse caller slots.
        private DataGraph ExpandEntry(Definition function)
        {
            int prefix = library ? function.Parameters.Length : 0;
            var slots = new int[function.Parameters.Length];
            var nodes = ImmutableArray.CreateBuilder<DataNode>(prefix + function.Size!.Value.Nodes);
            for (int i = 0; i < prefix; i++)
            {
                slots[i] = i + 1;
                nodes.Add(new(slots[i], "Parameter", function.Parameters[i]!.Value, [],
                    function.Syntax.Parameters[i].Span) { Literal = i });
            }
            int output = Expand(function, slots, nodes, [], [], []);
            return new(nodes.MoveToImmutable(), output);
        }

        private void CheckFunctions(CompilationUnitSyntax root, Func<string, bool>? exposes = null)
        {
            if (unified && OriginalLayout && root.UsesExtendedCollections)
            {
                Error("GV2126", root.Span, "Guarded generic foreach, integer index arithmetic, fixed int or bool storage and private unary fields require current Give.");
                return;
            }
            if (unified && OriginalLayout && root.UsesTrailingCommaOrGenericForeach)
            {
                Error("GV2123", root.Span, "Trailing commas and generic foreach require current Give.");
                return;
            }
            if (unified && OriginalLayout && root.UsesExtendedStatements)
            {
                Error("GV2121", root.Span, "Compound updates, unbraced returns, generic guard clauses, char loop headers, explicit loop starts and cursor loops require current Give.");
                return;
            }
            if (unified && OriginalLayout && root.UsesTypedLocals)
            {
                Error("GV2120", root.Span, "Typed locals require current Give. Remove --legacy-text or --rebuild-original.");
                return;
            }
            root = UpdateBodies(root);
            if (errors.Count == 0) CheckPreparedFunctions(root, exposes);
        }

        private void CheckPreparedFunctions(CompilationUnitSyntax root, Func<string, bool>? exposes)
        {
            if (!arraysPrepared && root.UsesArrays)
            {
                Error("GV2087", root.Span, "Owned arrays require current Give source.");
                return;
            }
            if (root.UsesClosedGenerics)
            {
                Error("GV2085", new(0, 0),
                    "Generic helpers need a current Give application or package.");
                return;
            }
            if (!unified && root.GiveContractDiagnostic() is { } issue)
                errors.Add(issue);
            if (unified) DeclareResults();
            foreach (var type in root.Types)
            {
                if (unified && type.Kind == DeclarationKind.Static)
                {
                    string name = type.Name.Text;
                    if (name == "Self" || IsOperation(name) || functions.ContainsKey(name) || !statics.Add(name))
                        Error("GV2004", type.Name.Span, $"Conflicting static class '{name}'.");
                }
                else if (unified) DeclareRecord(type);
                else Error("MS5100", type.Name.Span, "Type declarations are not supported in the data profile.");
            }

            if (unified)
            {
                DeclareRecordResults(root);
                CheckInterfaces();
            }
            var definitions = new List<Definition>();
            // Members use a qualified binder key outside the source identifier
            // alphabet. Different records can own the same operation name.
            var memberBodies = root.Types.SelectMany(type => type.Members.Select(member =>
                member with { Name = member.Name with { Text = type.Name.Text + "." + member.Name.Text } }));
            foreach (var fn in unified ? root.Functions.Concat(memberBodies) : root.Functions)
            {
                if (library)
                {
                    // A private Give helper has no library ABI. Its expanded or
                    // retained body still has to fit the selected representation.
                    bool privateHelper = unified && !OriginalLayout && fn.DeclaringType == null &&
                        fn.Parameters.Length > MaxParameters && fn.Name.Text != "main" &&
                        exposes?.Invoke(fn.Name.Text) == false;
                    CheckLibraryParameters(fn, privateHelper);
                }
                if (fn.ReturnType == null)
                {
                    Error("MS5100", fn.Name.Span, "Data functions require typed signatures.");
                    continue;
                }

                string name = fn.Name.Text;
                if (name is "text" or "bytes" or "lines" or "int" or "add" or "check" or "opaque"
                    or "fail" or "read" or "write" or "value" || IsOperation(name))
                    Error("MS5103", fn.Name.Span, $"Reserved function name '{name}'.");

                if (fn.ConstantKeyword != null && (name == "main" || fn.ReturnType.Text is not ("bool" or "int" or "long") &&
                    !(unified && textMode == GiveTextMode.Inline && (fn.ReturnType.Text is "text" or "bytes" ||
                        !OriginalLayout && (fn.ReturnType.Text == "lines" ||
                            records.TryGetValue(fn.ReturnType.Text, out var resultType) && resultType.Kind == DeclarationKind.Record) ||
                        GiveTypeNames.Extended(fn.ReturnType.Text) && !records.ContainsKey(fn.ReturnType.Text)))))
                    Error("GV2015", fn.Name.Span, textMode == GiveTextMode.LegacyExpansion
                        ? "Legacy text expansion supports only bool, int and long constants distinct from main."
                        : "A constant must be a named numeric, bit, char, bool, string, bytes, lines or owned record value distinct from main.");
                var definition = new Definition(fn, TypeOf(fn.ReturnType), fn.ParameterTypes.Select(TypeOf).ToArray());
                definitions.Add(definition);
                if (!functions.TryAdd(name, definition))
                {
                    if (fn.OperatorToken is { } op)
                        Error("GV2052", op.Span, $"Conflicting operator '{op.Text}'. Use one declaration per symbol in each record.");
                    else Error("MS5103", fn.Name.Span, $"Duplicate function '{name}'.");
                }
            }

            if (!library && (!functions.TryGetValue("main", out var main) || main.Result != TextKind.Text ||
                main.Parameters is not [TextKind.Text]))
                Error("MS5102", main?.Syntax.Name.Span ?? new(0, 0),
                    "Expected text main with one text parameter.");

            if (unified)
            {
                foreach (var definition in definitions) CheckUpdateType(definition);
                CheckRequirements();
                CheckOperations(definitions);
                if (collections != null && errors.Count == 0) CheckCollectionSignatures();
                if (collections != null && errors.Count != 0) return;
            }
            foreach (var definition in definitions)
                if (tables == null || !BindTable(definition)) Bind(definition);
            // Binding a newly closed helper may settle another call.
            for (int next = 0; next < inferredDefinitions.Count; ++next)
            {
                var requested = inferredDefinitions[next];
                definitions.Add(requested);
                Bind(requested);
            }
            if (collectingWrites != null) return;
            definitions.AddRange(loopSteps.Values);
            definitions.AddRange(lambdaBodies);
            if (recordFileStarts != null) CheckRecordCalls(definitions);
            CheckExpansion(definitions);
            CheckLoopBodies();
            if (OriginalLayout && UsesBytesOrCharConcat)
                Error("GV2079", root.Span, "Byte constants and string concatenation with char require current lowering. Remove --legacy-text or --rebuild-original.");
            if (OriginalLayout && UsesCharacters)
                Error("GV2077", root.Span, "Text equality and character loops require current lowering. Remove --legacy-text or --rebuild-original.");
            if (OriginalLayout && UsesRecordState)
                Error("GV2092", root.Span, "Record loop state requires current lowering. Remove --legacy-text or --rebuild-original.");
            if (OriginalLayout && UsesRecordReturns)
                Error("GV2044", root.Span, "Loop record returns require current lowering. Remove --legacy-text or --rebuild-original.");
            if (OriginalLayout && UsesPrimitives)
                Error("GV2076", root.Span, "Primitive additions require current lowering. Remove --legacy-text or --rebuild-original.");
            if (OriginalLayout && UsesProjectedCaptures)
                Error("GV2054", root.Span, "Loop field captures require current lowering. Remove --legacy-text or --rebuild-original.");
            else if (replay && lambdaBodies.Count != 0)
                Error("GV2046", lambdaBodies[0].Syntax.Name.Span,
                    "Local functions require current lowering. Remove --rebuild-original.");
            else if (UsesBlocks && replay)
                Error("GV2045", root.Span, "Compositional blocks require current lowering. Remove --rebuild-original.");
            if (unified)
            {
                CheckValidatorBarriers();
                if (errors.Count == 0) PrepareGive();
            }
        }

        private TextKind? TypeOf(SyntaxToken token)
        {
            if (unified)
            {
                if (records.ContainsKey(token.Text))
                {
                    UsesPrimitives |= primitiveProducts.Contains(token.Text);
                    return TextKind.Record;
                }
                if (GiveTypes.TryGetValue(GiveTypeNames.Spelling(token.Text), out var kind))
                {
                    UsesPrimitives |= Extended(kind);
                    return kind;
                }
                Error("GV2003", token.Span, $"Unknown Give type '{token.Text}'.");
                return null;
            }
            switch (token.Text)
            {
                case "int": return TextKind.Int;
                case "text": return TextKind.Text;
                case "bytes": return TextKind.Bytes;
                case "lines": return TextKind.Lines;
                default:
                    Error("MS5101", token.Span, $"Unknown type '{token.Text}'. Expected int, text, bytes or lines.");
                    return null;
            }
        }

        private bool IsOperation(string name) =>
            unified && (statics.Contains(name) || GiveTypes.ContainsKey(name) && !Integral.Extended(name) || Builtins.ContainsKey(name) ||
                records.ContainsKey(name) || name is "true" or "false" or "Attempt" or "Optional" or "Resolve" or "RotateLeft" or "RotateRight" or "Http" or "Numbers" or "Fold" or "FoldBytes" or "Require" or "Recover") ||
            name == "ReadText" || DataCatalog.Find(name) != null || importedOps?.ContainsKey(name) == true;
        private static string Name(TextKind kind) => kind.ToString().ToLowerInvariant();

        private string DescribeType(TextKind kind, string? product) =>
            kind == TextKind.Record && product != null && recordSpelling.TryGetValue(product, out var spelling)
                ? spelling : Name(kind);

        private void Bind(Definition function, Dictionary<string, BoundLambda>? inherited = null,
            LambdaSyntax? lambda = null, HashSet<string>? enclosing = null, ArrayLayout? iterationArray = null)
        {
            var fn = function.Syntax;
            var localFunctions = inherited ?? new Dictionary<string, BoundLambda>(StringComparer.Ordinal);
            var declared = new HashSet<string>(StringComparer.Ordinal);
            // The historical archive checker rejected even disjoint branch
            // names. Track this difference without changing lexical lookup.
            var originalNames = new HashSet<string>(StringComparer.Ordinal);
            var locals = new Dictionary<string, Value>(StringComparer.Ordinal);
            for (int i = 0; i < fn.Parameters.Length; i++)
                Declare(fn.Parameters[i], new(i, function.Parameters[i], function.ParameterProduct(i)));

            // Hiding rules apply even when an outer binding is not read and
            // therefore has no capture slot in this body.
            if (enclosing != null) declared.UnionWith(enclosing);

            // A function condition sees its parameters. Only ensures also
            // sees the result. Neither clause can reach into body locals.
            // A fact belongs to one guard and one immutable input slot.
            var facts = new Dictionary<int, (int Slot, string Contract)>();
            bool checkingContract = false;
            var instance = instances.GetValueOrDefault(function);
            string? view = instance?.Method.Entry.Syntax.ParameterTypes[0].Text;
            if (instance != null)
            {
                // Validate every Self operand through the public contract. The
                // provider alone gets the concrete slots (including private fields).
                for (int i = 0; i < fn.Parameters.Length; i++)
                {
                    if (i != 0 && instance.Method.Syntax.Signature.ParameterTypes[i].Text != "Self") continue;
                    var token = fn.Parameters[i];
                    if (!locals.TryGetValue(token.Text, out var value)) continue;
                    var projection = Project(value, view!, token.Span, default);
                    locals[token.Text] = projection;
                }
            }
            var parameters = fn.Ensures == null ? null : new Dictionary<string, Value>(locals, StringComparer.Ordinal);
            // A demanded operation observes its declared receiver, including
            // its requirements, even when the operation returns a constant.
            Context receiver = default;
            if (arithmeticBodies.Contains(function)) receiver = OperandGate(function, Emit);
            else if (operations.Contains(fn.Name.Text) && fn.Parameters.Length != 0)
            {
                Emit("Copy", TextKind.Record, [0], fn.Parameters[0].Span, default);
                receiver = new(0, function.Steps.Count);
            }
            var entry = Clause(fn.Requires, receiver);
            if (lambda?.Expression is { } expressionBody)
            {
                var value = Expression(expressionBody, default);
                if (value.Kind == TextKind.View)
                    Error("GV2038", lambda.Body.Span, "A local function cannot return a borrowed view. Return Retain(view) for owned bytes.");
                function.InferResult(value);
                return;
            }
            if (iterationArray != null)
            {
                // The first ports are state, index and the original receiver.
                // Only the typed element is visible through the read-only name.
                var item = fn.Parameters[1];
                locals[item.Text] = ArrayRead(new(2, TextKind.Record, iterationArray.Name),
                    iterationArray, 1, item.Span, default, Emit, function, indexed: false);
            }
            if (function.Loop is { } loop)
            {
                function.Output = StepResult(loop);
                return;
            }
            if (function.Step is { } step)
            {
                var blocks = new Blocks(this, function, locals, declared, localFunctions, Expression, Predicate,
                    Body, Return, ConvertTo, Project, Emit);
                function.Output = blocks.Step(step);
                return;
            }
            bool structured = unified && fn.Body is [BlockSyntax];
            UsesBlocks |= structured;
            var context = structured ? entry : Body(fn.Body, fn.SerialKeyword != null, entry);
            if (structured)
            {
                var blocks = new Blocks(this, function, locals, declared, localFunctions, Expression, Predicate,
                    Body, Return, ConvertTo, Project, Emit);
                function.Output = blocks.Function((BlockSyntax)fn.Body[0], entry);
            }
            else if (instance != null)
            {
                var provider = instance.Provider;
                function.Output = Emit(provider.Syntax.Name.Text, provider.Result,
                    Enumerable.Range(0, fn.Parameters.Length).ToArray(), fn.Name.Span, context, provider).Slot;
            }
            else if (dispatch.TryGetValue(fn.Name.Text, out var method) && method.Entry == function)
                function.Output = Implementation(method, context);
            else if (fn.ConditionalReturn is { } choice)
                function.Output = Choice(choice, context).Slot;
            else function.Output = Return(fn.ScalarReturn, fn.ReturnExpression, context).Slot;

            // Only lower a self-call after ordinary binding has selected this
            // exact declaration and checked all arguments. The preliminary
            // instructions have never been expanded, evaluated or published.
            if (unified && !OriginalLayout && textMode == GiveTextMode.Inline && errors.Count == 0 &&
                function.Result is not (null or TextKind.Record or TextKind.View) &&
                function.Parameters.All(k => k is not (null or TextKind.Record or TextKind.View)) &&
                function.Steps.Any(s => s.Target == function) && Tail.Recognize(fn) is { } tail &&
                function.Steps.Count(s => s.Target == function) == 1 &&
                function.Steps.Any(s => s.Target == function && s.Span == tail.Call.Span))
            {
                UsesBlocks = true;
                function.Steps.Clear();
                facts.Clear();
                function.TailCall = tail.Call.Name.Span;
                var blocks = new Blocks(this, function, locals, declared, localFunctions, Expression, Predicate,
                    Body, Return, ConvertTo, Project, Emit);
                function.Output = blocks.TailLoop(tail);
            }

            if (receiver.End != 0 || fn.Requires != null || fn.Ensures != null)
            {
                // A constant body or a parameter forwarded by an identity
                // helper still owes the entry check when its result is used.
                var gate = entry;
                bool relativeResult = instance?.Method.Syntax.Signature.ReturnType!.Text == "Self";
                if (fn.Ensures != null || relativeResult)
                {
                    int copy = function.Steps.Count;
                    var value = Emit("Copy", function.Result, [function.Output], fn.Name.Span, entry)
                        with { Product = function.ResultProduct };
                    var visible = relativeResult ? Project(value, view!, fn.Name.Span, entry) : value;
                    if (fn.Ensures != null)
                    {
                        locals = parameters!;
                        if (!locals.TryAdd("result", visible))
                            Error("GV2011", fn.Name.Span, "The postcondition reserves 'result'.");
                    }
                    gate = Clause(fn.Ensures, new(copy, function.Steps.Count));
                    function.Output = value.Slot;
                }
                function.Output = Emit("Copy", function.Result, [function.Output], fn.Name.Span, gate).Slot;
            }

            int Implementation(Dispatch method, Context scope)
            {
                // Separately compiled interfaces may be open until link. No
                // unbound operation is executable or crosses a plan boundary.
                if (method.Relative || method.Alternatives.Count == 0)
                    return Emit("Unbound", function.Result, [], fn.Name.Span, scope).Slot;
                var owner = records[fn.ParameterTypes[0].Text];
                int key = owner.Fields.Length + Methods(owner).IndexOf(method);
                var tag = Emit("Field", TextKind.Int, [0], fn.Name.Span, scope, literal: key);
                int[] args = Enumerable.Range(0, fn.Parameters.Length).ToArray();
                return Choose(0, method.Alternatives.Count, scope);

                int Choose(int first, int end, Context at)
                {
                    if (end - first == 1)
                    {
                        var callee = method.Alternatives[first];
                        return Emit(callee.Syntax.Name.Text, callee.Result, args, fn.Name.Span, at, callee).Slot;
                    }
                    // Preserve the original guard and slot order for existing plans.
                    // Wider dispatch splits the selector range to bound guard depth.
                    int split = first + (method.Alternatives.Count <= OriginalDispatchWidth ? 1 : (end - first) / 2);
                    int limit = Emit("Const", TextKind.Int, [], fn.Name.Span, at, literal: split).Slot;
                    int test = Emit("Less", TextKind.Int, [tag.Slot, limit], fn.Name.Span, at).Slot;
                    int yes = Choose(first, split, at.Under(test + 1));
                    int no = Choose(split, end, at.Under(-test - 1));
                    return Emit("Select", function.Result, [test, yes, no], fn.Name.Span, at).Slot;
                }
            }

            Context Clause(ConditionSyntax? condition, Context scope)
            {
                if (condition == null) return scope;
                checkingContract = true;
                var test = Predicate(condition, ref scope);
                checkingContract = false;
                return Gate(test, condition.Span, scope);
            }

            Context Gate(Value test, TextSpan span, Context scope)
            {
                int gate = function.Steps.Count;
                Emit("Require", TextKind.Int, [test.Slot, test.Slot], span, scope);
                return scope with { Start = gate, End = gate + 1 };
            }

            Value Predicate(ConditionSyntax condition, ref Context scope)
            {
                var (test, next) = BindPredicate(condition, scope).Run();
                scope = next;
                return test;
            }

            async Traversal<(Value Test, Context Next)> BindPredicate(ConditionSyntax condition, Context scope)
            {
                int start = function.Steps.Count;
                var predicate = await BindExpression(condition.AsExpression(), scope, predicateRoot: !condition.LogicalOperand);
                if (condition.LogicalOperand) CheckBoolean(predicate, condition.Span);
                if (condition.TestType is { } type)
                    predicate = Matches(predicate, type, scope);
                predicate = Flag(predicate, condition.Span, scope, allowLong: unified);
                RequireNumber(predicate, condition.Span);
                // A forwarding helper may publish early. Serial predicates owe full success.
                if (scope.Required && condition.Computed && start != function.Steps.Count)
                    scope = scope with { Start = start, End = function.Steps.Count };
                return (predicate, scope);
            }

            Value Choice(ConditionalReturnSyntax branch, Context scope)
            {
                var predicate = Predicate(branch.Condition, ref scope);
                var yes = Arm(branch.Then, scope.Under(predicate.Slot + 1));
                var no = Arm(branch.Else, scope.Under(-(predicate.Slot + 1)));
                return Emit("Select", function.Result, [predicate.Slot, yes.Slot, no.Slot], branch.Span, scope);
            }

            Value Arm(ReturnArmSyntax arm, Context scope)
            {
                var outer = locals;
                var outerNames = declared;
                var outerFunctions = localFunctions;
                localFunctions = new(outerFunctions, StringComparer.Ordinal);
                if (unified) declared = new(outerNames, StringComparer.Ordinal);
                locals = new(outer, StringComparer.Ordinal);
                var armContext = Body(arm.Body, false, scope);
                var result = arm.ConditionalReturn is { } nested ? Choice(nested, armContext)
                    : Return(arm.Reference, arm.Expression, armContext);
                locals = outer;
                declared = outerNames;
                localFunctions = outerFunctions;
                return result;
            }

            Value Return(ReferenceSyntax? reference, ExpressionSyntax? expression, Context scope)
            {
                var output = reference != null ? Resolve(reference, scope) : Expression(expression!, scope);
                var destination = function.Step?.Destination ?? function;
                if (destination.IsLambda)
                {
                    if (output.Kind == TextKind.View)
                        Error("GV2038", reference?.Span ?? expression!.Span,
                            "A local function cannot return a borrowed view. Return Retain(view) for owned bytes.");
                    return output;
                }
                output = ConvertTo(output, destination.Result, reference?.Span ?? expression!.Span, scope);
                if (destination.Result == TextKind.Record)
                    output = Project(output, destination.ResultProduct!, reference?.Span ?? expression!.Span, scope);
                if (output.Kind is { } actual && destination.Result is { } expected && actual != expected)
                    Error("MS5109", reference?.Span ?? expression!.Span,
                        $"Expected {DescribeType(expected, destination.Syntax.ReturnType?.Text)} return value, got {DescribeType(actual, output.Product)}." + RetainHint(expected, actual));
                return output;
            }

            int StepResult(LoopSyntax loop)
            {
                // Exits guard the entire suffix, including its ordered roots.
                // Select the stop bit and next value separately so a continue
                // or break cannot accidentally demand the skipped update.
                Context scope = default;
                var exits = new Stack<(LoopExitSyntax Exit, Context Outer, int Test, int Stop)>();
                foreach (var statement in loop.Body)
                {
                    if (statement is LoopExitSyntax exit)
                    {
                        var test = Predicate(exit.Condition, ref scope);
                        var stop = Boolean(exit.Name.Text == "break", exit.Span, scope.Under(test.Slot + 1));
                        exits.Push((exit, scope, test.Slot, stop.Slot));
                        scope = scope.Under(-test.Slot - 1);
                    }
                    else Body([statement], false, scope);
                }
                int signal = Boolean(false, loop.Update.Span, scope).Slot;
                int next = Return(null, loop.Update, scope).Slot;
                while (exits.TryPop(out var alternative))
                {
                    var (exit, outer, test, stop) = alternative;
                    signal = Emit("Select", TextKind.Bool, [test, stop, signal], exit.Span, outer).Slot;
                    next = Emit("Select", function.Result, [test, 0, next], exit.Span, outer).Slot;
                }
                return Emit("IterationResult", function.Result, [signal, next], loop.Span, default).Slot;
            }

            Context Body(ImmutableArray<StatementSyntax> body, bool serial, Context scope)
            {
                if (serial) scope = scope with { Required = true };
                foreach (var statement in body)
                {
                    int start = function.Steps.Count;
                    if (unified && statement is LoopSyntax repeat)
                    {
                        if (locals.TryGetValue(repeat.Target.Text, out var seed) && RecordState(seed))
                            new Blocks(this, function, locals, declared, localFunctions, Expression, Predicate,
                                Body, Return, ConvertTo, Project, Emit).RecordLoop(repeat, scope);
                        else BindLoop(repeat, function, locals, declared, localFunctions, scope, Expression, Emit);
                    }
                    else if (unified && statement is LetSyntax { Expression: LambdaSyntax expression } binding)
                    {
                        if (binding.DeclaredType is { } annotation)
                            Error("GV2120", annotation.Span, "Give infers the type of a local function. Use 'var' for its binding.");
                        if (CheckName(binding.Name) && !localFunctions.ContainsKey(binding.Name.Text))
                            BindLambda(binding.Name, expression, function, locals, declared, localFunctions);
                    }
                    else if (statement is CallStatementSyntax action)
                    {
                        if (action.Expression is InvocationSyntax call)
                            BindCall(call, scope, statement: true).Run();
                        else Error("GV2021", action.Span, "Expected an ordered operation call.");
                    }
                    else if (statement is LetSyntax let)
                    {
                        function.Bindings++;
                        var value = Expression(let.Expression, scope);
                        if (unified && let.DeclaredType is { } type)
                            value = InitializeLocal(let, type, value, function.LexicalSyntax, scope, Emit, Project);
                        // A serial alias must wait for the value it forwards. Adding
                        // a gate to the original producer could introduce a cycle.
                        if (scope.Required && start == function.Steps.Count)
                            value = Emit("Copy", value.Kind, [value.Slot], let.Expression.Span, scope) with { Product = value.Product };
                        Declare(let.Name, value.Bound);
                        if (value.Kind is { } kind) NoteLocal(let.Name, kind, value.Product);
                    }
                    else if (statement is RegionSyntax region)
                    {
                        bool nestedSerial = region.Keyword.Kind == TokenKind.Serial;
                        if (nestedSerial) function.Barrier ??= region.Keyword.Span;
                        CheckName(region.Name);
                        Body(region.Body, nestedSerial, scope);
                    }
                    else Error("MS5100", statement.Name.Span, "Use a terminal if with a return in each arm.");

                    if (serial && start != function.Steps.Count)
                        scope = scope with { Start = start, End = function.Steps.Count };
                }
                return scope;
            }

            bool Foreign(string name) => fn.PackageOrigin is GiveModule.LinkOrigin origin && origin.Foreign(name);

            bool CheckName(SyntaxToken token)
            {
                string name = token.Text;
                // A parameter or local cannot introduce a type or a global operation.
                // Read primitive spellings as types only in type positions. Old
                // bundle rebuilds retain the original binding rules.
                bool contextual = unified && !OriginalLayout &&
                    name is "text" or "bytes" or "lines" or "view" or "int" or "long" or "bool";
                UsesContextualNames |= contextual;
                if (localFunctions.ContainsKey(name) || !Foreign(name) &&
                    (functions.ContainsKey(name) || genericNames.Contains(name) || recordTemplates.ContainsKey(name) ||
                     !contextual && !primitiveProducts.Contains(name) && !ImportedResult(name) && (name == "int" || IsOperation(name))))
                    Error("MS5104", token.Span, $"Reserved or conflicting variable name '{name}'.");
                if (declared.Add(name))
                {
                    if (unified && !originalNames.Add(name)) UsesBlocks = true;
                    return true;
                }
                Error("MS5104", token.Span, $"Duplicate parameter, block or variable '{name}'.");
                return false;
            }

            void Declare(SyntaxToken token, Value value)
            {
                if (CheckName(token)) locals.Add(token.Text, value);
            }

            Value Resolve(ReferenceSyntax item, Context scope)
            {
                if (unified && item.Port == null && item.Name.Text is "true" or "false")
                    return Boolean(item.Name.Text == "true", item.Span, scope);
                if (collections?.ContainsKey(item.Name.Text) == true)
                {
                    Error("GV2088", item.Span, "Use the collection name directly in Count, Contains or indexed access.");
                    return default;
                }
                if (unified && functions.TryGetValue(item.Name.Text, out var constant) &&
                    constant.Syntax.ConstantKeyword != null && !Foreign(item.Name.Text))
                {
                    var source = Emit(item.Name.Text, constant.Result, [], item.Name.Span, scope, constant);
                    return item.Port is { } property ? ReadField(source, property, item.Span, scope) : source;
                }
                if (localFunctions.ContainsKey(item.Name.Text))
                {
                    Error("GV2037", item.Name.Span, $"Local function '{item.Name.Text}' cannot escape. Invoke it here.");
                    return default;
                }
                if (!locals.TryGetValue(item.Name.Text, out var value))
                    Error("MS5105", item.Name.Span, $"Unknown or not yet declared variable '{item.Name.Text}'.");
                if (item.Port is not { } member) return value;
                return ReadField(value, member, item.Span, scope);
            }

            Value ReadField(Value value, SyntaxToken member, TextSpan span, Context scope)
            {
                if (value.Product is { } product && !arrays.ContainsKey(product))
                {
                    if (records[product].IsUnion)
                    {
                        Error("GV2135", member.Span, $"Use a switch to read '{product}'.");
                        return default;
                    }
                    var fields = records[product].Fields;
                    for (int i = 0; i < fields.Length; i++)
                        if (fields[i].Name.Text == member.Text)
                        {
                            if (fields[i].IsPrivate && !CanOpen(product, function))
                            {
                                Error("GV2090", member.Span, $"Field '{member.Text}' is private to the declaring library.");
                                return default;
                            }
                            return boundFields[product][i].Project(value, span, scope, Emit);
                        }
                }
                Error("MS5100", member.Span, unified ? $"Unknown field '{member.Text}'." : "Data variables have no members.");
                return default;
            }

            Value Emit(string op, TextKind? kind, int[] inputs, TextSpan span, Context scope,
                Definition? target = null, int? literal = null, string? resource = null, string? text = null)
            {
                int slot = fn.Parameters.Length + function.Steps.Count;
                function.Steps.Add(new(op, kind, inputs, span, scope, target, literal, resource, Text: text)
                {
                    IterationBody = target == null && Iteration.IsOperation(op) && resource != null
                        ? loopSteps[resource] : null,
                    FoldStep = target == null && op is "Fold" or "FoldBytes" && resource != null
                        ? functions[resource] : null
                });
                return new(slot, kind, target?.ResultProduct);
            }

            Value Project(Value input, string destination, TextSpan span, Context scope)
            {
                if (input.Product == null || input.Product == destination) return input;
                var source = records[input.Product];
                var target = records[destination];
                if (!Compatible(source, target))
                {
                    Error("MS3058", span, $"Cannot project '{DisplayRecord(input.Product)}' to '{DisplayRecord(destination)}'.");
                    return default;
                }
                var selected = SelectFields(input, source, target, span, scope);
                // Every field of a derived value is already gated by its
                // inherited requirements. An implements claim alone gives
                // no such guarantee until a projection has succeeded.
                bool known = lineage[input.Product].Any(owner => owner.Name.Text == destination);
                foreach (int guard in scope.Guards.AsSpan())
                    if (guard > 0 && facts.TryGetValue(guard, out var fact) &&
                        fact.Slot == input.Slot &&
                        lineage[fact.Contract].Any(owner => owner.Name.Text == destination)) known = true;
                return Construct(destination, selected, span, scope, known);
            }

            int[] SelectFields(Value input, TypeDeclarationSyntax source, TypeDeclarationSyntax target,
                TextSpan span, Context scope)
            {
                var methods = Methods(target);
                var selected = new int[target.Fields.Length + methods.Length];
                if (target.Fields.IsEmpty && !methods.IsEmpty)
                {
                    int copy = function.Steps.Count;
                    Emit("Copy", TextKind.Record, [input.Slot], span, scope);
                    scope = scope with { Start = copy, End = copy + 1 };
                }
                for (int i = 0; i < target.Fields.Length; i++)
                {
                    var field = target.Fields[i];
                    int index = source.Fields.IndexOf(source.Fields.First(f => f.Name.Text == field.Name.Text));
                    selected[i] = boundFields[source.Name.Text][index].Project(input, span, scope, Emit).Slot;
                }
                for (int i = 0; i < methods.Length; i++)
                {
                    var method = methods[i];
                    int inherited = Methods(source).IndexOf(method);
                    selected[target.Fields.Length + i] = inherited >= 0
                        ? Emit("Field", TextKind.Int, [input.Slot], span, scope, literal: source.Fields.Length + inherited).Slot
                        : Emit("Const", TextKind.Int, [], span, scope,
                            literal: method.Overrides.GetValueOrDefault(source.Name.Text, method.Fallback)).Slot;
                }
                return selected;
            }

            // A failed match is an ordinary false decision. A fault evaluating
            // the test remains a fault. Test inherited predicates base first.
            Value Matches(Value input, SyntaxToken type, Context scope)
            {
                if (!unified || input.Product == null ||
                    !records.TryGetValue(type.Text, out var target) ||
                    !Compatible(records[input.Product], target))
                {
                    Error("GV2011", type.Span, "Expected a compatible shape or explicitly implemented interface.");
                    return default;
                }
                // A demanded match observes its declared view, even with no
                // validators or a constant predicate. The selected fields carry
                // constructor and call gates. Leave unrelated siblings lazy.
                int start = function.Steps.Count;
                var fields = SelectFields(input, records[input.Product], target, type.Span, scope);
                var checks = validators[type.Text];
                var test = Match(0, scope with { Start = start, End = function.Steps.Count });
                facts[test.Slot + 1] = (input.Slot, type.Text);
                return test;

                Value Match(int index, Context at)
                {
                    if (index == checks.Length) return Emit("Const", TextKind.Int, [], type.Span, at, literal: 1);
                    var validator = checks[index];
                    var condition = Flag(Emit(validator.Syntax.Name.Text, validator.Result,
                        fields[..validator.Parameters.Length], type.Span, at, validator), type.Span, at);
                    var yes = Match(index + 1, at.Under(condition.Slot + 1));
                    var no = Emit("Const", TextKind.Int, [], type.Span, at.Under(-(condition.Slot + 1)), literal: 0);
                    return Emit("Select", TextKind.Int, [condition.Slot, yes.Slot, no.Slot], type.Span, at);
                }
            }

            Value Construct(string destination, int[] selected, TextSpan span, Context scope, bool known = false)
            {
                // Each inherited validator takes the prefix of fields visible
                // at its declaration. Gate even constant validators and forwarders.
                if (!known)
                {
                    foreach (var validator in validators[destination])
                    {
                        var predicate = Flag(Emit(validator.Syntax.Name.Text, validator.Result,
                            selected[..validator.Parameters.Length], span, scope, validator), span, scope);
                        scope = Gate(predicate, span, scope);
                    }
                }
                return Emit("Record", TextKind.Record, selected, span, scope,
                    resource: destination) with { Product = destination };
            }

            Value ConvertTo(Value input, TextKind? destination, TextSpan span, Context scope) =>
                ConvertPrimitive(input, destination, span, scope, Emit);

            bool RequireNumber(Value value, TextSpan span, bool allowLong = false)
            {
                if (value.Kind is not { } actual) return false;
                if (actual == TextKind.Int || allowLong && Word(actual)) return true;
                string expected = allowLong ? "an integer" : "int";
                Error("MS5108", span, $"Expected {expected}, got {DescribeType(actual, value.Product)}.");
                return false;
            }

            Value TextLiteral(TextLiteralSyntax syntax, Context scope)
            {
                var span = syntax.Span;
                if (!unified)
                {
                    Error("MS5100", span, "Quoted text requires Give v3.");
                    return default;
                }
                if (DecodeTextLiteral(syntax.Token) is not { } text)
                {
                    Error("GV2020", OriginalLayout ? span : Lexer.InvalidQuotedSpan(syntax), "Invalid text literal. Use JSON escapes and valid Unicode.");
                    return default;
                }

                if (textMode == GiveTextMode.Inline)
                {
                    UsesInlineText = true;
                    return Emit("Text", TextKind.Text, [], span, scope, text: text);
                }

                // Explicit compatibility mode reproduces the old slot sequence,
                // including empty text and the original expansion limits.
                const int limit = (MaxSteps + 1) / 3;
                if (text.Length > 2 * limit || text.EnumerateRunes().Count() > limit)
                {
                    Error("MS5111", span, $"Text literal exceeds the {limit}-character plan limit. Pass longer text as input.");
                    return default;
                }
                Value Point(int code)
                {
                    var value = Emit("Const", TextKind.Int, [], span, scope, literal: code);
                    return Emit("CodePoint", TextKind.Text, [value.Slot], span, scope);
                }
                if (text.Length == 0) return Emit("Trim", TextKind.Text, [Point(32).Slot], span, scope);
                // A balanced tree keeps the depth logarithmic.
                var runes = text.EnumerateRunes().ToArray();
                Value Join(int start, int count)
                {
                    if (count == 1) return Point(runes[start].Value);
                    int half = count / 2;
                    var left = Join(start, half);
                    var right = Join(start + half, count - half);
                    return Emit("Concat", TextKind.Text, [left.Slot, right.Slot], span, scope);
                }
                return Join(0, runes.Length);
            }

            // Only representation changes preserve the exact tested receiver.
            // A negation, join, different value or arbitrary bool-returning call
            // cannot grant the proof of the original positive test.
            Value RecodeTest(Value value, TextKind kind, TextSpan span, Context scope)
            {
                var result = Emit(kind == TextKind.Bool ? "Truth" : "Flag", kind, [value.Slot], span, scope);
                if (facts.TryGetValue(value.Slot + 1, out var fact)) facts[result.Slot + 1] = fact;
                return result;
            }

            Value Flag(Value value, TextSpan span, Context scope, bool allowLong = false)
            {
                if (allowLong && value.Kind == TextKind.Long)
                    return Emit("Nonzero", TextKind.Int, [value.Slot], span, scope);
                // Preserve the original int and long layouts. For the other
                // word widths, compare at the source width before reducing to
                // a guard. Narrowing first would fail on a valid nonzero ulong.
                if (unified && Word(value.Kind) && Extended(value.Kind))
                {
                    var zero = Emit("Const", value.Kind, [], span, scope, literal: 0);
                    value = Emit("Different", TextKind.Bool, [value.Slot, zero.Slot], span, scope);
                }
                return value.Kind == TextKind.Bool ? RecodeTest(value, TextKind.Int, span, scope) : value;
            }

            Value Boolean(bool value, TextSpan span, Context scope)
            {
                int bit = Emit("Const", TextKind.Int, [], span, scope, literal: value ? 1 : 0).Slot;
                return Emit("Truth", TextKind.Bool, [bit], span, scope);
            }

            void CheckBoolean(Value value, TextSpan span)
            {
                if (value.Kind is { } kind && kind != TextKind.Bool)
                    Error("MS5108", span, $"Expected bool, got {Name(kind)}.");
            }

            Value Expression(ExpressionSyntax expression, Context scope, bool predicateRoot = false) =>
                BindExpression(expression, scope, predicateRoot).Run();

            // Only statement and body roots start a traversal. Await every nested
            // expression, including operands bound through callbacks, on that same loop.
            async Traversal<Value> BindExpression(ExpressionSyntax expression, Context scope, bool predicateRoot = false)
            {
                switch (expression)
                {
                    case TypeTestExpressionSyntax test:
                        if (OriginalLayout)
                            Error("GV2060", test.Operator.Span, "Type tests in value expressions require current lowering. Remove --legacy-text or --rebuild-original.");
                        var match = Matches(await BindExpression(test.Operand, scope), test.Target, scope);
                        return match.Kind == null ? default : RecodeTest(match, TextKind.Bool, test.Span, scope);
                    case FieldExpressionSyntax field:
                        return ReadField(await BindExpression(field.Receiver, scope), field.Field, field.Span, scope);
                    case ReferenceExpressionSyntax alias: return Resolve(alias.Reference, scope);
                    case InvocationSyntax { IsCall: false } call: return await BindCall(call, scope);
                    case IntegerSyntax literal: return IntegerLiteral(literal, scope, Emit);
                    case TextLiteralSyntax { Token.Kind: TokenKind.Character } character:
                        return CharacterLiteral(character, scope, Emit);
                    case TextLiteralSyntax text: return TextLiteral(text, scope);
                    case IndexExpressionSyntax index:
                        return await BindIndex(index, function, scope, (item, at) => BindExpression(item, at), Emit);
                    case TemplateSyntax template:
                        return await BindTemplate(template, scope, (item, at) => BindExpression(item, at), Emit);
                    case ParenthesizedExpressionSyntax group: return await BindExpression(group.Expression, scope);
                    case ConditionalExpressionSyntax conditional:
                        var (predicate, next) = await BindPredicate(conditional.Condition, scope);
                        scope = next;
                        var yes = await BindExpression(conditional.Then, scope.Under(predicate.Slot + 1));
                        var no = await BindExpression(conditional.Else, scope.Under(-(predicate.Slot + 1)));
                        return SelectValue(predicate, yes, no, conditional.Then.Span, conditional.Else.Span,
                            conditional.Span, scope, Emit);
                    case SwitchExpressionSyntax selection:
                        return await SelectCase(selection, await BindExpression(selection.Subject, scope),
                            scope, function, Emit, BindArm);
                    case UnaryExpressionSyntax unary:
                        if (!unified)
                        {
                            Error("MS5100", unary.Operator.Span, $"Operator '{unary.Operator.Text}' requires Give v3.");
                            return default;
                        }
                        var operand = await BindExpression(unary.Operand, scope);
                        if (unary.Operator.Kind == TokenKind.Identifier)
                        {
                            // Only explicit (int) uses an ordinal. Keep the original
                            // guard and constructor validation on the field read.
                            if (unary.Operator.Text == "int" && recordLayoutsVerified &&
                                operand.Product is { } product && records.TryGetValue(product, out var owner) &&
                                owner.OrdinalField is { } ordinal)
                                operand = ReadField(operand, ordinal, unary.Operand.Span, scope);
                            return CheckedCast(GiveTypeNames.Protect(unary.Operator, fn.PrimitiveAliases), operand, unary.Span, scope, Emit);
                        }
                        if (unary.Operator.Kind == TokenKind.Tilde)
                        {
                            UsesPrimitives = true;
                            if (operand.Kind != TextKind.Bit && !RequireNumber(operand, unary.Operand.Span, true))
                                return default;
                            return Emit("BitNot", operand.Kind, [operand.Slot], unary.Span, scope);
                        }
                        if (unary.Operator.Kind == TokenKind.Not)
                        {
                            CheckBoolean(operand, unary.Operand.Span);
                            return Emit("Not", TextKind.Bool, [operand.Slot], unary.Span, scope);
                        }
                        if (!RequireNumber(operand, unary.Operand.Span, allowLong: true)) return default;
                        if (unary.Operator.Kind == TokenKind.Plus) return operand;
                        // Reuse the checked subtraction for this operand's width.
                        // The zero and its widening must stay under the same guard.
                        var zero = Emit("Const", TextKind.Int, [], unary.Operator.Span, scope, literal: 0);
                        zero = ConvertTo(zero with { Constant = 0 }, operand.Kind, unary.Operator.Span, scope);
                        return Emit("Sub", operand.Kind, [zero.Slot, operand.Slot], unary.Span, scope);
                    case BinaryExpressionSyntax binary:
                        var left = await BindExpression(binary.Left, scope);
                        var kind = binary.Operator.Kind;
                        if (binary.UpdateSuffix is { Kind: TokenKind.Plus or TokenKind.Minus } suffix &&
                            left.Kind != null && !Word(left.Kind))
                        {
                            Error("GV2121", TextSpan.FromBounds(binary.Operator.Span.Start, suffix.Span.End),
                                "Increment and decrement need a writable integer local. Use an explicit assignment for other types.");
                            return default;
                        }
                        if (!unified && (SyntaxFacts.IsBitwise(kind) || SyntaxFacts.IsLogical(kind)))
                        {
                            Error("MS5100", binary.Operator.Span, $"Operator '{binary.Operator.Text}' requires Give v3.");
                            return default;
                        }
                        if (kind is TokenKind.AndAlso or TokenKind.OrElse)
                        {
                            // Signed guards cover the whole right operand, including
                            // any ordered callbacks and serial completion obligations.
                            CheckBoolean(left, binary.Left.Span);
                            int test = Flag(left, binary.Left.Span, scope).Slot;
                            bool and = kind == TokenKind.AndAlso;
                            var rhs = await BindExpression(binary.Right, scope.Under(and ? test + 1 : -test - 1));
                            CheckBoolean(rhs, binary.Right.Span);
                            return Emit("Select", TextKind.Bool, and ? [test, rhs.Slot, left.Slot] :
                                [test, left.Slot, rhs.Slot], binary.Span, scope);
                        }
                        var right = await BindExpression(binary.Right, scope);
                        // Resolve both nominal identities before projecting either
                        // operand. Ordinary field reads retain validation and guards.
                        if (unified && recordLayoutsVerified && kind is TokenKind.EqualEqual or TokenKind.NotEqual &&
                            (left.Product ?? right.Product) is { } nominal &&
                            records.TryGetValue(nominal, out var record) && record.EqualityField is { } key)
                        {
                            if (left.Product != right.Product)
                            {
                                Error("MS3058", left.Product == null ? binary.Left.Span : binary.Right.Span,
                                    $"Expected the same record '{nominal}' on both sides of equality.");
                                return default;
                            }
                            left = ReadField(left, key, binary.Left.Span, scope);
                            right = ReadField(right, key, binary.Right.Span, scope);
                        }
                        if (unified && TryArithmetic(binary, left, right, scope, Emit, out var arithmeticValue))
                            return arithmeticValue;
                        if (unified && kind == TokenKind.Plus &&
                            (left.Kind == TextKind.Text || right.Kind == TextKind.Text))
                        {
                            // Numeric grouping and overload resolution precede formatting.
                            // Only an existing text left operand admits a decimal int here.
                            if (!OriginalLayout && left.Kind == TextKind.Text && right.Kind == TextKind.Int)
                            {
                                right = FormatScalar(right, binary.Right.Span, scope, Emit, console: false);
                                UsesExtendedText = true;
                                NoteLocal(binary.Operator, TextKind.Text);
                            }
                            if (left.Kind == TextKind.Char)
                            {
                                UsesBytesOrCharConcat = true;
                                left = Emit("FormatPrimitive", TextKind.Text, [left.Slot], binary.Left.Span, scope);
                            }
                            if (right.Kind == TextKind.Char)
                            {
                                UsesBytesOrCharConcat = true;
                                right = Emit("FormatPrimitive", TextKind.Text, [right.Slot], binary.Right.Span, scope);
                            }
                            if (left.Kind == TextKind.Text && right.Kind == TextKind.Text)
                                return Emit("Concat", TextKind.Text, [left.Slot, right.Slot], binary.Span, scope);
                            var other = left.Kind == TextKind.Text ? right : left;
                            if (other.Kind is { } otherKind)
                            {
                                var span = left.Kind == TextKind.Text ? binary.Right.Span : binary.Left.Span;
                                string hint = otherKind == TextKind.Int
                                    ? " Use FormatInt(value) or interpolate the value in a string." : "";
                                string acceptedTypes = !OriginalLayout && left.Kind == TextKind.Text
                                    ? "text, char or int on the right" : "text or char";
                                errors.Add(new("MS5108",
                                    $"Text concatenation expects {acceptedTypes}, got {Name(otherKind)}.{hint}", span)
                                    { SuggestedConversion = otherKind == TextKind.Int ? "FormatInt" : null });
                            }
                            return default;
                        }
                        if (kind is TokenKind.EqualEqual or TokenKind.NotEqual && left.Kind == right.Kind &&
                            (left.Kind == TextKind.Bool || unified && left.Kind == TextKind.Text))
                        {
                            UsesCharacters |= left.Kind == TextKind.Text;
                            return Emit(kind == TokenKind.EqualEqual ? "Same" : "Different", TextKind.Bool,
                                [left.Slot, right.Slot], binary.Span, scope);
                        }
                        // Only the value determines shift width. The count always stays int.
                        bool shift = SyntaxFacts.IsShift(kind);
                        if (shift)
                        {
                            right = ConvertTo(right, TextKind.Int, binary.Right.Span, scope);
                            if (!RequireNumber(left, binary.Left.Span, unified) ||
                                !RequireNumber(right, binary.Right.Span)) return default;
                        }
                        else
                        {
                            var width = unified ? CommonPrimitive(left, right) : TextKind.Int;
                            bool comparable = SyntaxFacts.IsLogical(kind) || kind == TokenKind.Less;
                            if (width == TextKind.Bit && (comparable || SyntaxFacts.IsBitwise(kind)) ||
                                width == TextKind.Char && comparable || Word(width))
                            {
                                left = ConvertTo(left, width, binary.Left.Span, scope);
                                right = ConvertTo(right, width, binary.Right.Span, scope);
                                if (left.Kind != width || right.Kind != width)
                                {
                                    RequireNumber(left, binary.Left.Span);
                                    RequireNumber(right, binary.Right.Span);
                                    return default;
                                }
                            }
                            else
                            {
                                if (!Word(left.Kind) || !Word(right.Kind))
                                {
                                    RequireNumber(left, binary.Left.Span, unified);
                                    RequireNumber(right, binary.Right.Span, unified);
                                }
                                else Error("MS5108", binary.Operator.Span,
                                    "No common integer width represents both operands. Use an explicit checked cast.");
                                return default;
                            }
                        }
                        string op = kind switch
                        {
                            TokenKind.Less => "Less", TokenKind.Greater => "Greater",
                            TokenKind.LessEqual => "AtMost", TokenKind.GreaterEqual => "AtLeast",
                            TokenKind.EqualEqual => "Same", TokenKind.NotEqual => "Different",
                            TokenKind.Ampersand => "BitAnd", TokenKind.Pipe => "BitOr", TokenKind.Caret => "BitXor",
                            TokenKind.ShiftLeft => "Shl", TokenKind.ShiftRight => "Shr",
                            TokenKind.UnsignedShiftRight => "Ushr",
                            TokenKind.Plus => "Add", TokenKind.Minus => "Sub", TokenKind.Star => "Mul",
                            TokenKind.Slash => "Div", TokenKind.Percent => "Mod",
                            _ => throw new InvalidOperationException("Unexpected arithmetic operator.")
                        };
                        var resultKind = SyntaxFacts.IsLogical(kind) ? TextKind.Bool :
                            op == "Less" || !unified ? TextKind.Int : left.Kind;
                        var comparison = Emit(op, resultKind, [left.Slot, right.Slot], binary.Span, scope);
                        return unified && op == "Less" && !predicateRoot
                            ? Emit("Truth", TextKind.Bool, [comparison.Slot], binary.Span, scope) : comparison;
                    default:
                        Error("MS5100", expression.Span, "Unsupported expression in data function.");
                        return default;
                }
            }

            async Traversal<Value> BindArm(SwitchArmSyntax arm, Context scope, Value[] values)
            {
                var outerNames = declared;
                var outer = locals;
                declared = new(outerNames, StringComparer.Ordinal);
                locals = new(outer, StringComparer.Ordinal);
                for (int i = 0; i < values.Length; i++)
                {
                    var name = arm.Bindings[i];
                    Declare(name, values[i]);
                    if (values[i].Kind is { } kind) NoteLocal(name, kind, values[i].Product);
                }
                var result = await BindExpression(arm.Value, scope);
                locals = outer;
                declared = outerNames;
                return result;
            }

            async Traversal<Value> Argument(ArgumentSyntax item, Context scope) =>
                item is ComputedArgumentSyntax computed ? await BindExpression(computed.Expression, scope)
                    : Resolve((ReferenceSyntax)item, scope);

            void CaptureSince(int start)
            {
                // Internal gates (including projection checks) still depend
                // on these slots. Hide them only from *external* joins. The
                // innermost capture sets the earliest boundary for its body.
                int end = function.Steps.Count;
                for (int i = start; i < end; i++)
                    if (function.Steps[i].PrivateUntil == 0)
                        function.Steps[i] = function.Steps[i] with { PrivateUntil = end };
            }

            // Both handlers are type-checked. Only the selected handler is
            // demanded. The error handler takes the code, absence takes no input.
            async Traversal<Value> ResolveOutcome(InvocationSyntax call, Context scope)
            {
                if (call.Arguments is not [var source, ReferenceSyntax { Port: null } some, ReferenceSyntax { Port: null } other] ||
                    !functions.TryGetValue(some.Name.Text, out var onValue) ||
                    !functions.TryGetValue(other.Name.Text, out var onOther) ||
                    onValue.Syntax.MutParameter != null || onOther.Syntax.MutParameter != null)
                {
                    Error("GV2013", call.Span, "Resolve expects a result or option and both named handlers.");
                    return default;
                }
                var value = await Argument(source, scope);
                if (value.Product is not { } type || !(IsOption(type) || IsResult(type)))
                {
                    Error("GV2013", source.Span, "Expected an option or result.");
                    return default;
                }
                bool option = IsOption(type);
                var fields = boundFields[type];
                var payload = fields[^1];
                if (onValue.Parameters is not [var input] || input != payload.Kind ||
                    onValue.ParameterProduct(0) != payload.Product ||
                    (option ? onOther.Parameters.Length != 0 : onOther.Parameters is not [TextKind.Int]) ||
                    onValue.Result != onOther.Result || onValue.ResultProduct != onOther.ResultProduct)
                {
                    Error("GV2013", call.Span, "Expected a payload handler and a matching error or absence handler returning the same type.");
                    return default;
                }
                if (checkingContract) { contractHelpers.Add(onValue); contractHelpers.Add(onOther); }
                int FieldAt(int i) => fields[i].Project(value, source.Span, scope, Emit).Slot;
                int tag = FieldAt(0);
                int selected = payload.Project(value, source.Span, payload.CheckedPayload ? scope.Under(tag + 1) : scope, Emit).Slot;
                int yes = Emit(some.Name.Text, onValue.Result, [selected], some.Span,
                    scope.Under(tag + 1), onValue).Slot;
                int no = Emit(other.Name.Text, onOther.Result, option ? [] : [FieldAt(1)], other.Span,
                    scope.Under(-tag - 1), onOther).Slot;
                return Emit("Select", onValue.Result, [tag, yes, no], call.Span, scope)
                    with { Product = onValue.ResultProduct };
            }

            async Traversal<Value> BindCall(InvocationSyntax call, Context scope, bool statement = false)
            {
                var (result, update) = await Invoke(call, scope, statement);
                if (!update && call.MutParameter != null)
                    Error("GV2093", call.MutKeyword!.Span, "This call does not accept a writable argument.");
                return result;
            }

            void MissingMarker(InvocationSyntax call, int position)
            {
                var place = call.IsMember && position == 0 ? "the receiver" :
                    "argument " + (position + (call.IsMember ? 0 : 1));
                Error("GV2093", call.MutKeyword?.Span ?? call.Name.Span,
                    $"'{call.Name.Text}' requires mut on {place}.");
            }

            async Traversal<(Value Result, bool Update)> Invoke(InvocationSyntax call, Context scope, bool statement)
            {
                if (call.IsMember && call.Arguments is [ReferenceSyntax { Port: null } caseOwner, ..] &&
                    !locals.ContainsKey(caseOwner.Name.Text) && !Foreign(caseOwner.Name.Text) &&
                    records.TryGetValue(caseOwner.Name.Text, out var union) && union.IsUnion)
                {
                    if (statement)
                    {
                        Error("GV2021", call.Name.Span, "A case constructor returns a value.");
                        return default;
                    }
                    return (await ConstructCase(union, call, function, scope, Argument, Emit), false);
                }
                Value[]? inferredInputs = null;
                string name;
                if (closeFromArguments != null && call is { IsMember: false, TypeArgument: null, MutKeyword: null } &&
                    genericNames.Contains(call.Name.Text) && !locals.ContainsKey(call.Name.Text) &&
                    !localFunctions.ContainsKey(call.Name.Text) &&
                    !call.Arguments.Any(a => a is ComputedArgumentSyntax { Expression: LambdaSyntax }))
                {
                    int before = errors.Count;
                    inferredInputs = new Value[call.Arguments.Length];
                    for (int i = 0; i < inferredInputs.Length; ++i)
                        inferredInputs[i] = await Argument(call.Arguments[i], scope);
                    if (errors.Count != before) return default;
                    var closed = closeFromArguments(call, function.LexicalSyntax, inferredInputs);
                    if (closed == null)
                    {
                        if (errors.Count == before) ResolveHelper(call, function.LexicalSyntax);
                        return default;
                    }
                    name = closed;
                }
                else if (ResolveHelper(call, function.LexicalSyntax) is { } resolved) name = resolved;
                else return default;
                if (!callbacks.ContainsKey(name) &&
                    call.Arguments.Any(arg => arg is ComputedArgumentSyntax { Expression: LambdaSyntax }))
                {
                    Error("GV2036", call.Span, "Only a predicate parameter accepts an inline callback.");
                    return default;
                }
                if (call.IsMember && call.Arguments is [ReferenceSyntax { Port: null } qualifier, ..] &&
                    statics.Contains(qualifier.Name.Text))
                {
                    name = qualifier.Name.Text + "." + name;
                    call = call with { IsMember = false, Arguments = call.Arguments.RemoveAt(0) };
                }
                if (ConsoleArity != null && name == "Console.WriteLine" && call.Arguments.IsEmpty)
                {
                    var empty = new SyntaxToken(TokenKind.QuotedText, "\"\"", call.Span, []);
                    call = call with { Arguments = [new ComputedArgumentSyntax(empty, new TextLiteralSyntax(empty, call.Span))] };
                }
                if (ConsoleArity == 1 && ConsoleOperations.Find(name)?.Role == ConsoleRole.Input)
                {
                    Error("GV2023", call.Span, "Console input requires main() without a whole-input parameter.");
                    return default;
                }
                if (statement != statementCalls.Contains(name))
                {
                    // A call with no marker cannot authorize a write. Inspect a
                    // visible signature only to explain where the marker belongs.
                    if (statement && call.IsMember && call.Arguments is [ReferenceSyntax { Port: null } source, ..] &&
                        locals.TryGetValue(source.Name.Text, out var current) && current.Product is { } ownerType &&
                        functions.TryGetValue(ownerType + "." + name, out var target) &&
                        target.Syntax.MutParameter is int position &&
                        target.Syntax.VisibleMember(ReferenceEquals(fn.PackageOrigin, target.Syntax.PackageOrigin), fn.DeclaringType))
                        MissingMarker(call, position);
                    else Error("GV2021", call.Name.Span, statement
                        ? "A statement must update a writable argument or perform ordered output. Import Give.Console for Console.Write or Console.WriteLine."
                        : "Use this output operation as a statement.");
                    return default;
                }
                if (collections != null && !call.IsMember && call.TypeArgument == null &&
                    name is "Count" or "Contains" && !functions.ContainsKey(name) && !records.ContainsKey(name) &&
                    !localFunctions.ContainsKey(name) && call.Arguments.Length != 0 &&
                    Collection(call.Arguments[0]) is { } collection)
                {
                    if (name == "Count" && call.Arguments.Length == 1)
                        return (CollectionCount(collection, call.Span, scope, Emit), false);
                    if (name == "Contains" && call.Arguments is [_, var key] &&
                        collection.Kind != Monad.Computation.Frozen.FrozenKind.Array)
                        return (CollectionLookup(collection, await Argument(key, scope), true, key.Span,
                            call.Span, scope, Emit), false);
                    Error("GV2088", call.Span, "Use Count(table) or Contains(setOrMap, key).");
                    return default;
                }
                if (unified && !call.IsMember && call.Name.Text.EndsWith("[]", StringComparison.Ordinal))
                    return (EmptyArray(call, function, scope, Emit), false);
                if (unified && !call.IsMember && call.TypeArgument == null && arrays.Count > 0 &&
                    name is "Append" or "ReplaceAt" && (function.LexicalSyntax.ClosedType != null ||
                        (Foreign(name) || !functions.ContainsKey(name) && !records.ContainsKey(name)) &&
                        !localFunctions.ContainsKey(name) && importedOps?.ContainsKey(name) != true))
                {
                    if (call.Arguments.Length != (name == "Append" ? 2 : 3))
                    {
                        Error("MS5107", call.Name.Span, name == "Append"
                            ? "Append expects an array and a value." : "ReplaceAt expects an array, an index and a value.");
                        return default;
                    }
                    var sourceArray = await Argument(call.Arguments[0], scope);
                    var index = name == "Append" ? default : ConvertTo(await Argument(call.Arguments[1], scope),
                        TextKind.Int, call.Arguments[1].Span, scope);
                    var item = await Argument(call.Arguments[^1], scope);
                    return (ArrayUpdate(call, sourceArray, index, item, function, scope, Emit), false);
                }
                Value? receiver = null;
                if (call.IsMember && call.Arguments.Length > 0)
                {
                    receiver = await Argument(call.Arguments[0], scope);
                    if (unified && name == "WithBit" && Word(receiver.Value.Kind))
                    {
                        if (call.Arguments is not [_, var position, var replacement])
                        {
                            Error("MS5107", call.Name.Span, "WithBit expects an index and a bit.");
                            return default;
                        }
                        return (NumericAccess(receiver.Value, await Argument(position, scope),
                            await Argument(replacement, scope), call.FromEnd, call.Span,
                            position.Span, replacement.Span, scope, Emit), false);
                    }
                    // Match the package surface. A hidden member in a pinned
                    // namespace cannot displace a local contract operation.
                    // Within one namespace keep ordinary member access checks.
                    string operationName = fn.PackageOrigin is GiveModule.LinkOrigin library
                        ? library.Operation(name) : name;
                    if (receiver.Value.Product is { } owner && operations.Contains(owner + "." + name) &&
                        functions.TryGetValue(owner + "." + name, out var member) &&
                        (ReferenceEquals(fn.PackageOrigin, member.Syntax.PackageOrigin) ||
                            member.Syntax.VisibleMember(false) || !operations.Contains(operationName) || Foreign(operationName)))
                        name = owner + "." + name;
                    else name = operationName;
                }
                if (call.FromEnd)
                {
                    Error("GV2073", call.Name.Span, "A from-end bit index requires an integer receiver.");
                    return default;
                }
                if (call.IsMember && !operations.Contains(name))
                {
                    Error("GV2011", call.Name.Span, $"'{name}' is not a declared contract operation.");
                    return default;
                }
                // Resolve the exact receiver first. A lexical step inherits
                // its enclosing member, never a similarly spelled namespace.
                if (functions.TryGetValue(name, out var candidate) &&
                    !candidate.Syntax.VisibleMember(ReferenceEquals(fn.PackageOrigin, candidate.Syntax.PackageOrigin), fn.DeclaringType))
                {
                    Error("GV4014", call.Name.Span, $"Member '{name}' is {candidate.Syntax.AccessKeyword!.Text} and is inaccessible here.");
                    return default;
                }
                if (checkingContract && functions.TryGetValue(name, out var dependency))
                    contractHelpers.Add(dependency);
                if (unified && name == "Resolve")
                    return (await ResolveOutcome(call, scope), false);
                if (unified && name == "Optional")
                {
                    if (call.Arguments is not [var test, var expression])
                    {
                        Error("MS5107", call.Name.Span, "Optional expects a condition and a payload.");
                        return default;
                    }
                    var predicate = await Argument(test, scope);
                    predicate = Flag(predicate, test.Span, scope, allowLong: !OriginalLayout);
                    RequireNumber(predicate, test.Span);
                    int start = function.Steps.Count;
                    var payload = await Argument(expression, scope with { Required = false });
                    if (!OwnedScalar(payload.Kind) || !IsOption(payload.Kind + "Option"))
                    {
                        Error("MS5108", expression.Span, "Expected an owned scalar payload with an available Option name.");
                        return default;
                    }
                    CaptureSince(start);
                    int one = Emit("Const", TextKind.Int, [], call.Span, scope, literal: 1).Slot;
                    int zero = Emit("Const", TextKind.Int, [], call.Span, scope, literal: 0).Slot;
                    int tag = Emit("Select", TextKind.Int, [predicate.Slot, one, zero], call.Span, scope).Slot;
                    int item = Emit("OptionalValue", payload.Kind, [tag, payload.Slot], call.Span, scope).Slot;
                    NoteLocal(call.Name, TextKind.Record, payload.Kind + "Option");
                    return (Construct(payload.Kind + "Option", [tag, item], call.Span, scope), false);
                }
                if (unified && name == "Attempt")
                {
                    if (call.Arguments is not [var operand])
                    {
                        Error("MS5107", call.Name.Span, "Attempt expects one argument.");
                        return default;
                    }
                    int start = function.Steps.Count;
                    var value = await Argument(operand, scope with { Required = false });
                    if (value.Product is { } product && recordResults.ContainsKey(product + "Result"))
                    {
                        CaptureSince(start);
                        NoteLocal(call.Name, TextKind.Record, product + "Result");
                        return (Emit("CaptureRecord", TextKind.Record, [value.Slot], call.Span, scope,
                            resource: product + "Result") with { Product = product + "Result" }, false);
                    }
                    if (!OwnedScalar(value.Kind) || Extended(value.Kind) && !primitiveProducts.Contains(value.Kind + "Result"))
                    {
                        Error("MS5108", operand.Span, "Attempt expects an owned scalar or a concrete record with an available Result name.");
                        return default;
                    }
                    // The captured producer is private to the observation. A
                    // serial successor waits for the result, never the raw fault.
                    CaptureSince(start);
                    var code = Emit("FailureCode", TextKind.Int, [value.Slot], call.Span, scope);
                    var one = Emit("Const", TextKind.Int, [], call.Span, scope, literal: 1);
                    var ok = Emit("Less", TextKind.Int, [code.Slot, one.Slot], call.Span, scope);
                    var payload = Emit("ValueOrDefault", value.Kind, [value.Slot], call.Span, scope);
                    NoteLocal(call.Name, TextKind.Record, value.Kind + "Result");
                    return (Construct(value.Kind + "Result", [ok.Slot, code.Slot, payload.Slot], call.Span, scope), false);
                }
                if (unified && name is "RotateLeft" or "RotateRight")
                {
                    if (call.Arguments is not [var source, var amount])
                    {
                        Error("MS5107", call.Name.Span, $"{name} expects two arguments.");
                        return default;
                    }
                    var word = await Argument(source, scope);
                    var count = ConvertTo(await Argument(amount, scope), TextKind.Int, amount.Span, scope);
                    RequireNumber(word, source.Span, true);
                    RequireNumber(count, amount.Span);
                    return (Emit(name, word.Kind, [word.Slot, count.Slot], call.Span, scope), false);
                }
                if (unified && name is "Fold" or "FoldBytes" or "Require" or "Recover")
                {
                    var args = call.Arguments;
                    bool fold = name is "Fold" or "FoldBytes";
                    if (args.Length != (fold ? 3 : 2))
                    {
                        Error("MS5107", call.Name.Span, $"Invalid argument count for {name}.");
                        return default;
                    }
                    // Recovery owns both operands and Require owns its guarded
                    // payload. Do not add their private work to a serial join.
                    int start = function.Steps.Count;
                    var operandScope = fold ? scope : scope with { Required = false };
                    var left = await Argument(args[0], operandScope);
                    if (name == "Require")
                    {
                        // Keep the existing int conversion for fitting long literals.
                        left = Flag(left, args[0].Span, operandScope, allowLong: !OriginalLayout && !Implicit(left, TextKind.Int));
                    }
                    if (name is "Fold" or "Require")
                        left = ConvertTo(left, TextKind.Int, args[0].Span, operandScope);
                    var right = await Argument(args[1], operandScope);
                    string? step = null;
                    if (fold)
                    {
                        step = args[2].Name.Text;
                        if (args[2] is not ReferenceSyntax { Port: null } ||
                            !functions.TryGetValue(step, out var target) || target.Syntax.MutParameter != null ||
                            target.Parameters is not [var state, TextKind.Int] || target.Result != state ||
                            !Extended(state) && state is not (TextKind.Bool or TextKind.Int or TextKind.Long or TextKind.Bytes or TextKind.Text or TextKind.Record) ||
                            state == TextKind.Record && (target.Syntax.ReturnType!.Text != target.Syntax.ParameterTypes[0].Text ||
                                records[target.Syntax.ReturnType.Text].Kind != DeclarationKind.Record ||
                                (Nested(target.Syntax.ReturnType.Text) || IsResult(target.Syntax.ReturnType.Text) || IsOption(target.Syntax.ReturnType.Text))))
                        {
                            Error("GV2002", args[2].Span, "Expected a step (state, int) returning the state type.");
                            return default;
                        }
                        if (checkingContract) contractHelpers.Add(target);
                        right = ConvertTo(right, state, args[1].Span, scope);
                        if (right.Kind != state || state == TextKind.Record && right.Product != target.Syntax.ReturnType!.Text)
                            Error("MS5108", args[1].Span, "Seed must match the step state type.");
                    }
                    if (name == "Recover")
                    {
                        var common = CommonPrimitive(left, right);
                        left = ConvertTo(left, common, args[0].Span, scope);
                        right = ConvertTo(right, common, args[1].Span, scope);
                        if (left.Kind != right.Kind || left.Product != right.Product)
                            Error("MS5108", call.Span, "Recovery must supply the same value type.");
                    }
                    else if (left.Kind != (name == "FoldBytes" ? TextKind.Bytes : TextKind.Int))
                        Error("MS5108", args[0].Span, $"Invalid first argument of {name}.");
                    bool recordOperand = right.Kind == TextKind.Record && (fold ||
                        name is "Recover" or "Require" && right.Product is { } productName &&
                        records[productName].Kind == DeclarationKind.Record && !IsResult(productName) && !IsOption(productName));
                    if (!recordOperand && !OwnedScalar(right.Kind))
                        Error("MS5108", args[1].Span, "Expected a scalar value.");
                    if (!fold) CaptureSince(start);
                    if ((fold || recordOperand) && right.Kind is { } resultKind) NoteLocal(call.Name, resultKind, right.Product);
                    if (recordOperand && name == "Require")
                    {
                        // Keep the payload private until the predicate succeeds.
                        // Even an unused field shares this construction gate.
                        if (OriginalLayout)
                            Error("GV2121", call.Name.Span, "Require with a record payload needs current Give lowering.");
                        UsesRecordRequire = true;
                        return (Emit("Copy", TextKind.Record, [right.Slot], call.Span, Gate(left, call.Span, scope))
                            with { Product = right.Product }, false);
                    }
                    return (Emit(name, right.Kind, [left.Slot, right.Slot], call.Span, scope, resource: step)
                        with { Product = right.Product }, false);
                }
                if (records.TryGetValue(name, out var record) && !Foreign(name))
                {
                    if (record.IsUnion)
                    {
                        Error("GV2134", call.Name.Span, $"Select an alternative of '{name}'.");
                        return default;
                    }
                    if (!CanOpen(name, function))
                    {
                        Error("GV2090", call.Name.Span, $"Construction of '{DisplayRecord(name)}' is private to its declaring library.");
                        return default;
                    }
                    if (record.Kind != DeclarationKind.Record || IsResult(name) || IsOption(name))
                    {
                        Error("GV2004", call.Span, "Only a concrete record has a constructor.");
                        return default;
                    }
                    if (call.Arguments.Length != record.Fields.Length)
                    {
                        Error("MS5107", call.Span, $"Expected {record.Fields.Length} fields for {DisplayRecord(name)}.");
                        return default;
                    }
                    var fields = new int[record.Fields.Length];
                    for (int i = 0; i < fields.Length; i++)
                    {
                        var arg = call.Arguments[i];
                        var field = boundFields[name][i];
                        int before = errors.Count;
                        var input = ConvertTo(await Argument(arg, scope), field.Kind, arg.Span, scope);
                        // A failed argument has no type to compare. A diagnostic at the start of
                        // the field would hide the cause inside the argument in source order.
                        if (input.Kind == null && errors.Count != before) continue;
                        if (input.Kind != field.Kind || input.Product != field.Product)
                            Error("MS5108", arg.Span, $"Expected {DisplayRecord(record.Fields[i].Type.Text)} field.");
                        fields[i] = input.Slot;
                    }
                    return (Construct(name, fields, call.Span, scope), false);
                }
                if (unified && Builtins.TryGetValue(name, out var signature))
                {
                    var bound = await BindBuiltin(call, signature, a => Argument(a, scope),
                        (value, expected, at) => ConvertTo(value, expected, at, scope));
                    return bound == null ? default :
                        (Emit(name, bound.Type, bound.Inputs, call.Span, scope, resource: bound.Binding), false);
                }
                if (name == "ReadText")
                {
                    // A resource is literal syntax. Still diagnose nested code in
                    // malformed arguments, including calls in unused definitions.
                    foreach (var argument in call.Arguments.OfType<ComputedArgumentSyntax>())
                        await BindExpression(argument.Expression, scope);
                    if (library)
                    {
                        Error("MS5200", call.Name.Span, "Library functions cannot read host resources.");
                        return default;
                    }
                    if (call.Arguments.Length != 1)
                        Error("MS5107", call.Name.Span, "ReadText expects one input resource.");
                    else if (call.Arguments[0] is ReferenceSyntax { Name.Text: "input", Port: { } port })
                        return (Emit(name, TextKind.Text, [], call.Span, scope, resource: port.Text), false);
                    else Error("MS5115", call.Arguments[0].Span, "Expected a literal input.name resource.");
                    return default;
                }
                if (unified && name == "ByteCount" && call.Arguments is [var bytes])
                {
                    var operand = await Argument(bytes, scope);
                    if (!GiveCollection.ByteAccess(operand.Kind, CollectionAccess.Count))
                        Error("MS5108", bytes.Span, "ByteCount expects bytes or a view.");
                    return (Emit("ByteCount", TextKind.Int, [operand.Slot], call.Span, scope), false);
                }
                var import = importedOps?.GetValueOrDefault(name);
                var op = import ?? DataCatalog.Find(name);
                var closure = !call.IsMember ? localFunctions.GetValueOrDefault(name) : null;
                if (callbacks.TryGetValue(name, out var template))
                {
                    closure = BindCallback(template, ref call, function, locals, declared, localFunctions);
                    if (closure == null) return default;
                }
                var helper = closure?.Target ?? (import == null && !Foreign(name) ? functions.GetValueOrDefault(name) : null);
                if (op == null && helper == null)
                {
                    Error("MS5106", call.Name.Span, $"Unknown data operation or helper '{name}'.");
                    foreach (var argument in call.Arguments) await Argument(argument, scope);
                    return default;
                }

                var writable = helper?.Syntax.MutParameter;
                if (writable is int positionRequired && call.MutParameter != positionRequired)
                    MissingMarker(call, positionRequired);
                if (helper?.Syntax.ConstantKeyword != null)
                    Error("GV2015", call.Span, $"Use the value '{name}' without parentheses.");
                int arity = closure?.Arity ?? helper?.Parameters.Length ?? (op!.Right == null ? 1 : 2);
                // Parser places the instance receiver at slot zero. Count only
                // the arguments between parentheses in source diagnostics.
                string display = call.TypeArgument is { } explicitType ? $"{call.Name.Text}<{explicitType.Text}>" : name;
                int implicitArgs = receiver.HasValue ? 1 : 0;
                if (call.Arguments.Length != arity)
                    Error("MS5107", call.Name.Span,
                        $"'{display}' expects {arity - implicitArgs} argument(s), got {call.Arguments.Length - implicitArgs}.");
                var inputs = new int[call.Arguments.Length];
                var callTypes = unified && helper != null && closure == null && inputs.Length == arity
                    ? new GiveArgumentInfo[arity] : null;
                for (int i = 0; i < inputs.Length; i++)
                {
                    var argument = call.Arguments[i];
                    var input = inferredInputs != null ? inferredInputs[i] :
                        i == 0 && receiver.HasValue ? receiver.Value : await Argument(argument, scope);
                    if (unified && name == "Count" && helper == null && import == null && call.Arguments.Length == 1 &&
                        input.Product is { } type && arrays.TryGetValue(type, out var layout))
                    {
                        NoteLocal(call.Name, TextKind.Int);
                        return (new(ArrayCount(input, layout, call.Span, scope, Emit), TextKind.Int), false);
                    }
                    if (i == 0 && dispatch.TryGetValue(name, out var operation) && operation.Relative)
                    {
                        if (input.Product == null || !operation.Instances.TryGetValue(input.Product, out var concrete))
                            Error("GV2014", argument.Span, "Self requires a known concrete receiver with a matching override.");
                        else helper = concrete;
                    }
                    inputs[i] = input.Slot;
                    if (i >= arity) continue;
                    var expected = helper != null ? helper.Parameters[i] : i == 0 ? op!.Left : op!.Right;
                    if (callTypes != null && expected is { } declared && input.Kind is { } provided)
                        callTypes[i] = new(SourceType(provided, input.Product),
                            SourceType(declared, helper!.Syntax.ParameterTypes[i].Text), i < implicitArgs);
                    if (helper?.Syntax.MutParameter == i &&
                        (input.Kind != expected || expected == TextKind.Record && input.Product != helper.ParameterProduct(i)))
                        Error("GV2093", argument.Span, "A writable argument must have exactly the declared type.");
                    if (ConsoleArity != null && i == 0 && statementCalls.Contains(name) && input.Kind != TextKind.Text)
                        input = FormatScalar(input, argument.Span, scope, Emit, console: true);
                    if (helper != null && expected == TextKind.Text && input.Kind == TextKind.Text)
                        RecordTextArgument(helper, i, argument);
                    input = ConvertTo(input, expected, argument.Span, scope);
                    if (expected == TextKind.Record)
                        input = Project(input, helper!.ParameterProduct(i)!, argument.Span, scope);
                    inputs[i] = input.Slot;
                    if (expected != null && input.Kind is { } actual && actual != expected)
                    {
                        string position = i < implicitArgs ? "Receiver" : $"Argument {i + 1 - implicitArgs}";
                        Error("MS5108", argument.Span,
                            $"{position} of '{display}' expects {DescribeType(expected.Value, helper?.Syntax.ParameterTypes[i].Text)}, got {DescribeType(actual, input.Product)}." +
                            RetainHint(expected.Value, actual));
                    }
                }
                if (callTypes != null) NoteCall(call, helper!, callTypes);
                if (unified && call.IsMember && helper != null) NoteOperation(call.Name, name, helper);
                if (closure != null)
                {
                    name = closure.Target.Syntax.Name.Text;
                    inputs = [.. inputs, .. closure.Captures.Select(c => c.Slot)];
                }
                var result = import == null
                    ? Emit(name, op?.Result ?? helper?.Result, inputs, call.Span, scope, helper)
                    : Emit("ClrCall", import.Result, inputs, call.Span, scope, resource: name);
                return (result, writable.HasValue);
            }
        }
    }
}
