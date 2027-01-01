// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Monad.Compiler;

/// <summary>Type-check the entire text profile before expanding main into a bounded slot plan.</summary>
public static class TextCompiler
{
    // The text plan emitter supports at most 256 primitive operations.
    private const int MaxSteps = 256;

    public static TextAnalysis Analyze(SyntaxTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        if (!tree.Diagnostics.IsEmpty) return new(null, tree.Diagnostics);

        // The lexer permits arbitrary trivia. Even a comment must survive a
        // strict UTF-8 round trip when the source is packaged with the plan.
        var text = tree.SourceText.Text;
        for (int i = 0; i < text.Length; i++)
        {
            if (!char.IsSurrogate(text[i])) continue;
            if (!char.IsSurrogatePair(text, i))
                return new(null, [new("MS5114", "Unpaired surrogate in source.", new(i, 1))]);
            i++;
        }
        if (tree.Root.GiveContractDiagnostic() is { } issue) return new(null, [issue]);
        return new Analysis().Run(tree.Root);
    }

    private readonly record struct Value(int Slot, TextKind? Kind);
    private sealed record Call(InvocationSyntax Syntax, Definition? Helper, int[] Inputs);

    private sealed class Definition(FunctionSyntax syntax, TextKind? result, TextKind?[] parameters)
    {
        public FunctionSyntax Syntax => syntax;
        public TextKind? Result => result;
        public TextKind?[] Parameters => parameters;
        public List<Call> Calls { get; } = [];
        public int Output { get; set; }
        public bool Visited { get; set; }
        public bool Active { get; set; }
        public int? Steps { get; set; }
        public int ForwardedParameter { get; set; }
    }

    private sealed class Analysis
    {
        private readonly Dictionary<string, Definition> functions = new(StringComparer.Ordinal);
        private readonly List<Diagnostic> errors = [];

        private void Error(string code, TextSpan span, string message) => errors.Add(new(code, message, span));

        public TextAnalysis Run(CompilationUnitSyntax root)
        {
            foreach (var type in root.Types)
                Error("MS5100", type.Name.Span, "Type declarations are not supported in the text profile.");

            var definitions = new List<Definition>();
            foreach (var fn in root.Functions)
            {
                if (fn.SerialKeyword is { } serial)
                    Error("MS5100", serial.Span, "Text functions cannot be serial.");
                if (fn.ReturnType == null)
                {
                    Error("MS5100", fn.Name.Span, "Text functions require typed signatures.");
                    continue;
                }

                string name = fn.Name.Text;
                if (name is "text" or "bytes" or "lines" or "int" or "add" or "check" or "opaque"
                    or "fail" or "read" or "write" or "value" || TextCatalog.Find(name) != null)
                    Error("MS5103", fn.Name.Span, $"Reserved function name '{name}'.");

                var definition = new Definition(fn, TypeOf(fn.ReturnType), fn.ParameterTypes.Select(TypeOf).ToArray());
                definitions.Add(definition);
                if (!functions.TryAdd(name, definition))
                    Error("MS5103", fn.Name.Span, $"Duplicate function '{name}'.");
            }

            if (!functions.TryGetValue("main", out var main) || main.Result != TextKind.Text ||
                main.Parameters is not [TextKind.Text])
                Error("MS5102", main?.Syntax.Name.Span ?? new(0, 0),
                    "Expected text main with one text parameter.");

            foreach (var definition in definitions) Bind(definition);
            CheckExpansion(definitions);
            if (errors.Count > 0) return new(null, [.. errors.OrderBy(e => e.Span.Start)]);

            var steps = ImmutableArray.CreateBuilder<TextStep>();
            int result = Expand(main!, [0], steps).Run();
            return new(new(steps.ToImmutable(), result), []);
        }

        private TextKind? TypeOf(SyntaxToken token)
        {
            switch (token.Text)
            {
                case "text": return TextKind.Text;
                case "bytes": return TextKind.Bytes;
                case "lines": return TextKind.Lines;
                default:
                    Error("MS5101", token.Span, $"Unknown type '{token.Text}'. Expected text, bytes or lines.");
                    return null;
            }
        }

