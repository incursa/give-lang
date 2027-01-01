// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;

namespace Monad.Compiler;

/// <summary>Bind a syntactically valid file without expanding any calls.</summary>
public static partial class Binder
{
    public static BindResult Bind(CompilationUnitSyntax root) => Bind(root, null);

    internal static BindResult Bind(CompilationUnitSyntax root, ImmutableDictionary<int, SymbolInfo>.Builder? index)
    {
        ArgumentNullException.ThrowIfNull(root);
        return new Binding(index).Run(root);
    }

    // One identity per declaration. A null type means resolution already failed.
    private sealed class TypeSymbol(SyntaxToken? declaration, DeclarationKind kind = DeclarationKind.Nominal)
    {
        public static readonly TypeSymbol Int = new(null);
        public SyntaxToken? Declaration { get; } = declaration;
        public string Name => Declaration?.Text ?? "int";
        public DeclarationKind Kind => kind;
        public bool Aggregate => Kind != DeclarationKind.Nominal;
        public List<Field> Fields { get; } = [];
        public Dictionary<string, Field> ByName { get; } = new(StringComparer.Ordinal);
        public HashSet<TypeSymbol> Interfaces { get; } = [];
    }

    private sealed class FunctionSymbol(FunctionSyntax syntax)
    {
        public FunctionSyntax Syntax { get; } = syntax;
        public bool Typed => Syntax.ReturnType is not null;
        public TypeSymbol? ReturnType { get; init; }
        public TypeSymbol?[] ParameterTypes { get; init; } = [];
        public Dictionary<string, SyntaxToken> Ports { get; } = new(StringComparer.Ordinal);
        public List<(SyntaxToken Site, FunctionSymbol Target)> Calls { get; } = [];
    }

    private sealed partial class Binding(ImmutableDictionary<int, SymbolInfo>.Builder? index)
    {
        // Only semantic queries need the index. All declarations are recorded before
        // any use in their scope, including calls to later functions and their ports.
        private void Define(SyntaxToken name, SymbolKind kind) =>
            index?.Add(name.Span.Start, new(name.Text, kind, name.Span));

        private void RecordUse(SyntaxToken use, SyntaxToken definition) =>
            index?.Add(use.Span.Start, index[definition.Span.Start]);

        private readonly Dictionary<string, TypeSymbol> types = new(StringComparer.Ordinal);
        private readonly Dictionary<string, FunctionSymbol> functions = new(StringComparer.Ordinal);
        private readonly ImmutableDictionary<string, TextSpan>.Builder? locations = index == null
            ? ImmutableDictionary.CreateBuilder<string, TextSpan>(StringComparer.Ordinal) : null;
        private readonly List<Diagnostic> diagnostics = [];

        private void Error(string code, SyntaxToken token, string message) =>
            diagnostics.Add(new(code, message, token.Span));

        private void Error(string code, ArgumentSyntax argument, string message) =>
            diagnostics.Add(new(code, message, argument is ReferenceSyntax ? argument.Name.Span : argument.Span));

        private static int? BuiltinArity(string op) => op switch
        {
            "fail" => 0,
            "read" or "check" or "opaque" => 1,
            "add" or "write" => 2,
            _ => null
        };

        private static bool Intrinsic(string name) => name is "int" or "value" || BuiltinArity(name) is not null;

        private void DeclareType(TypeDeclarationSyntax type)
        {
            var name = type.Name;
            Define(name, SymbolKind.Type);
            if (Intrinsic(name.Text) || name.Text is "type" or "var")
                Error("MS3034", name, $"'{name.Text}' is reserved and cannot be a type name.");
            if (!types.TryAdd(name.Text, new(name, type.Kind)))
                Error("MS3031", name, $"Duplicate type '{name.Text}'.");
            if (type.UnderlyingType is { Text: not "int" })
                Error("MS3032", type.UnderlyingType, $"Type '{name.Text}' must be backed by 'int'.");
        }

        private TypeSymbol? ResolveType(SyntaxToken token)
        {
            if (token.Text == "int") return TypeSymbol.Int;
            if (types.TryGetValue(token.Text, out var type))
            {
                RecordUse(token, type.Declaration!);
                return type;
            }
            Error("MS3033", token, $"Unknown type '{token.Text}'.");
            return null;
        }

