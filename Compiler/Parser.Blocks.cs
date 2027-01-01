// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using static Monad.Compiler.TokenKind;

namespace Monad.Compiler;

public static partial class Parser
{
    private sealed partial class Reader
    {
        private bool inBranchCondition;

        private BlockSyntax MissingBlock(string description)
        {
            var open = Insert(OpenBrace, $"'{{' before the {description}");
            Insert(CloseBrace, $"'}}' after the {description}");
            return new(open, [], open.Span);
        }

        // A statement's position does not determine its grammar. The binder
        // supplies the current function, loop target, authority and bindings.
        private async Traversal<BlockSyntax> ParseGiveBlock(bool shorthand = false, bool region = false)
        {
            var open = shorthand ? Current : Expect(OpenBrace, "'{' before the block");
            var outer = castNames;
            var statements = ImmutableArray.CreateBuilder<StatementSyntax>();
            while (Kind is not (EndOfFile or CloseBrace or Else))
            {
                bool header = AtDeclaration();
                if (header && (!AtVar() || !HasCallArguments())) break;
                if (lastError == index && HasLineBreakBefore(Current) && AtOuterHeader()) break;
                int before = index;
                if (Kind == Return && AtPrematureReturn())
                {
                    Take();
                    Insert(Identifier, "a return value");
                    Expect(Semicolon, "';' after the return value");
                }
                else if (await ParseGiveStatement(header) is { } statement)
                {
                    if (statement is LetSyntax) ValueName(statement.Name);
                    statements.Add(statement);
                }
                if (index == before)
                {
                    Report("MS2003", "Expected a statement or the end of a block.", Current.Span);
                    Take();
                }
                if (shorthand) break;
            }
            if (!region) castNames = outer;
            if (!shorthand) Expect(CloseBrace, "'}' after the block");
            return new(open, statements.DrainToImmutable(), SpanFrom(open.Span.Start));
        }

        private async Traversal<StatementSyntax?> ParseGiveStatement(bool merged)
        {
            var first = Current;
            int start = first.Span.Start;
            if (Kind == OpenBrace) return await ParseGiveBlock();
            if (Kind == Return)
            {
                Take();
                var result = ParseExpression();
                Expect(Semicolon, "';' after the return value");
                return new TransferSyntax(first, Transfer.Return, result, SpanFrom(start));
            }
            if (give && typed && Kind == Identifier && first.Text == "mut" &&
                Peek(1) == Identifier && Peek(2) == Dot && Peek(3) == Identifier && Peek(4) == OpenParen)
                return ParseMarkedReceiverStatement();
            if (AtBranch())
            {
                Take();
                Expect(OpenParen, "'(' before the condition");
                var test = ParseBranchCondition();
                Expect(CloseParen, "')' after the test");
                var yes = await ParseBranchArm(alternative: false);
                BlockSyntax? no = null;
                if (Kind == Else)
                {
                    Take();
                    no = await ParseBranchArm(alternative: true);
                }
                return new BranchSyntax(first, test, yes, no, SpanFrom(start));
            }
            if (Kind == Identifier)
            {
                if (give && first.Text == "while" && IsWhileHeader())
                {
                    Take();
                    Take();
                    var condition = ParseBranchCondition();
                    Expect(CloseParen, "')' after the cursor test");
                    var body = Kind == OpenBrace ? await ParseGiveBlock() : MissingBlock("while body");
                    return new WhileSyntax(first, condition, body, SpanFrom(start));
                }
                if (first.Text is "for" or "foreach" && Peek(1) == OpenParen ||
                    first.Text == "foreach" && Peek(1) == Identifier && Peek(2) == Identifier && PeekToken(3).Text == "in")
                {
                    var (keyword, declaredType, item, test, increment, source, initial) = ParseLoopHeader();
                    BlockSyntax body;
                    // A truncated header has no scope. Leave the following
                    // statement and the enclosing brace with the parent block.
                    if (first.Text == "foreach" && (Kind is Return or CloseBrace || AtNextStatement()))
                        body = MissingBlock("loop body");
                    else
                    {
                        var outer = castNames;
                        ValueName(item);
                        body = await ParseGiveBlock();
                        castNames = outer;
                    }
                    return new RepeatSyntax(item, keyword, test, increment, source, body, SpanFrom(start))
                        { DeclaredType = declaredType, Initial = initial };
                }
                if (UnbracedExit())
                {
                    Take();
                    Take();
                    return new TransferSyntax(first, first.Text == "break" ? Transfer.Break : Transfer.Continue,
                        null, SpanFrom(start));
                }
                // A type followed by a binding name disambiguates an array
                // annotation from an index write and an application from a call.
                int next = TypeEnd(0);
                if ((!AtVar() || next != 1) && Peek(next) == Identifier && Peek(next + 1) is Equal or Semicolon)
                {
                    var type = TakeType();
                    var name = Take();
                    if (Kind == Semicolon || Peek(1) == Semicolon)
                    {
                        if (Kind == Equal) Take();
                        Report("GV2120", "Give locals need an initializer. Try 'int x = 5;' or 'var x = 5;'.", name.Span);
                        Take();
                        return null;
                    }
                    Take(); // '='
                    var value = AtLambda() ? await ParseLambda() : ParseExpression();
                    Expect(Semicolon, "';' after the local initializer");
                    return new LetSyntax(name, value, SpanFrom(start)) { DeclaredType = type };
                }
                if (ParseLocalUpdate() is { } update) return update;
                if (Peek(1) == OpenBracket) return ParseIndexedAssignment();
                if (Peek(1) == Dot && Peek(2) == Identifier && Peek(3) == OpenBracket)
                {
                    // An indexed member cannot be assigned through its owner.
                    // Consume both expressions to keep the next statement intact.
                    var access = ParseExpression();
                    if (Kind == Equal)
                    {
                        Report("GV2075", "A record field is immutable. For an array, use ReplaceAt and construct a new record with the result.", access.Span);
                        Take();
                        ParseExpression();
                    }
                    else Report("MS2003", "Expected a statement. Use the indexed value in an expression.", access.Span);
                    Expect(Semicolon, "';' after the statement");
                    return null;
                }
                if (Peek(1) == Equal)
                {
                    Take();
                    Take();
                    var value = ParseExpression();
                    Expect(Semicolon, "';' after the assignment");
                    return new AssignmentSyntax(first, value, SpanFrom(start));
                }
                if (Peek(1) == Dot && Peek(2) == Identifier && Peek(3) == OpenParen)
                    return ParseUpdateCallStatement();
                if (Peek(1) == OpenParen || AtGenericCall())
                    return ParseUpdateCallStatement();
            }
            if (Kind is Let or Serial or Par or If || AtVar()) return await ParseStatement(merged);
            return null;
        }

