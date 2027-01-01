// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private sealed partial class Analysis
    {
        // A concrete operand in an open body has the same width and operator
        // rules as in a closed body. No unrelated declaration supplies evidence
        // for an operation on a type parameter.
        private OpenType OpenUnary(UnaryExpressionSyntax unary, OpenType operand, FunctionSyntax owner,
            OpenUse[] uses, HashSet<string> concrete)
        {
            if (unary.Operator.Kind == TokenKind.Identifier)
            {
                var token = GiveTypeNames.Protect(unary.Operator, owner.PrimitiveAliases);
                string name = GiveTypeNames.Spelling(token.Text);
                if (concrete.Contains(token.Text) || records.ContainsKey(token.Text) ||
                    !GiveTypes.TryGetValue(name, out var target) || !Word(target) && target is not (TextKind.Bit or TextKind.Char))
                    throw new GenericError("GV2082", unary.Span, "Expected an integer, bit or char cast in an open helper.");

                // Only a pair's explicit int conversion can impose an ordinal obligation.
                if (target == TextKind.Int && uses.Length == 2 && operand.Parameter is 1 or 2 &&
                    operand.Product == null && !operand.IsArray && operand.Primitive == null)
                {
                    uses[operand.Parameter - 1] |= OpenUse.IntConversion;
                    return OpenType.Integer;
                }

                if (operand.IsArray || operand.IsCallback || operand.Primitive is not { } source ||
                    source != target && !Integral.Castable(Name(source), name))
                    throw new GenericError("GV2082", unary.Span, $"Cannot cast this operand to {name} in an open helper.");
                if (OpenOperand(unary.Operand, operand) is { Constant: { } value, Upper: var upper })
                {
                    if (upper == null && !Integral.Contains(name, value))
                        throw new GenericError("GV2082", unary.Span, $"The constant {value} does not fit {name}.");
                    (openBounds ??= new(ReferenceEqualityComparer.Instance))[unary] = new(value, upper);
                }
                return new(null, target);
            }
            if (!operand.IsArray && !operand.IsCallback && unary.Operator.Kind switch
                {
                    TokenKind.Not => operand == OpenType.Boolean,
                    TokenKind.Plus or TokenKind.Minus => Word(operand.Primitive),
                    TokenKind.Tilde => Word(operand.Primitive) || operand.Primitive == TextKind.Bit,
                    _ => false
                }) return operand;
            throw new GenericError("GV2082", unary.Operand.Span, "Unsupported operand in an open helper.");
        }

        // A choice keeps both endpoints, even if they coincide. Unlike a single
        // literal, its checked cast can fault only when the selected arm runs.
        private readonly record struct OpenBounds(Int128? Lower, Int128? Upper = null);
        private Dictionary<ExpressionSyntax, OpenBounds>? openBounds;

        private OpenBounds OpenLiteral(ExpressionSyntax node) => node switch
        {
            IntegerSyntax literal when TryInteger(literal, out var value, out _, out _) => new(value),
            TextLiteralSyntax { Token.Kind: TokenKind.Character } c when Lexer.TryCharacter(c.Token.Text, out var scalar)
                => new(scalar.Value),
            UnaryExpressionSyntax cast when openBounds?.TryGetValue(cast, out var bounds) == true => bounds,
            _ => default
        };

        // Both arms have already been checked. Never evaluate the predicate
        // or inspect an initializer through a local. Cache unknown ranges too.
        private async Traversal<OpenBounds> ChoiceBounds(ConditionalExpressionSyntax choice)
        {
            var cache = openBounds ??= new(ReferenceEqualityComparer.Instance);
            if (cache.TryGetValue(choice, out var saved)) return saved;
            var left = Peel(choice.Then);
            var right = Peel(choice.Else);
            var yes = left is ConditionalExpressionSyntax a ? await ChoiceBounds(a) : OpenLiteral(left);
            var no = right is ConditionalExpressionSyntax b ? await ChoiceBounds(b) : OpenLiteral(right);
            return cache[choice] = yes.Lower is { } lo && no.Lower is { } hi
                ? new(Int128.Min(lo, hi), Int128.Max(yes.Upper ?? lo, no.Upper ?? hi))
                : default;
        }

        private Value OpenOperand(SyntaxNode node, OpenType type)
        {
            if (type.IsArray || type.IsCallback || type.Primitive == null)
                throw new GenericError("GV2082", node.Span, "Expected a concrete operand in an open helper.");
            if (node is ComputedArgumentSyntax argument) node = argument.Expression;
            if (node is not ExpressionSyntax expression) return new(0, type.Primitive);
            var source = Peel(expression);
            var bounds = source is ConditionalExpressionSyntax choice && Word(type.Primitive)
                ? ChoiceBounds(choice).Run() : OpenLiteral(source);
            return new(0, type.Primitive, Constant: bounds.Lower, Upper: bounds.Upper);
        }

        private void CheckOpenArgument(ArgumentSyntax node, OpenType actual, OpenType formal, FixedSlot? slot)
        {
            if (actual == BindSlot(formal, slot)) return;
            // Only a declared scalar parameter provides a conversion context.
            // Substitution must never reconcile conflicting evidence for a variable.
            if (!formal.IsArray && !formal.IsCallback && formal.Primitive is { } target)
            {
                if (Implicit(OpenOperand(node, actual), target)) return;
                throw new GenericError("GV2082", node.Span, $"Expected an argument convertible to '{Name(target)}'.");
            }
            throw new GenericError("GV2082", node.Span, "Inconsistent type arguments in an open helper.");
        }

        private OpenType OpenBinary(BinaryExpressionSyntax binary, OpenType left, OpenType right, OpenUse[] uses)
        {
            var op = binary.Operator.Kind;
            if (op is TokenKind.AndAlso or TokenKind.OrElse)
            {
                if (left != OpenType.Boolean || right != OpenType.Boolean)
                    throw new GenericError("GV2082", left != OpenType.Boolean ? binary.Left.Span : binary.Right.Span,
                        "A logical operator requires two Boolean operands.");
                return OpenType.Boolean;
            }
            if (op is TokenKind.EqualEqual or TokenKind.NotEqual && left == right &&
                !left.IsArray && !left.IsCallback && left.Product == null)
            {
                if (left.Primitive == null) uses[Math.Max(0, left.Parameter - 1)] |= OpenUse.Equality;
                else if (!EqualityScalar(left.Primitive))
                    throw new GenericError("GV2082", binary.Span, "Expected a comparable type.");
                return OpenType.Boolean;
            }

            var first = OpenOperand(binary.Left, left);
            var second = OpenOperand(binary.Right, right);
            if (SyntaxFacts.IsShift(op))
            {
                if (Word(first.Kind) && (second.Kind == TextKind.Int || Implicit(second, TextKind.Int))) return left;
            }
            else
            {
                var width = CommonPrimitive(first, second);
                bool comparison = SyntaxFacts.IsLogical(op) || op == TokenKind.Less;
                if (Word(width) || width == TextKind.Bit && (comparison || SyntaxFacts.IsBitwise(op)) ||
                    width == TextKind.Char && comparison)
                    return comparison ? OpenType.Boolean : new(null, width);
                if (op == TokenKind.Plus && (first.Kind == TextKind.Text && second.Kind is TextKind.Text or TextKind.Char or TextKind.Int ||
                    first.Kind == TextKind.Char && second.Kind == TextKind.Text))
                    return new(null, TextKind.Text);
            }
            throw new GenericError("GV2082", binary.Span, "Incompatible operands in an open helper.");
        }

        // Infer only from inputs. The caller's variables are already normalized
        // by the signature pass. Compare the entire applied type, including its
        // nominal constructor, ordered slots, fixed argument and array suffix.
        private async Traversal<OpenType> Forward(FunctionSyntax caller, InvocationSyntax call, OpenSignature callee,
            List<OpenCall> dependencies, Func<SyntaxNode, Traversal<OpenType>> infer)
        {
            if (callee.Inputs.Length != call.Arguments.Length || callee.Inputs.Any(t => t.IsCallback))
                throw new GenericError("GV2082", call.Name, "Expected matching generic helper arguments.");

            var inputs = new OpenType[call.Arguments.Length];
            for (int i = 0; i < inputs.Length; i++) inputs[i] = await infer(call.Arguments[i]);
            string variables = caller.TypeParameter!.Text;
            bool pair = variables.Contains(',');
            FixedSlot? slot = null;
            int evidence = 0;
            for (int i = 0; i < inputs.Length; i++)
            {
                var formal = callee.Inputs[i];
                var actual = inputs[i];
                if (formal.Primitive != null) continue;
                evidence |= formal.Product != null && callee.Pair ? 3 : formal.Parameter == 2 ? 2 : 1;
                if (!callee.Pair || pair || slot != null) continue;
                if (formal.Product != null) slot = actual.Fixed;
                else if (actual.Primitive is { } kind && (kind is TextKind.Int or TextKind.Text or TextKind.Bool ||
                    FixedWord(Name(kind))))
                    slot = new(formal.Parameter - 1, Name(kind));
            }
            if (evidence != (callee.Pair ? 3 : 1) || callee.Pair != (pair || slot != null))
                throw new GenericError("GV2082", call.Name, "Cannot infer the helper's type parameters from these inputs.");
            for (int i = 0; i < inputs.Length; i++)
                CheckOpenArgument(call.Arguments[i], inputs[i], callee.Inputs[i], slot);

            string argument = slot?.Apply(variables) ?? variables;
            var token = new SyntaxToken(TokenKind.Identifier, argument, call.Name.Span, []);
            dependencies.Add(new(call with { TypeArgument = token, InferredArgument = argument }, slot));
            (inferredArguments ??= [])[call.Name.Span] = argument;
            return BindSlot(callee.Result, slot);
        }
    }
}