        public BindResult Run(CompilationUnitSyntax root)
        {
            if (root.GiveContractDiagnostic() is { } issue)
                return new(null, ImmutableDictionary<string, TextSpan>.Empty, [issue]);
            // Keep duplicate bodies for diagnostics, but resolve calls to the first declaration.
            locations?["/functions"] = root.Span;
            foreach (var type in root.Types) DeclareType(type);
            BindFields(root.Types);
            bool typed = !root.Types.IsEmpty || root.Functions.FirstOrDefault()?.ReturnType is not null;
            var symbols = new List<FunctionSymbol>();
            foreach (var function in root.Functions)
            {
                if (typed != (function.ReturnType is not null))
                    Error("MS3030", function.ReturnType ?? function.Name,
                        "Typed declarations and 'fn' functions cannot share a file.");
                var symbol = new FunctionSymbol(function)
                {
                    ReturnType = function.ReturnType is { } result ? ResolveType(result) : null,
                    ParameterTypes = function.ParameterTypes.IsEmpty ? [] : function.ParameterTypes.Select(ResolveType).ToArray()
                };
                if (symbol.ReturnType?.Aggregate == true)
                    Error("MS3057", function.ReturnType!, "Return a scalar field. Whole record returns are not supported yet.");
                symbols.Add(symbol);
                if (symbol.Typed && (Intrinsic(function.Name.Text) || types.ContainsKey(function.Name.Text)))
                    Error("MS3034", function.Name, $"Function '{function.Name.Text}' conflicts with a type or built-in name.");
                Define(function.Name, SymbolKind.Function);
                if (!functions.TryAdd(function.Name.Text, symbol))
                    Error("MS3001", function.Name, $"Duplicate function '{function.Name.Text}'.");
                foreach (var port in function.Returns)
                {
                    Define(port.Name, SymbolKind.ResultPort);
                    if (!symbol.Ports.TryAdd(port.Name.Text, port.Name))
                        Error("MS3002", port.Name, $"Duplicate result port '{port.Name.Text}'.");
                }
            }

            if (!functions.TryGetValue("main", out var main))
                diagnostics.Add(new("MS3003", "Expected an entry function 'main'.", new(root.Span.Start, 0)));
            else if (main.Syntax.Parameters.Length != 0)
                Error("MS3004", main.Syntax.Parameters[0], "Entry function 'main' must have no parameters.");

            var definitions = new Function[symbols.Count];
            for (int i = 0; i < symbols.Count; i++)
                definitions[i] = new FunctionBinder(this, symbols[i]).Bind($"/functions/{i}");

            CheckRecursion();
            return new(diagnostics.Count == 0 ? new Source(definitions) : null,
                locations?.ToImmutable() ?? ImmutableDictionary<string, TextSpan>.Empty, [.. diagnostics.OrderBy(d => d.Span.Start)]);
        }

        // The call chain can be arbitrarily long before lowering checks its expansion budget.
        // Visit each definition once, including unused helpers, and report the closing call.
        private void CheckRecursion()
        {
            var visited = new HashSet<FunctionSymbol>();
            var active = new HashSet<FunctionSymbol>();
            var stack = new Stack<(FunctionSymbol Function, int Next)>();
            foreach (var start in functions.Values)
            {
                if (!visited.Add(start)) continue;
                active.Add(start);
                stack.Push((start, 0));
                while (stack.TryPop(out var frame))
                {
                    var (function, next) = frame;
                    if (next == function.Calls.Count)
                    {
                        active.Remove(function);
                        continue;
                    }
                    stack.Push((function, next + 1));
                    var (site, target) = function.Calls[next];
                    if (active.Contains(target))
                        Error("MS3015", site, $"Recursive call to '{site.Text}'.");
                    else if (visited.Add(target))
                    {
                        active.Add(target);
                        stack.Push((target, 0));
                    }
                }
            }
        }

        private sealed partial class FunctionBinder(Binding file, FunctionSymbol symbol)
        {
            // Each function and if arm owns a statement list. Regions inherit their
            // parent's scope. Keep scope membership separate from initialization so
            // even a reference into a later arm is diagnosed as a scope violation.
            private readonly record struct Local(SyntaxToken Name, StatementSyntax? Step,
                ImmutableArray<StatementSyntax> Scope, TypeSymbol? ParameterType = null);
            private readonly record struct Value(TypeSymbol? Type, FunctionSymbol? Target = null);
            private readonly record struct Operation(string Op, int? Arity, Value Result, bool Unwrap = false);
            private bool serialScope = symbol.Syntax.SerialKeyword != null;
            private readonly Dictionary<string, Local> declarations = new(StringComparer.Ordinal);
            private readonly HashSet<ImmutableArray<StatementSyntax>> activeScopes = [];
            private readonly Dictionary<StatementSyntax, Value> initialized = new(ReferenceEqualityComparer.Instance);