        // Preserve a function named while. Only a test followed by a block
        // introduces this statement. Don't scan across another statement.
        private bool IsWhileHeader()
        {
            if (Peek(1) != OpenParen) return false;
            int level = 1;
            for (int i = PeekIndex(2); ; i++)
                switch (tokens[i].Kind)
                {
                    case OpenParen: level++; break;
                    case CloseParen:
                        if (--level != 0) break;
                        do { i++; } while (tokens[i].Kind == Bad);
                        return tokens[i].Kind == OpenBrace;
                    case Semicolon or EndOfFile: return false;
                }
        }

        private ConditionSyntax ParseBranchCondition()
        {
            inBranchCondition = true;
            var condition = ParseCondition();
            inBranchCondition = false;
            return condition;
        }

        // Only a named region has an identifier before its opening
        // parenthesis. An unfinished branch must leave the next name alone.
        private bool AtBranch() => Kind == If && (Peek(1) != Identifier || Peek(2) != OpenParen);

        private async Traversal<BlockSyntax> ParseBranchArm(bool alternative, bool region = false)
        {
            // Named regions still require braces and do not introduce a local scope.
            bool shorthand = !region && (UnbracedExit() || alternative && AtBranch());
            if (shorthand || Kind == OpenBrace) return await ParseGiveBlock(shorthand, region);

            // A matching else can still delimit a damaged then arm. Stop
            // at the next branch or brace so this scan never crosses a
            // nested statement block or rescans a chain of conditions.
            if (!alternative)
            {
                for (int i = index; ; i++)
                {
                    var kind = tokens[i].Kind;
                    if (kind == Else) return await ParseGiveBlock(region: region);
                    if (kind is If or OpenBrace or CloseBrace or EndOfFile) break;
                }
            }
            // No arm delimiter. Keep the current token and the enclosing
            // block's closing brace available to the parent.
            return MissingBlock("block");
        }

        private bool UnbracedExit() => Kind == Return ||
            Kind == Identifier && Current.Text is "break" or "continue" && Peek(1) == Semicolon;

        // These spellings are statements on a single binding. Keep the token
        // tape unchanged so that a + +b and a - -b still parse as expressions.
        private bool AtLocalUpdate(out bool step)
        {
            step = false;
            var kind = Peek(1);
            if (kind is not (Plus or Minus or Star or Slash or Percent or Ampersand or Pipe or Caret
                or ShiftLeft or ShiftRight or UnsignedShiftRight)) return false;
            var suffix = PeekToken(2);
            step = kind is Plus or Minus && suffix.Kind == kind;
            return (step || suffix.Kind == Equal) && PeekToken(1).Span.End == suffix.Span.Start;
        }

