// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private sealed partial class CallInference
    {
        // Visit inputs before their use. A loop source belongs to its parent,
        // and the item and body locals end at the close of that loop.
        private readonly List<(string Name, bool Exists, string? Type)> bindings = [];

        private void DeclareLocal(string name, string? type)
        {
            bool exists = locals.TryGetValue(name, out var prior);
            bindings.Add((name, exists, prior));
            locals[name] = type;
        }

        private void Exit(int mark)
        {
            for (int i = bindings.Count - 1; i >= mark; i--)
            {
                var (name, exists, type) = bindings[i];
                if (exists) locals[name] = type;
                else locals.Remove(name);
            }
            bindings.RemoveRange(mark, bindings.Count - mark);
        }

        // Reuse the scope traversal on a binding copy without inferring or
        // replaying any type argument from the spelling of a producer.
        private bool projectNames;

        internal FunctionSyntax ProjectNames(FunctionSyntax f)
        {
            projectNames = true;
            replay = true;
            locals.Clear();
            bindings.Clear();
            var requires = f.Requires == null ? null : Condition(f.Requires).Run();
            var ensures = f.Ensures == null ? null : Condition(f.Ensures).Run();
            var body = Statements(f.Body).Run();
            var result = f.ReturnExpression == null ? null : Expression(f.ReturnExpression).Run().Node;
            var choice = f.ConditionalReturn == null ? null : Choice(f.ConditionalReturn).Run();
            if (body == f.Body && ReferenceEquals(result, f.ReturnExpression) && ReferenceEquals(choice, f.ConditionalReturn)
                && ReferenceEquals(requires, f.Requires) && ReferenceEquals(ensures, f.Ensures)) return f;
            return f with { Requires = requires, Ensures = ensures, Body = body, ReturnExpression = result, ConditionalReturn = choice };
        }

        internal CompilationUnitSyntax Bind(CompilationUnitSyntax root)
        {
            ImmutableArray<FunctionSyntax>.Builder? functions = null;
            for (int i = 0; i < root.Functions.Length; i++)
            {
                var f = root.Functions[i];
                if (f.TypeParameter != null || f.Parameters.Length != f.ParameterTypes.Length) continue;
                locals.Clear();
                bindings.Clear();
                for (int j = 0; j < f.Parameters.Length; j++) locals[f.Parameters[j].Text] = f.ParameterTypes[j].Text;
                var body = Statements(f.Body).Run();
                var result = f.ReturnExpression == null ? null : Expression(f.ReturnExpression).Run().Node;
                var choice = f.ConditionalReturn == null ? null : Choice(f.ConditionalReturn).Run();
                if (body != f.Body || !ReferenceEquals(result, f.ReturnExpression) || !ReferenceEquals(choice, f.ConditionalReturn))
                    (functions ??= root.Functions.ToBuilder())[i] = f with
                    {
                        Body = body, ReturnExpression = result, ConditionalReturn = choice
                    };
            }
            return functions == null ? root : root with { Functions = functions.ToImmutable() };
        }

        private async Traversal<ImmutableArray<StatementSyntax>> Statements(ImmutableArray<StatementSyntax> body)
        {
            ImmutableArray<StatementSyntax>.Builder? changes = null;
            for (int i = 0; i < body.Length; i++)
            {
                var node = body[i];
                StatementSyntax update = node;
                switch (node)
                {
                    case LetSyntax let:
                        var (value, type) = await Expression(let.Expression);
                        DeclareLocal(let.Name.Text, let.DeclaredType?.Text ?? type);
                        if (!ReferenceEquals(value, let.Expression)) update = let with { Expression = value };
                        break;
                    case AssignmentSyntax assignment:
                        var assigned = (await Expression(assignment.Expression)).Node;
                        if (!ReferenceEquals(assigned, assignment.Expression)) update = assignment with { Expression = assigned };
                        break;
                    case TransferSyntax { Value: { } result } transfer:
                        var next = (await Expression(result)).Node;
                        if (!ReferenceEquals(result, next)) update = transfer with { Value = next };
                        break;
                    case BranchSyntax branch:
                        var condition = await Condition(branch.Condition);
                        var yes = await Block(branch.Then);
                        var no = branch.Else == null ? null : await Block(branch.Else);
                        if (!ReferenceEquals(condition, branch.Condition) || !ReferenceEquals(yes, branch.Then) ||
                            !ReferenceEquals(no, branch.Else)) update = branch with { Condition = condition, Then = yes, Else = no };
                        break;
                    case LoopSyntax loop:
                        update = await Loop(loop);
                        break;
                    case WhileSyntax whileLoop:
                        var check = await Condition(whileLoop.Condition);
                        var nextBody = await Block(whileLoop.Body);
                        if (!ReferenceEquals(check, whileLoop.Condition) || !ReferenceEquals(nextBody, whileLoop.Body))
                            update = whileLoop with { Condition = check, Body = nextBody };
                        break;
                    case RepeatSyntax repeat:
                        update = await Repeat(repeat);
                        break;
                    case LoopExitSyntax exit:
                        var test = await Condition(exit.Condition);
                        if (!ReferenceEquals(test, exit.Condition)) update = exit with { Condition = test };
                        break;
                    case CallStatementSyntax call:
                        var statement = (await Expression(call.Expression)).Node;
                        if (!ReferenceEquals(statement, call.Expression)) update = call with { Expression = statement };
                        break;
                    case BlockSyntax block:
                        update = await Block(block);
                        break;
                    case RegionSyntax region when projectNames:
                        var statements = await Statements(region.Body);
                        if (statements != region.Body) update = region with { Body = statements };
                        break;
                    case IfSyntax guard when projectNames:
                        var predicate = (await Argument(guard.Condition)).Node;
                        var then = await Statements(guard.Body);
                        var other = guard.Else == null ? null : (ImmutableArray<StatementSyntax>?)await Statements(guard.Else.Value);
                        if (!ReferenceEquals(predicate, guard.Condition) || then != guard.Body || other != guard.Else)
                            update = guard with { Condition = predicate, Body = then, Else = other };
                        break;
                }
                if (!ReferenceEquals(node, update)) (changes ??= body.ToBuilder())[i] = update;
            }
            return changes?.ToImmutable() ?? body;
        }

        private async Traversal<BlockSyntax> Block(BlockSyntax block)
        {
            int mark = bindings.Count;
            var body = await Statements(block.Statements);
            Exit(mark);
            return body == block.Statements ? block : block with { Statements = body };
        }

        private async Traversal<ExpressionSyntax> LoopSource(ExpressionSyntax source, SyntaxToken keyword, SyntaxToken name,
            SyntaxToken? annotation)
        {
            var (expression, sequence) = await Expression(source);
            string? item = keyword.Text == "for" ? "int" : Item(sequence);
            DeclareLocal(name.Text, annotation?.Text ?? item);
            return expression;
        }

        private async Traversal<LoopSyntax> Loop(LoopSyntax loop)
        {
            int mark = bindings.Count;
            var initial = loop.Initial == null ? null : (await Expression(loop.Initial)).Node;
            var source = await LoopSource(loop.Source, loop.Keyword, loop.Name, loop.DeclaredType);
            var body = await Statements(loop.Body);
            var update = (await Expression(loop.Update)).Node;
            Exit(mark);
            return ReferenceEquals(initial, loop.Initial) && ReferenceEquals(source, loop.Source) && body == loop.Body && ReferenceEquals(update, loop.Update)
                ? loop : loop with { Initial = initial, Source = source, Body = body, Update = update };
        }

        private async Traversal<RepeatSyntax> Repeat(RepeatSyntax loop)
        {
            int mark = bindings.Count;
            var initial = loop.Initial == null ? null : (await Expression(loop.Initial)).Node;
            var source = await LoopSource(loop.Source, loop.Keyword, loop.Name, loop.DeclaredType);
            var body = await Block(loop.Body);
            Exit(mark);
            return ReferenceEquals(initial, loop.Initial) && ReferenceEquals(source, loop.Source) && ReferenceEquals(body, loop.Body)
                ? loop : loop with { Initial = initial, Source = source, Body = body };
        }

        private async Traversal<ConditionalReturnSyntax> Choice(ConditionalReturnSyntax choice)
        {
            async Traversal<ReturnArmSyntax> Arm(ReturnArmSyntax arm)
            {
                int mark = bindings.Count;
                var body = await Statements(arm.Body);
                var value = arm.Expression == null ? null : (await Expression(arm.Expression)).Node;
                var inner = arm.ConditionalReturn == null ? null : await Choice(arm.ConditionalReturn);
                Exit(mark);
                return body == arm.Body && ReferenceEquals(value, arm.Expression) && ReferenceEquals(inner, arm.ConditionalReturn)
                    ? arm : arm with { Body = body, Expression = value, ConditionalReturn = inner };
            }
            var test = await Condition(choice.Condition);
            var yes = await Arm(choice.Then);
            var no = await Arm(choice.Else);
            return ReferenceEquals(test, choice.Condition) && ReferenceEquals(yes, choice.Then) && ReferenceEquals(no, choice.Else)
                ? choice : choice with { Condition = test, Then = yes, Else = no };
        }

        private async Traversal<ConditionSyntax> Condition(ConditionSyntax test)
        {
            var left = test.Left;
            if (left is ComputedArgumentSyntax computed)
            {
                var input = await Expression(computed.Expression);
                if (!ReferenceEquals(input.Node, computed.Expression)) left = computed with { Expression = input.Node };
            }
            var right = test.LimitExpression == null ? null : (await Expression(test.LimitExpression)).Node;
            return ReferenceEquals(left, test.Left) && ReferenceEquals(right, test.LimitExpression)
                ? test : test with { Left = left, LimitExpression = right };
        }

        private async Traversal<(ArgumentSyntax Node, string? Type)> Argument(ArgumentSyntax arg)
        {
            if (arg is ComputedArgumentSyntax computed)
            {
                var (value, type) = await Expression(computed.Expression);
                return (ReferenceEquals(value, computed.Expression) ? arg : computed with { Expression = value }, type);
            }
            return (arg, arg is ReferenceSyntax r ? Reference(r) : null);
        }

        private async Traversal<IndexEndpointSyntax?> Endpoint(IndexEndpointSyntax? endpoint)
        {
            if (endpoint == null) return null;
            var value = (await Expression(endpoint.Distance)).Node;
            return ReferenceEquals(value, endpoint.Distance) ? endpoint : endpoint with { Distance = value };
        }

        private async Traversal<(ExpressionSyntax Node, string? Type)> Expression(ExpressionSyntax node)
        {
            string? type = null;
            switch (node)
            {
                case InvocationSyntax call:
                    (node, type) = await Call(call);
                    break;
                case LambdaSyntax lambda when projectNames:
                    var resultExpression = lambda.Expression == null ? null : (await Expression(lambda.Expression)).Node;
                    var resultBlock = lambda.Block == null ? null : await Block(lambda.Block);
                    if (!ReferenceEquals(resultExpression, lambda.Expression) || !ReferenceEquals(resultBlock, lambda.Block))
                        node = lambda with { Expression = resultExpression, Block = resultBlock };
                    break;
                case TypeTestExpressionSyntax test when projectNames:
                    var tested = (await Expression(test.Operand)).Node;
                    if (!ReferenceEquals(tested, test.Operand)) node = test with { Operand = tested };
                    break;
                case ReferenceExpressionSyntax reference:
                    type = Reference(reference.Reference);
                    break;
                case IntegerSyntax literal:
                    type = IntegerLiteralKind(literal) is { } kind ? Port(kind) : null;
                    break;
                case TextLiteralSyntax { Token.Kind: TokenKind.Character } character:
                    if (Lexer.TryCharacter(character.Token.Text, out _)) type = "char";
                    break;
                case TextLiteralSyntax text when DecodeTextLiteral(text.Token) != null:
                    type = "text";
                    break;
                case ParenthesizedExpressionSyntax group:
                    var (value, grouped) = await Expression(group.Expression);
                    type = grouped;
                    if (!ReferenceEquals(value, group.Expression)) node = group with { Expression = value };
                    break;
                case UnaryExpressionSyntax unary:
                    var (operand, input) = await Expression(unary.Operand);
                    type = UnaryResult(unary.Operator, input);
                    if (!ReferenceEquals(operand, unary.Operand)) node = unary with { Operand = operand };
                    break;
                case BinaryExpressionSyntax binary:
                    var (left, first) = await Expression(binary.Left);
                    var (right, second) = await Expression(binary.Right);
                    type = BinaryResult(binary.Operator.Kind, first, second);
                    if (!ReferenceEquals(left, binary.Left) || !ReferenceEquals(right, binary.Right))
                        node = binary with { Left = left, Right = right };
                    break;
                case FieldExpressionSyntax access:
                    var (receiver, owner) = await Expression(access.Receiver);
                    type = Field(owner, access.Field.Text);
                    if (!ReferenceEquals(receiver, access.Receiver)) node = access with { Receiver = receiver };
                    break;
                case IndexExpressionSyntax index:
                    var (array, sequence) = await Expression(index.Receiver);
                    type = IndexResult(sequence, index);
                    var start = await Endpoint(index.Start);
                    var end = await Endpoint(index.End);
                    var replacement = index.Replacement == null ? null : (await Expression(index.Replacement)).Node;
                    if (!ReferenceEquals(array, index.Receiver) || !ReferenceEquals(start, index.Start) ||
                        !ReferenceEquals(end, index.End) || !ReferenceEquals(replacement, index.Replacement))
                        node = index with { Receiver = array, Start = start, End = end, Replacement = replacement };
                    break;
                case TemplateSyntax template:
                    type = "text";
                    ImmutableArray<ExpressionSyntax>.Builder? parts = null;
                    for (int i = 0; i < template.Parts.Length; i++)
                    {
                        if (template.Parts[i] is not InterpolationSyntax hole) continue;
                        var content = (await Expression(hole.Value)).Node;
                        if (!ReferenceEquals(content, hole.Value))
                            (parts ??= template.Parts.ToBuilder())[i] = hole with { Value = content };
                    }
                    if (parts != null) node = template with { Parts = parts.ToImmutable() };
                    break;
                case SwitchExpressionSyntax select:
                    var (subject, subjectType) = await Expression(select.Subject);
                    var union = subjectType == null ? null : Union(subjectType);
                    ImmutableArray<SwitchArmSyntax>.Builder? arms = null;
                    for (int i = 0; i < select.Arms.Length; ++i)
                    {
                        var arm = select.Arms[i];
                        var option = union?.Cases.FirstOrDefault(c => c.Name.Text == arm.Case.Text);
                        int mark = bindings.Count;
                        for (int j = 0; j < arm.Bindings.Length; ++j)
                        {
                            string? spelling = option != null && j < option.Parameters.Length
                                ? option.Parameters[j].Type.Text : null;
                            DeclareLocal(arm.Bindings[j].Text, spelling);
                        }
                        var (item, result) = await Expression(arm.Value);
                        Exit(mark);
                        if (i == 0) type = result;
                        else if (type != result) type = null;
                        if (!ReferenceEquals(item, arm.Value))
                            (arms ??= select.Arms.ToBuilder())[i] = arm with { Value = item };
                    }
                    if (arms != null || !ReferenceEquals(subject, select.Subject))
                        node = select with { Subject = subject, Arms = arms?.ToImmutable() ?? select.Arms };
                    break;
                case ConditionalExpressionSyntax choice:
                    var condition = await Condition(choice.Condition);
                    var (yes, y) = await Expression(choice.Then);
                    var (no, n) = await Expression(choice.Else);
                    if (y == n) type = y;
                    if (!ReferenceEquals(condition, choice.Condition) || !ReferenceEquals(yes, choice.Then) ||
                        !ReferenceEquals(no, choice.Else)) node = choice with { Condition = condition, Then = yes, Else = no };
                    break;
            }
            return (node, type);
        }
    }
}