            // Symbol queries need declarations and uses only. Avoid building a
            // growing path for every enclosing scope when no map is requested.
            private string StepPath(string path, int position) =>
                file.locations == null ? string.Empty : $"{path}/{position}";

            private void CheckLocalName(SyntaxToken name)
            {
                if (symbol.Typed && (name.Text == "int" || file.types.ContainsKey(name.Text) ||
                    file.functions.ContainsKey(name.Text)))
                    file.Error("MS3035", name, $"'{name.Text}' shadows a type or function.");
            }

            public Function Bind(string path)
            {
                var function = symbol.Syntax;
                file.locations?[path] = function.Span;
                file.locations?[path + "/name"] = function.Name.Span;
                if (function.SerialKeyword is { } serial) file.locations?[path + "/serial"] = serial.Span;
                var parameters = new List<string>();
                for (int i = 0; i < function.Parameters.Length; i++)
                {
                    var parameter = function.Parameters[i];
                    file.Define(parameter, SymbolKind.Parameter);
                    CheckLocalName(parameter);
                    var type = symbol.Typed ? symbol.ParameterTypes[i] : TypeSymbol.Int;
                    if (!declarations.TryAdd(parameter.Text, new(parameter, null, function.Body, type)))
                        file.Error("MS3005", parameter, $"Duplicate parameter '{parameter.Text}'.");
                }

                Declare(function);
                // All user-defined names are known before creating any internal field names.
                for (int i = 0; i < function.Parameters.Length; i++)
                {
                    var token = function.Parameters[i];
                    var type = symbol.Typed ? symbol.ParameterTypes[i] : null;
                    if (type?.Aggregate == true)
                    {
                        foreach (var slot in Allocate(token, type)) AddParameter(slot, token);
                    }
                    else AddParameter(token.Text, token);
                }

                void AddParameter(string id, SyntaxToken token)
                {
                    file.locations?[$"{path}/parameters/{parameters.Count}"] = token.Span;
                    parameters.Add(id);
                }

                activeScopes.Add(function.Body);
                var body = Body(function.Body, path + "/body", function.Span).Run();
                var returns = new Dictionary<string, string>(StringComparer.Ordinal);
                if (function.ConditionalReturn is { } choice)
                {
                    var result = ConditionalReturn(choice, body, path + "/body", path + "/returns/result").Run();
                    body = result.Body;
                    returns.Add("result", result.Id);
                }
                else if (function.ScalarReturn != null || function.ReturnExpression != null)
                {
                    var result = BindReturn(function.ScalarReturn, function.ReturnExpression, body, path + "/body",
                        path + "/returns/result", "__result", $"Return from '{function.Name.Text}'");
                    body = result.Body;
                    returns.Add("result", result.Id);
                }
                else
                {
                    foreach (var port in function.Returns)
                        returns.TryAdd(port.Name.Text, Reference(port.Value, $"{path}/returns/{port.Name.Text}").Name);
                }
                return new(function.Name.Text, parameters.ToArray(), body, returns) { Serial = function.SerialKeyword is not null };
            }

            // Regions share the parent scope. Arms get their own scope even
            // when inactive. Visit declarations in the same order as their uses.
            private void Declare(FunctionSyntax function)
            {
                var pending = new Stack<(SyntaxNode Node, ImmutableArray<StatementSyntax> Scope)>();
                if (function.ConditionalReturn is { } choice) pending.Push((choice, default));
                Push(function.Body, function.Body);
                while (pending.TryPop(out var item))
                {
                    var (node, scope) = item;
                    if (node is ConditionalReturnSyntax branch)
                    {
                        pending.Push((branch.Else, branch.Else.Body));
                        pending.Push((branch.Then, branch.Then.Body));
                        continue;
                    }
                    if (node is ReturnArmSyntax arm)
                    {
                        if (arm.ConditionalReturn is { } nested) pending.Push((nested, default));
                        Push(arm.Body, scope);
                        continue;
                    }
                    var statement = (StatementSyntax)node;
                    file.Define(statement.Name, statement is LetSyntax ? SymbolKind.Local : SymbolKind.Block);
                    CheckLocalName(statement.Name);
                    if (!declarations.TryAdd(statement.Name.Text, new(statement.Name, statement, scope)))
                        file.Error("MS3006", statement.Name, $"Duplicate step or parameter '{statement.Name.Text}'.");
                    if (statement is RegionSyntax region) Push(region.Body, scope);
                    else if (statement is IfSyntax named)
                    {
                        if (named.Else is { } other) Push(other, other);
                        Push(named.Body, named.Body);
                    }
                }

                void Push(ImmutableArray<StatementSyntax> statements, ImmutableArray<StatementSyntax> scope)
                {
                    for (int i = statements.Length - 1; i >= 0; i--) pending.Push((statements[i], scope));
                }
            }