        private void Bind(Definition function)
        {
            var fn = function.Syntax;
            var locals = new Dictionary<string, Value>(StringComparer.Ordinal);
            for (int i = 0; i < fn.Parameters.Length; i++)
                Declare(fn.Parameters[i], new(i, function.Parameters[i]));

            foreach (var statement in fn.Body)
            {
                if (statement is not LetSyntax let)
                {
                    Error("MS5100", statement.Name.Span, "Only var bindings are supported in text functions.");
                    continue;
                }
                Declare(let.Name, Expression(let.Expression).Run());
            }

            if (fn.ConditionalReturn is { } choice)
                Error("MS5100", choice.Span, "Text functions cannot branch.");
            else
            {
                // Bind return calls just like initializers. The return already owns
                // a binding, so it needs neither a synthetic local nor a second call.
                var output = fn.ScalarReturn is { } reference ? Resolve(reference) : Expression(fn.ReturnExpression!).Run();
                function.Output = output.Slot;
                if (output.Kind is { } actual && function.Result is { } expected && actual != expected)
                    Error("MS5109", fn.ScalarReturn?.Span ?? fn.ReturnExpression!.Span,
                        $"Expected {Name(expected)} return value, got {Name(actual)}.");
            }

            async Traversal<Value> Expression(ExpressionSyntax expression)
            {
                while (expression is ParenthesizedExpressionSyntax group) expression = group.Expression;
                if (expression is ReferenceExpressionSyntax alias) return Resolve(alias.Reference);
                if (expression is InvocationSyntax { IsCall: false } call) return await BindCall(call);
                Error("MS5100", expression.Span, "Expected a text operation, helper call or variable.");
                return default;
            }

            void Declare(SyntaxToken token, Value value)
            {
                string name = token.Text;
                if (name == "int" || functions.ContainsKey(name) || TextCatalog.Find(name) != null)
                    Error("MS5104", token.Span, $"Reserved or conflicting variable name '{name}'.");
                if (!locals.TryAdd(name, value))
                    Error("MS5104", token.Span, $"Duplicate parameter or variable '{name}'.");
            }

            Value Resolve(ReferenceSyntax item)
            {
                if (item.Port is { } member)
                    Error("MS5100", member.Span, "Text variables have no members.");
                if (!locals.TryGetValue(item.Name.Text, out var value))
                    Error("MS5105", item.Name.Span, $"Unknown or not yet declared variable '{item.Name.Text}'.");
                return value;
            }

            async Traversal<Value> Argument(ArgumentSyntax item) => item is ComputedArgumentSyntax computed
                ? await Expression(computed.Expression) : Resolve((ReferenceSyntax)item);

            async Traversal<Value> BindCall(InvocationSyntax call)
            {
                string name = call.Name.Text;
                var op = TextCatalog.Find(name);
                functions.TryGetValue(name, out var helper);
                if (op == null && helper == null)
                {
                    Error("MS5106", call.Name.Span, $"Unknown text operation or helper '{name}'.");
                    foreach (var argument in call.Arguments) await Argument(argument);
                    return default;
                }

                int arity = helper?.Parameters.Length ?? (op!.Right == null ? 1 : 2);
                if (call.Arguments.Length != arity)
                    Error("MS5107", call.Name.Span, $"'{name}' expects {arity} argument(s), got {call.Arguments.Length}.");
                var inputs = new int[call.Arguments.Length];
                for (int i = 0; i < inputs.Length; i++)
                {
                    var argument = call.Arguments[i];
                    var input = await Argument(argument);
                    inputs[i] = input.Slot;
                    if (i >= arity) continue;
                    var expected = helper != null ? helper.Parameters[i] : i == 0 ? op!.Left : op!.Right;
                    if (expected != null && input.Kind is { } actual && actual != expected)
                        Error("MS5108", argument.Span,
                            $"Argument {i + 1} of '{name}' expects {Name(expected.Value)}, got {Name(actual)}.");
                }
                int slot = fn.Parameters.Length + function.Calls.Count;
                function.Calls.Add(new(call, helper, inputs));
                return new(slot, op?.Result ?? helper?.Result);
            }
        }

        private static string Name(TextKind kind) => kind.ToString().ToLowerInvariant();

        // Include unreachable definitions and count primitive operations at
        // every call site. A back edge is a cycle, a completed helper is reusable.
        private void CheckExpansion(List<Definition> definitions)
        {
            var stack = new Stack<(Definition Function, int Next)>();
            foreach (var root in definitions)
            {
                if (root.Visited) continue;
                stack.Push((root, 0));
                while (stack.TryPop(out var frame))
                {
                    var (fn, next) = frame;
                    fn.Active = true;
                    if (next == fn.Calls.Count)
                    {
                        Measure(fn);
                        fn.Active = false;
                        fn.Visited = true;
                        continue;
                    }

                    stack.Push((fn, next + 1));
                    var call = fn.Calls[next];
                    if (call.Helper is not { } child || child.Visited) continue;
                    if (child.Active)
                        Error("MS5110", call.Syntax.Name.Span, $"Recursive call to '{call.Syntax.Name.Text}'.");
                    else stack.Push((child, 0));
                }
            }
        }

        private void Measure(Definition fn)
        {
            int steps = 0;
            foreach (var call in fn.Calls)
            {
                if (call.Helper is { Steps: null }) return;
                steps += call.Helper?.Steps ?? 1;
                if (steps <= MaxSteps) continue;
                Error("MS5111", call.Syntax.Name.Span, $"Text expansion exceeds {MaxSteps} operations.");
                return;
            }
            fn.Steps = steps;
            if (steps != 0 || errors.Count != 0) return;

            // Every zero-operation helper is a projection. Follow its return
            // through earlier calls once so even a doubling chain of aliases
            // can be substituted in constant time at each use.
            int slot = fn.Output;
            while (slot >= fn.Parameters.Length)
            {
                var call = fn.Calls[slot - fn.Parameters.Length];
                slot = call.Inputs[call.Helper!.ForwardedParameter];
            }
            fn.ForwardedParameter = slot;
        }
    }

    // Only validated calls reach this pass. A helper with any primitive
    // operations still emits all of them, even if it returns a parameter.
    private static async Traversal<int> Expand(Definition fn, int[] parameters, ImmutableArray<TextStep>.Builder steps)
    {
        var slots = new int[parameters.Length + fn.Calls.Count];
        parameters.CopyTo(slots, 0);
        int next = parameters.Length;
        foreach (var call in fn.Calls)
        {
            if (call.Helper is { } child)
                slots[next++] = child.Steps == 0
                    ? slots[call.Inputs[child.ForwardedParameter]]
                    : await Expand(child, Array.ConvertAll(call.Inputs, i => slots[i]), steps);
            else
            {
                int left = slots[call.Inputs[0]];
                int? right = call.Inputs.Length == 2 ? slots[call.Inputs[1]] : null;
                steps.Add(new(call.Syntax.Name.Text, left, right, call.Syntax.Span));
                slots[next++] = steps.Count;
            }
        }
        return slots[fn.Output];
    }
}
