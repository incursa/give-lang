// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public static partial class Binder
{
    private sealed partial class Binding
    {
        private sealed partial class FunctionBinder
        {
            // Hidden names must not shadow source bindings, including names in either arm.
            private readonly Dictionary<string, int> nextSynthetic = new(StringComparer.Ordinal);

            private SyntaxToken Synthetic(string prefix, TextSpan span)
            {
                int index = nextSynthetic.GetValueOrDefault(prefix);
                string id;
                do
                {
                    id = index == 0 ? prefix : prefix + index;
                    index++;
                } while (declarations.ContainsKey(id));
                nextSynthetic[prefix] = index;
                return new(TokenKind.Identifier, id, span, []);
            }

            private async Traversal<(Step[] Body, string Id)> ConditionalReturn(ConditionalReturnSyntax syntax, Step[] initial, string path, string output)
            {
                var steps = new List<Step>(initial);
                var condition = syntax.Condition;
                string test = BindCondition(condition, steps, path);
                string at = StepPath(path, steps.Count);
                var id = Synthetic("__choice", syntax.Span).Text;
                file.locations?[at] = syntax.Span;
                file.locations?[at + "/args/0"] = condition.Span;
                file.locations?[output] = syntax.Span;
                var yes = await BindArm(syntax.Then, at + "/body", at + "/args/1", "__yes");
                var no = await BindArm(syntax.Else, at + "/else", at + "/args/2", "__no");
                steps.Add(new(id, "choose", [test, yes.Result, no.Result], Body: yes.Body, Else: no.Body));
                return (steps.ToArray(), id);
            }

            // Keep the predicate and choice inside one enclosing sibling. Each
            // arm owns its computations, while a bare reference forwards its producer.
            private async Traversal<(Step Step, Value Result)> ValueChoice(SyntaxToken binding, ConditionalExpressionSyntax choice, string path)
            {
                var steps = new List<Step>();
                string body = path + "/body";
                file.locations?[body] = choice.Span;
                string test = await Predicate(choice.Condition.AsExpression(), steps, body);
                string at = StepPath(body, steps.Count);
                file.locations?[at] = choice.Span;
                file.locations?[at + "/id"] = binding.Span;
                file.locations?[at + "/args/0"] = choice.Condition.Span;
                var yes = await Arm(choice.Then, "/body", "/args/1");
                var no = await Arm(choice.Else, "/else", "/args/2");
                if (yes.Type != null && no.Type != null && yes.Type != no.Type)
                    file.Error("MS3040", new SyntaxToken(TokenKind.Identifier, binding.Text, choice.Else.Span, []),
                        $"Expected '{yes.Type.Name}' in the alternate arm, got '{no.Type.Name}'.");
                steps.Add(new(binding.Text, "choose", [test, yes.Id, no.Id], Body: yes.Body, Else: no.Body));
                return (new(ExpressionId(), serialScope ? "serial" : "par", Body: steps.ToArray()),
                    new(yes.Type == no.Type ? yes.Type : null));

                async Traversal<(Step[] Body, string Id, TypeSymbol? Type)> Arm(ExpressionSyntax arm, string branch, string output)
                {
                    string scope = at + branch;
                    file.locations?[scope] = arm.Span;
                    file.locations?[at + output] = arm.Span;
                    var token = new SyntaxToken(TokenKind.Identifier, ExpressionId(), arm.Span, []);
                    Step[] children;
                    string id;
                    TypeSymbol? type;
                    if (Ungroup(arm) is ReferenceExpressionSyntax alias)
                    {
                        (id, type) = Reference(alias.Reference);
                        children = [];
                    }
                    else
                    {
                        string child = scope + "/0";
                        file.locations?[child] = arm.Span;
                        file.locations?[child + "/id"] = arm.Span;
                        var (step, value) = await Expression(token, arm, child);
                        children = [step];
                        id = value.Target == null ? token.Text : token.Text + ".result";
                        type = value.Type;
                    }
                    if (type?.Aggregate == true)
                    {
                        file.Error("MS3059", token, "Select a scalar field instead of a whole record.");
                        type = null;
                    }
                    return (children, id, type);
                }
            }

            private string BindNamedCondition(ArgumentSyntax condition, List<Step> steps, string path)
            {
                if (condition is ComputedArgumentSyntax arg) return Predicate(arg.Expression, steps, path).Run();
                var source = Reference((ReferenceSyntax)condition);
                if (symbol.Typed) RequireType(condition, source.Type, TypeSymbol.Int, "Condition");
                return source.Name;
            }

            private string BindCondition(ConditionSyntax condition, List<Step> steps, string path)
            {
                if (condition.Computed) return Predicate(condition.AsExpression(), steps, path).Run();

                // Preserve the IDs and paths of existing reference comparisons.
                string At() => $"{path}/{steps.Count}";
                var left = Reference((ReferenceSyntax)condition.Left);
                RequireType(condition.Left, left.Type, TypeSymbol.Int, "Condition");
                string test = left.Name;
                if (condition.Less != null)
                {
                    string right;
                    if (condition.Limit is { } limit)
                    {
                        right = Synthetic("__limit", limit.Span).Text;
                        file.locations?[At()] = limit.Span;
                        steps.Add(Constant(right, limit, At()));
                        file.locations?[At() + "/args/1"] = limit.Span;
                    }
                    else
                    {
                        var reference = condition.LimitReference!;
                        var bound = Reference(reference, At() + "/args/1");
                        RequireType(reference, bound.Type, TypeSymbol.Int, "Condition");
                        right = bound.Name;
                    }
                    var less = Synthetic("__less", condition.Span);
                    file.locations?[At()] = condition.Span;
                    file.locations?[At() + "/args/0"] = condition.Left.Span;
                    steps.Add(new(less.Text, "less", [test, right]));
                    test = less.Text;
                }
                return test;
            }

            // A predicate is one sibling in a serial body. No extra ordering
            // between its operands, no user-visible declaration or repeated call.
            private async Traversal<string> Predicate(ExpressionSyntax expression, List<Step> steps, string path)
            {
                if (Ungroup(expression) is ReferenceExpressionSyntax alias)
                {
                    var source = Reference(alias.Reference);
                    RequireType(alias.Reference, source.Type, TypeSymbol.Int, "Condition");
                    return source.Name;
                }
                string at = StepPath(path, steps.Count);
                var token = new SyntaxToken(TokenKind.Identifier, ExpressionId(), expression.Span, []);
                file.locations?[at] = expression.Span;
                file.locations?[at + "/id"] = expression.Span;
                var (step, value) = await Expression(token, expression, at);
                if (value.Type != null && value.Type != TypeSymbol.Int)
                    file.Error("MS3040", token, $"Condition expects 'int', got '{value.Type.Name}'.");
                steps.Add(step);
                return value.Target == null ? token.Text : token.Text + ".result";
            }

            private async Traversal<(Step[] Body, string Result)> BindArm(ReturnArmSyntax arm, string path, string output, string prefix)
            {
                bool added = activeScopes.Add(arm.Body);
                var body = await Body(arm.Body, path, arm.Span);
                var result = arm.ConditionalReturn is { } nested
                    ? await ConditionalReturn(nested, body, path, output)
                    : BindReturn(arm.Reference, arm.Expression, body, path, output, prefix, "Conditional return");
                if (added) activeScopes.Remove(arm.Body);
                return result;
            }

            private (Step[] Body, string Id) BindReturn(ReferenceSyntax? reference, ExpressionSyntax? expression,
                Step[] body, string path, string output, string prefix, string context)
            {
                // Parentheses around a forwarded value must not create a serial permission barrier.
                if (expression != null && Ungroup(expression) is ReferenceExpressionSyntax grouped)
                    reference = grouped.Reference;
                if (reference != null)
                {
                    var result = Reference(reference, output);
                    RequireType(reference, result.Type, symbol.ReturnType, context);
                    if (expression != null) file.locations?[output] = expression.Span;
                    return (body, result.Name);
                }

                var token = Synthetic(prefix, expression!.Span);
                string at = $"{path}/{body.Length}";
                file.locations?[at] = expression.Span;
                file.locations?[output] = expression.Span;
                var (step, value) = Expression(token, expression, at).Run();
                if (value.Type != null && symbol.ReturnType != null && value.Type != symbol.ReturnType)
                    file.Error("MS3040", token, $"{context} expects '{symbol.ReturnType.Name}', got '{value.Type.Name}'.");
                return ([.. body, step], value.Target == null ? token.Text : token.Text + ".result");
            }
        }
    }
}
