// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public static partial class Binder
{
    private sealed partial class Binding
    {
        private sealed partial class FunctionBinder
        {
            private static ExpressionSyntax Ungroup(ExpressionSyntax expression)
            {
                while (expression is ParenthesizedExpressionSyntax group)
                    expression = group.Expression;
                return expression;
            }

            // A single sequence across regions and both arms, separate from the
            // __field and choice prefixes. All user declarations are already known.
            private int nextExpressionId;

            private string ExpressionId()
            {
                string id;
                do { id = $"__expr{nextExpressionId++}"; } while (declarations.ContainsKey(id));
                return id;
            }

            // One sibling in an enclosing serial body. Arithmetic and argument
            // computations share a flat region with their consumer. Only value
            // edges constrain evaluation. Choices still own their guarded arms.
            private async Traversal<(Step Step, Value Result)> Computation(SyntaxToken binding,
                ExpressionSyntax expression, string path)
            {
                var steps = new List<Step>();
                string region = ExpressionId();
                string body = path + "/body";
                file.locations?[body] = expression.Span;
                var result = await Emit(expression, binding);
                return (new(region, "par", Body: steps.ToArray()), result.Value);

                // Resolve children in source order before assigning their parent's
                // step index. Keep computed arguments per occurrence, even when
                // a constructed syntax tree reuses an argument node.
                async Traversal<(string Name, Value Value)> Emit(ExpressionSyntax term, SyntaxToken? destination = null)
                {
                    var inner = Ungroup(term);
                    if (inner is ReferenceExpressionSyntax operand)
                    {
                        var input = Reference(operand.Reference);
                        return (input.Name, new(input.Type));
                    }

                    var token = destination ?? new SyntaxToken(TokenKind.Identifier, ExpressionId(), term.Span, []);
                    string id = token.Text;
                    if (inner is UnaryExpressionSyntax unary)
                    {
                        file.Error("MS3060", unary.Operator, $"Operator '{unary.Operator.Text}' requires Give v3.");
                        return (id, default);
                    }
                    if (inner is BinaryExpressionSyntax binary)
                    {
                        var left = await Operand(binary.Left);
                        var right = await Operand(binary.Right);
                        if (SyntaxFacts.IsBitwise(binary.Operator.Kind) || SyntaxFacts.IsLogical(binary.Operator.Kind))
                        {
                            file.Error("MS3060", binary.Operator, $"Operator '{binary.Operator.Text}' requires Give v3.");
                            return (id, default);
                        }
                        string at = StepPath(body, steps.Count);
                        file.locations?[at] = term.Span;
                        file.locations?[at + "/id"] = destination == null ? binary.Operator.Span : token.Span;
                        file.locations?[at + "/op"] = binary.Operator.Span;
                        file.locations?[at + "/args/0"] = binary.Left.Span;
                        file.locations?[at + "/args/1"] = binary.Right.Span;
                        string op = binary.Operator.Kind switch
                        {
                            TokenKind.Less => "less",
                            TokenKind.Plus => "add",
                            TokenKind.Minus => "sub",
                            TokenKind.Star => "mul",
                            TokenKind.Slash => "div",
                            TokenKind.Percent => "mod",
                            _ => throw new ArgumentException("Unexpected arithmetic operator.", nameof(expression))
                        };
                        steps.Add(new(id, op, [left.Name, right.Name]));
                        return (id, new(left.Valid && right.Valid ? TypeSymbol.Int : null));
                    }

                    (string Name, TypeSymbol? Type)[]? computed = null;
                    if (inner is InvocationSyntax invocation)
                    {
                        for (int i = 0; i < invocation.Arguments.Length; i++)
                        {
                            if (invocation.Arguments[i] is not ComputedArgumentSyntax argument || Plain(argument) != null)
                                continue;
                            var input = await Emit(argument.Expression);
                            computed ??= new (string, TypeSymbol?)[invocation.Arguments.Length];
                            computed[i] = (input.Name, input.Value.Type);
                        }
                    }
                    string child = StepPath(body, steps.Count);
                    file.locations?[child] = term.Span;
                    file.locations?[child + "/id"] = token.Span;
                    var (step, value) = inner is InvocationSyntax call
                        ? Call(token, call, child, computed)
                        : await Expression(token, inner, child);
                    steps.Add(step);
                    return (value.Target == null ? id : id + ".result", value);
                }

                async Traversal<(string Name, bool Valid)> Operand(ExpressionSyntax term)
                {
                    var (name, value) = await Emit(term);
                    if (value.Type != null && value.Type != TypeSymbol.Int)
                    {
                        var site = Ungroup(term) switch
                        {
                            ReferenceExpressionSyntax alias => alias.Reference.Port ?? alias.Reference.Name,
                            InvocationSyntax call => call.Name,
                            var other => new SyntaxToken(TokenKind.Identifier, name, other.Span, [])
                        };
                        file.Error("MS3040", site, $"Arithmetic requires 'int', got '{value.Type.Name}'.");
                    }
                    return (name, value.Type == TypeSymbol.Int);
                }
            }
        }
    }
}