            private async Traversal<Step[]> Arm(ImmutableArray<StatementSyntax> statements, string path, TextSpan owner)
            {
                bool added = activeScopes.Add(statements);
                var body = await Body(statements, path, owner);
                if (added) activeScopes.Remove(statements);
                return body;
            }

            private async Traversal<Step[]> Body(ImmutableArray<StatementSyntax> statements, string path, TextSpan owner)
            {
                file.locations?[path] = owner;
                var steps = new List<Step>(statements.Length);
                foreach (var statement in statements)
                {
                    // A computed guard occupies a sibling before the named if.
                    // Assign the statement's path only after binding that sibling.
                    string? predicate = statement is IfSyntax branch
                        ? BindNamedCondition(branch.Condition, steps, path) : null;
                    string id = statement.Name.Text;
                    string at = StepPath(path, steps.Count);
                    file.locations?[at] = statement.Span;
                    file.locations?[at + "/id"] = statement.Name.Span;
                    switch (statement)
                    {
                        case LetSyntax let:
                            var (step, value) = Expression(let.Name, let.Expression, at).Run();
                            initialized[let] = value;
                            steps.Add(step);
                            break;
                        case RegionSyntax region:
                            bool outer = serialScope;
                            serialScope |= region.Keyword.Kind == TokenKind.Serial;
                            steps.Add(new(id, region.Keyword.Text, Body: await Body(region.Body, at + "/body", region.Span)));
                            serialScope = outer;
                            break;
                        case IfSyntax named:
                            file.locations?[at + "/args/0"] = named.Condition.Span;
                            var then = await Arm(named.Body, at + "/body", named.Span);
                            var otherwise = named.Else is { } other ? await Arm(other, at + "/else", named.Span) : null;
                            steps.Add(new(id, "if", [predicate!], Body: then, Else: otherwise));
                            break;
                        default:
                            throw new ArgumentException("Unexpected statement syntax.", nameof(statements));
                    }
                }
                return steps.ToArray();
            }

            private void RequireType(ArgumentSyntax reference, TypeSymbol? actual, TypeSymbol? expected, string context)
            {
                if (actual is not null && expected is not null && actual != expected)
                    file.Error("MS3040", reference, $"{context} expects '{expected.Name}', got '{actual.Name}'.");
            }

            private Operation ResolveInvocation(InvocationSyntax invocation)
            {
                var name = invocation.Name;
                bool typed = symbol.Typed;
                if (invocation.IsCall || typed)
                {
                    if (file.functions.TryGetValue(name.Text, out var target))
                    {
                        file.RecordUse(name, target.Syntax.Name);
                        symbol.Calls.Add((name, target));
                        return new("call", target.Syntax.Parameters.Length, new(target.ReturnType, target));
                    }
                    if (invocation.IsCall)
                    {
                        file.Error("MS3010", name, $"Unknown function '{name.Text}'.");
                        return new("call", null, default);
                    }
                    if (file.types.TryGetValue(name.Text, out var type))
                    {
                        file.RecordUse(name, type.Declaration!);
                        if (type.Aggregate)
                        {
                            if (type.Kind != DeclarationKind.Record)
                                file.Error("MS3055", name, $"Construct a record instead of '{type.Name}'.");
                            return new("record", type.Fields.Count, new(type));
                        }
                        return new("copy", 1, new(type));
                    }
                }

                bool unwrap = typed && name.Text == "value";
                var arity = unwrap ? 1 : BuiltinArity(name.Text);
                if (arity is null)
                {
                    if (file.functions.ContainsKey(name.Text))
                        file.Error("MS3012", name, $"Use 'call' to invoke function '{name.Text}'.");
                    else
                        file.Error("MS3011", name, $"Unknown operation '{name.Text}'.");
                    return new(name.Text, null, default);
                }

                // Allow parameters named 'value' when the operation is not used in their scope.
                if (typed && declarations.TryGetValue(name.Text, out var local) && activeScopes.Contains(local.Scope))
                    file.Error("MS3035", name, $"'{name.Text}' is both a local name and a built-in operation.");
                return new(unwrap ? "copy" : name.Text, arity, new(TypeSymbol.Int), unwrap);
            }