        // A line break alone cannot end a condition or argument. Require a complete
        // exit, an unambiguous update, or a declaration/assignment header.
        private bool AtStatementLine() => AtNextStatement() ||
            HasLineBreakBefore(Current) && (UnbracedExit() ||
                AtLocalUpdate(out bool step) && (!step || Peek(3) == Semicolon));

        private AssignmentSyntax? ParseLocalUpdate()
        {
            if (!AtLocalUpdate(out bool step)) return null;
            var suffix = PeekToken(2);
            var name = Take();
            var op = Take();
            Take();
            // The expression binder checks the read and the assignment binder
            // checks ownership and conversion. The RHS is one full expression.
            var left = new ReferenceExpressionSyntax(new(name, null, name.Span), name.Span);
            ExpressionSyntax right = step
                ? new IntegerSyntax(null, new(Number, "1", suffix.Span, []), suffix.Span)
                : ParseExpression();
            var value = new BinaryExpressionSyntax(left, op, right, SpanFrom(name.Span.Start))
                { UpdateSuffix = suffix };
            Expect(Semicolon, "';' after the local update");
            return new AssignmentSyntax(name, value, SpanFrom(name.Span.Start));
        }

        // Preserve the public syntax shape and byte-identical lowering of
        // existing programs. Projection is optional and never grants syntax.
        // The new binder consumes the entire block if any statement needs it.
        private static FunctionSyntax GiveFunction(FunctionSyntax fn, BlockSyntax block)
        {
            if (Terminal(block).Run() is not { } arm) return fn with { Body = [block] };
            return fn with
            {
                Body = arm.Body, ScalarReturn = arm.Reference,
                ReturnExpression = arm.Expression, ConditionalReturn = arm.ConditionalReturn
            };

            static async Traversal<ReturnArmSyntax?> Terminal(BlockSyntax block)
            {
                if (block.Statements.IsEmpty) return null;
                var body = ImmutableArray.CreateBuilder<StatementSyntax>();
                for (int i = 0; i < block.Statements.Length - 1; i++)
                {
                    if (await Ordinary(block.Statements[i]) is not { } item) return null;
                    body.Add(item);
                }
                switch (block.Statements[^1])
                {
                    case TransferSyntax { Kind: Transfer.Return, Value: { } result }:
                        var reference = (result as ReferenceExpressionSyntax)?.Reference;
                        // Generic bodies require terminal projection. Keep the
                        // implicit scope marker for source version checks.
                        return new(body.DrainToImmutable(), reference, reference == null ? result : null, block.Span)
                            { IsShorthand = block.Name.Kind == Return };
                    case BranchSyntax { Else: { } other } branch:
                        if (await Terminal(branch.Then) is not { } yes || await Terminal(other) is not { } no) return null;
                        return new(body.DrainToImmutable(), null, null, block.Span)
                        {
                            ConditionalReturn = new(branch.Condition, yes, no, branch.Span)
                        };
                    default:
                        return null;
                }
            }

            static async Traversal<StatementSyntax?> Ordinary(StatementSyntax item)
            {
                if (item is LetSyntax or CallStatementSyntax or IfSyntax) return item;
                if (item is RegionSyntax region)
                {
                    var children = ImmutableArray.CreateBuilder<StatementSyntax>();
                    foreach (var s in region.Body)
                    {
                        if (await Ordinary(s) is not { } child) return null;
                        children.Add(child);
                    }
                    return region with { Body = children.DrainToImmutable() };
                }
                if (item is not RepeatSyntax loop || loop.Body.Statements.IsEmpty ||
                    loop.Body.Statements[^1] is not AssignmentSyntax update)
                    return null;
                var statements = ImmutableArray.CreateBuilder<StatementSyntax>();
                for (int i = 0; i < loop.Body.Statements.Length - 1; i++)
                {
                    var s = loop.Body.Statements[i];
                    if (s is LetSyntax local && local.Name.Text == update.Name.Text) return null;
                    if (s is LetSyntax or CallStatementSyntax) statements.Add(s);
                    else if (s is BranchSyntax { Else: null, Then.Statements: [TransferSyntax exit] } test &&
                             exit.Kind != Transfer.Return)
                        statements.Add(new LoopExitSyntax(exit.Name, test.Condition, test.Span));
                    else return null;
                }
                return new LoopSyntax(loop.Name, loop.Keyword, loop.TestName, loop.IncrementName, loop.Source,
                    loop.Body.Name.Span.End, statements.DrainToImmutable(), update.Name, update.Expression, loop.Span)
                    { DeclaredType = loop.DeclaredType, Initial = loop.Initial };
            }
        }
    }
}
