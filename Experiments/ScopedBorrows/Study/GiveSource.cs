// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using Give.ScopedTrial;
using Monad.Compiler;

namespace ScopedStudy;

// An opt-in adapter over Give's parser. Only "scoped record" is new spelling.
// No trial flag or relaxed rule enters the production compiler.
internal sealed class GiveSource
{
    private readonly Dictionary<string, Product> products = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FunctionSyntax> functions = new(StringComparer.Ordinal);
    private readonly Dictionary<(string, string), int> bindings = [];
    private readonly List<Rule> rules = [];
    private int nextLocal;
    internal ScopeModule Module { get; }

    private sealed record Slot(int Id, string Type);
    private sealed record Local(Rule Rule, Slot[] Captures);

    internal GiveSource(string text)
    {
        var source = new SourceText(text);
        InvalidDataException At(TextSpan span, string reason)
        {
            var (line, column) = source.GetLinePosition(span.Start);
            return new($"Scoped study ({line + 1},{column + 1}): {reason}");
        }

        var markers = new HashSet<int>();
        var tokens = SyntaxTree.ParseGiveText(source).Tokens;
        if (tokens[0].Text != "namespace")
            throw At(tokens[0].Span, "Expected a namespace for a private callback set.");
        var masked = text.ToCharArray();
        for (int i = 0; i + 1 < tokens.Length; i++)
        {
            var t = tokens[i];
            if (t.Text == "scoped" && tokens[i + 1].Text == "record")
            {
                markers.Add(tokens[i + 1].Span.Start);
                Array.Fill(masked, ' ', t.Span.Start, t.Span.Length);
            }
            if (t.Text is "public" or "internal" or "import" or "host" or "extern" ||
                t.Text is "read" or "ordered" && tokens[i - 1].Kind == TokenKind.Semicolon)
                throw At(t.Span, "Only private synchronous definitions participate in the study.");
        }
        var tree = SyntaxTree.ParseGiveText(new SourceText(new string(masked)));
        if (!tree.Diagnostics.IsEmpty) throw At(tree.Diagnostics[0].Span, tree.Diagnostics[0].Message);
        foreach (var type in tree.Root.Types)
        {
            bool scoped = markers.Remove(type.Span.Start);
            if (type.Kind != DeclarationKind.Record || type.Requirements.Length > 1 || !type.Members.IsEmpty ||
                !type.Operations.IsEmpty || !type.Methods.IsEmpty || !type.Overrides.IsEmpty ||
                !type.Interfaces.IsEmpty || type.BaseType != null || !products.TryAdd(type.Name.Text, new(
                    type.Name.Text, scoped, [.. type.Fields.Select(f => new Member(f.Name.Text, f.Type.Text))],
                    type.Requirements.FirstOrDefault()?.Text)))
                throw At(type.Span, "Expected a distinct plain record and at most one validator.");
        }
        if (markers.Count != 0) throw new InvalidDataException("Unmatched scoped marker.");
        foreach (var fn in tree.Root.Functions)
            if (fn.ReturnType == null || fn.ParameterTypes.Length != fn.Parameters.Length ||
                fn.Requires != null || fn.Ensures != null || fn.SerialKeyword != null || fn.ConstantKeyword != null ||
                !functions.TryAdd(fn.Name.Text, fn))
                throw At(fn.Span, "Expected a private typed helper with a simple return expression.");
        foreach (var fn in functions.Values) Bind(fn);
        Module = new(products.Values, rules);

        void Bind(FunctionSyntax fn)
        {
            var code = new List<Instruction>();
            var values = new Dictionary<string, Slot>(StringComparer.Ordinal);
            var locals = new Dictionary<string, Local>(StringComparer.Ordinal);
            string owner = fn.Name.Text;
            int arity = fn.Parameters.Length;
            for (int i = 0; i < fn.Parameters.Length; i++)
                Define(fn.Parameters[i], new(i + 1, fn.ParameterTypes[i].Text));
            foreach (var statement in fn.Body)
            {
                if (statement is not LetSyntax let)
                    throw At(statement.Span, "The adapter accepts immutable bindings before the return.");
                if (let.Expression is LambdaSyntax lambda) BindLocal(let.Name, lambda);
                else Define(let.Name, Expr(let.Expression));
            }
            var result = fn.ReturnExpression != null ? Expr(fn.ReturnExpression) :
                fn.ScalarReturn != null ? Reference(fn.ScalarReturn) : throw At(fn.Span, "Expected one return expression.");
            rules.Add(new(owner, [.. fn.ParameterTypes.Select(t => t.Text)], fn.ReturnType!.Text, [.. code], result.Id));

            void Free(SyntaxToken name)
            {
                if (values.ContainsKey(name.Text) || locals.ContainsKey(name.Text) ||
                    functions.ContainsKey(name.Text) || products.ContainsKey(name.Text))
                    throw At(name.Span, $"Repeated or hidden name {name.Text}.");
            }

            void Define(SyntaxToken name, Slot slot)
            {
                Free(name);
                values.Add(name.Text, slot);
                bindings.Add((owner, name.Text), slot.Id);
            }

            void BindLocal(SyntaxToken name, LambdaSyntax lambda)
            {
                Free(name);
                if (lambda.Expression is not { } body || lambda.Parameters.Length != lambda.ParameterTypes.Length)
                    throw At(name.Span, "Expected a typed, nonescaping expression function.");
                var free = body.DescendantNodes().Prepend(body).OfType<ReferenceSyntax>().Select(r => r.Name.Text)
                    .Where(values.ContainsKey).Distinct(StringComparer.Ordinal).ToArray();
                foreach (var param in lambda.Parameters) Free(param);
                var captures = free.Select(n => values[n]).ToArray();
                var callers = (values, code, arity, locals);
                locals = new(StringComparer.Ordinal);
                values = new(StringComparer.Ordinal);
                code = [];
                arity = lambda.Parameters.Length + captures.Length;
                for (int i = 0; i < lambda.Parameters.Length; i++)
                    if (!values.TryAdd(lambda.Parameters[i].Text, new(i + 1, lambda.ParameterTypes[i].Text)))
                        throw At(name.Span, "Repeated lambda parameter.");
                for (int i = 0; i < free.Length; i++)
                    values.Add(free[i], new(lambda.Parameters.Length + i + 1, captures[i].Type));
                var output = Expr(body);
                string generated;
                do { generated = "__Local" + nextLocal++.ToString(CultureInfo.InvariantCulture); }
                while (functions.ContainsKey(generated) || products.ContainsKey(generated));
                var rule = new Rule(generated, [.. lambda.ParameterTypes.Select(t => t.Text),
                    .. captures.Select(c => c.Type)], output.Type, [.. code], output.Id);
                rules.Add(rule);
                (values, code, arity, locals) = callers;
                locals.Add(name.Text, new(rule, captures));
            }

            Slot Emit(string op, string type, Slot[] args, int? literal = null)
            {
                code.Add(new(op, [.. args.Select(a => a.Id)], literal));
                return new(arity + code.Count, type);
            }
            Slot Field(Slot instance, SyntaxToken name)
            {
                if (!products.TryGetValue(instance.Type, out var layout) ||
                    layout.Fields.FirstOrDefault(f => f.Name == name.Text) is not { } property)
                    throw At(name.Span, $"Unknown field {name.Text} on {instance.Type}.");
                return Emit("field." + name.Text, property.Type, [instance]);
            }
            Slot Reference(ReferenceSyntax r)
            {
                if (!values.TryGetValue(r.Name.Text, out var value))
                    throw At(r.Span, $"Expected a bound value, got {r.Name.Text}.");
                return r.Port == null ? value : Field(value, r.Port);
            }
            Slot Argument(ArgumentSyntax a) =>
                a is ComputedArgumentSyntax c ? Expr(c.Expression) : Reference((ReferenceSyntax)a);
            Slot Expr(ExpressionSyntax expression)
            {
                switch (expression)
                {
                    case ReferenceExpressionSyntax r: return Reference(r.Reference);
                    case FieldExpressionSyntax f: return Field(Expr(f.Receiver), f.Field);
                    case ParenthesizedExpressionSyntax g: return Expr(g.Expression);
                    case IntegerSyntax n when int.TryParse((n.Minus == null ? "" : "-") + n.Number.Text,
                        NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int number):
                        return Emit("Const", "int", [], number);
                    case BinaryExpressionSyntax binary:
                        var (op, kind) = binary.Operator.Text switch
                        {
                            "+" => ("Add", "int"), "-" => ("Sub", "int"), "*" => ("Mul", "int"),
                            "/" => ("Div", "int"), "<" => ("Less", "bool"), ">" => ("Greater", "bool"),
                            "==" => ("Same", "bool"), _ => throw At(binary.Operator.Span, "Unknown trial operator.")
                        };
                        return Emit(op, kind, [Expr(binary.Left), Expr(binary.Right)]);
                    case ConditionalExpressionSyntax { Condition: { Less: null, TestType: null } } choice:
                        var predicate = Argument(choice.Condition.Left);
                        var yes = Expr(choice.Then);
                        return Emit("Select", yes.Type, [predicate, yes, Expr(choice.Else)]);
                    case InvocationSyntax { IsMember: false, IsCall: false } call:
                        string key = call.Name.Text;
                        var args = call.Arguments.Select(Argument).ToArray();
                        if (locals.TryGetValue(key, out var local))
                            return Emit("call." + local.Rule.Name, local.Rule.Output, [.. args, .. local.Captures]);
                        if (products.ContainsKey(key)) return Emit("new." + key, key, args);
                        if (functions.TryGetValue(key, out var target))
                            return Emit("call." + key, target.ReturnType!.Text, args);
                        string type = key switch
                        {
                            "Slice" => "view", "ByteAt" or "ByteCount" => "int", "Retain" => "bytes",
                            "Require" when args.Length == 2 => args[1].Type,
                            _ => throw At(call.Span, $"Unsupported trial operation {key}.")
                        };
                        return Emit(key, type, args);
                    default: throw At(expression.Span, "Expression outside the synchronous borrow study.");
                }
            }
        }
    }

    internal int Resolve(string rule, string local) => bindings.TryGetValue((rule, local), out var slot)
        ? slot : throw new InvalidDataException($"No local value {rule}.{local}.");
}