            private Step Constant(string id, IntegerSyntax literal, string at)
            {
                file.locations?[at + "/value"] = literal.Span;
                var digits = literal.Number.Text;
                if (!int.TryParse(literal.Minus is null ? digits : "-" + digits,
                    NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int value))
                    file.Error("MS3016", literal.Number, "Integer literal is outside the signed 32-bit range.");
                return new(id, "const", Value: value);
            }

            private async Traversal<(Step Step, Value Result)> Expression(SyntaxToken binding, ExpressionSyntax expression, string at)
            {
                string id = binding.Text;
                var inner = Ungroup(expression);
                if (inner is ConditionalExpressionSyntax choice)
                    return await ValueChoice(binding, choice, at);
                if (inner is BinaryExpressionSyntax or UnaryExpressionSyntax)
                    return await Computation(binding, expression, at);
                if (inner is ReferenceExpressionSyntax alias)
                {
                    var source = Reference(alias.Reference, at + "/args/0");
                    if (source.Type?.Aggregate == true)
                        file.Error("MS3059", alias.Reference.Name, "Copy a scalar field instead of a whole record.");
                    return (new(id, "copy", [source.Name]), new(source.Type));
                }
                if (inner is IntegerSyntax literal)
                    return (Constant(id, literal, at), new(TypeSymbol.Int));

                if (inner is TextLiteralSyntax text)
                {
                    file.Error("MS3060", text.Token, "Quoted text requires Give v3. Create an adjacent .gv.json project.");
                    return (new(id, "const", Value: 0), default);
                }
                if (inner is FieldExpressionSyntax field)
                {
                    file.Error("MS3059", field.Field, "Bind the receiver to a record variable in Flow.");
                    return (new(id, "const", Value: 0), default);
                }
                if (inner is not InvocationSyntax invocation)
                {
                    file.diagnostics.Add(new("MS3060", "This expression requires Give v3.", inner.Span));
                    return (new(id, "const", Value: 0), default);
                }
                return invocation.Arguments.All(a => Plain(a) != null)
                    ? Call(binding, invocation, at)
                    : await Computation(binding, invocation, at);
            }

            private static ReferenceSyntax? Plain(ArgumentSyntax item) => item is ComputedArgumentSyntax argument
                ? (Ungroup(argument.Expression) as ReferenceExpressionSyntax)?.Reference : (ReferenceSyntax)item;

            private (string Name, TypeSymbol? Type) Argument(ArgumentSyntax item, string path,
                (string Name, TypeSymbol? Type)[]? computed, int position)
            {
                file.locations?[path] = item.Span;
                return Plain(item) is { } alias ? Reference(alias) : computed![position];
            }

            private (Step Step, Value Result) Call(SyntaxToken binding, InvocationSyntax invocation, string at,
                (string Name, TypeSymbol? Type)[]? computed = null)
            {
                string id = binding.Text;
                var name = invocation.Name;
                var (op, arity, result, unwrap) = ResolveInvocation(invocation);
                file.locations?[at + (op == "call" ? "/function" : "/op")] = name.Span;
                var args = invocation.Arguments;
                if (arity is int expected && args.Length != expected)
                    file.Error("MS3013", name, $"'{name.Text}' expects {expected} argument(s), got {args.Length}.");

                string? resource = null;
                if (op is "read" or "write" && args.Length > 0)
                    resource = BindResource(op, args[0], at + "/resource");
                int first = resource is null ? 0 : 1;
                if (result.Target is null && result.Type is { Aggregate: true } recordType)
                    return Construct(binding, recordType, args, at, computed);
                var inputs = new List<string>();
                for (int i = 0; i < args.Length - first; i++)
                {
                    var argument = args[first + i];
                    var input = Argument(argument, $"{at}/args/{inputs.Count}", computed, first + i);
                    if (result.Target is { Typed: true } callee && i < callee.ParameterTypes.Length &&
                        callee.ParameterTypes[i] is { Aggregate: true } view)
                    {
                        Project(argument, input.Type, view, inputs, at, $"Argument {i + 1} of '{name.Text}'");
                        continue;
                    }
                    inputs.Add(input.Name);
                    if (!symbol.Typed || arity is null || i + first >= arity) continue;
                    if (unwrap)
                    {
                        if (input.Type == TypeSymbol.Int || input.Type?.Aggregate == true)
                            file.Error("MS3041", argument, $"'value' requires a nominal type, got '{input.Type.Name}'.");
                    }
                    else
                    {
                        var required = result.Target is { Typed: true } target ? target.ParameterTypes[i] : TypeSymbol.Int;
                        RequireType(argument, input.Type, required, $"Argument {first + i + 1} of '{name.Text}'");
                    }
                }
                return (new(id, op, inputs.Count == 0 ? null : inputs.ToArray(), Resource: resource,
                    Function: op == "call" ? name.Text : null), result);
            }

            // Only the first argument of a resource operation has this meaning.
            // Neither token names a source symbol, even when a record has the same spelling.
            private string BindResource(string op, ArgumentSyntax argument, string path)
            {
                if (argument is ComputedArgumentSyntax)
                    file.Error("MS3014", argument, $"'{op}' requires a literal resource name.");
                if (argument.Port is { } member)
                {
                    string qualifier = op == "read" ? "input" : "output";
                    if (symbol.Typed && argument.Name.Text == qualifier)
                    {
                        file.locations?[path] = member.Span;
                        return member.Text;
                    }
                    file.Error("MS3014", member, symbol.Typed
                        ? $"'{op}' expects a resource name or '{qualifier}.{member.Text}'."
                        : $"'{op}' requires an unqualified resource name.");
                }

                file.locations?[path] = argument.Span;
                return argument.Name.Text;
            }

            private (string Name, TypeSymbol? Type) Reference(ReferenceSyntax reference, string? path = null)
            {
                if (path != null) file.locations?[path] = reference.Span;
                var name = reference.Name;
                var port = reference.Port;
                string id = name.Text;
                if (!declarations.TryGetValue(id, out var declaration))
                    file.Error("MS3020", name, $"Unknown binding '{id}'.");
                else if (!activeScopes.Contains(declaration.Scope))
                    file.Error("MS3023", name, $"Binding '{id}' is private to a different branch.");
                else if (declaration.Step is RegionSyntax or IfSyntax)
                    file.Error("MS3021", name, $"Block '{id}' does not produce a value.");
                else if (declaration.Step is not null && !initialized.ContainsKey(declaration.Step))
                    file.Error("MS3022", name, $"Cannot use '{id}' before its declaration is complete.");
                else
                {
                    file.RecordUse(name, declaration.Name);
                    var value = declaration.Step is null ? new Value(declaration.ParameterType) : initialized[declaration.Step];
                    if (symbol.Typed)
                    {
                        if (port is not null && value.Type?.Aggregate == true)
                        {
                            if (!value.Type.ByName.TryGetValue(port.Text, out var field))
                                file.Error("MS3056", port, $"'{value.Type.Name}' has no field '{port.Text}'.");
                            else if (slots.TryGetValue(declaration.Name.Span.Start, out var names))
                            {
                                file.RecordUse(port, field.Name);
                                return (names[field.Index], field.Type);
                            }
                            return (id, null);
                        }
                        // The synthetic port is an implementation detail of the v0 DTO.
                        if (port is not null)
                            file.Error("MS3042", port, $"Typed value '{id}' must be used without a result port.");
                        else
                            return (value.Target is null ? id : $"{id}.result", value.Type);
                    }
                    else
                        CheckResult(reference, value);
                }
                return (port is null ? id : $"{id}.{port.Text}", null);
            }

            private void CheckResult(ReferenceSyntax reference, Value value)
            {
                var name = reference.Name;
                var port = reference.Port;
                // Do not guess the result shape of an unresolved operation or function.
                if (value.Target is { } target)
                {
                    if (port is null)
                        file.Error("MS3024", name, target.Ports.Count == 0
                            ? $"Call '{name.Text}' has no result ports."
                            : $"Call '{name.Text}' requires a named result port.");
                    else if (target.Ports.TryGetValue(port.Text, out var definition))
                        file.RecordUse(port, definition);
                    else
                        file.Error("MS3025", port, $"Function '{target.Syntax.Name.Text}' has no result port '{port.Text}'.");
                }
                else if (port is not null && value.Type is not null)
                    file.Error("MS3026", port, $"Value '{name.Text}' has no result ports.");
            }
        }
    }
}
