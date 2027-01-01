// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Monad.Compiler;

/// <summary>
/// Lexical navigation over a recovered parse. A match locates a declaration,
/// but makes no claim about type correctness, effects or execution permission.
/// </summary>
public sealed class EditorModel
{
    private readonly SyntaxTree tree;
    private readonly ImmutableDictionary<int, SymbolInfo> symbols;
    private readonly ImmutableArray<Binding> completion;

    private readonly record struct Binding(SymbolInfo Symbol, int From, int Through, string? Owner = null)
    {
        public bool Visible(int offset) => From <= offset && offset <= Through;
    }

    private EditorModel(SyntaxTree tree, Index index)
    {
        this.tree = tree;
        symbols = index.Symbols.ToImmutable();
        completion = [.. index.Completion.OrderBy(b => b.Symbol.Name, StringComparer.Ordinal)];
    }

    public static EditorModel Create(SyntaxTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        var index = new Index(tree);
        index.Build();
        return new(tree, index);
    }

    /// <summary>Resolve only original identifier characters. Trivia, insertions and EOF have no definition.</summary>
    public SymbolInfo? GetSymbolInfo(int offset)
    {
        var token = tree.FindToken(offset);
        return token.Kind == TokenKind.Identifier && offset >= token.Span.Start
            ? symbols.GetValueOrDefault(token.Span.Start) : null;
    }

    /// <summary>Unqualified names at a UTF-16 insertion position, including EOF in an open body.</summary>
    public ImmutableArray<SymbolInfo> GetVisibleSymbols(int offset)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offset, tree.SourceText.Text.Length);
        return [.. completion.Where(b => b.Visible(offset)).Select(b => b.Symbol)];
    }

    // Do not submit a recovered tree to the strict binder. Missing identifiers can
    // share a position with one another and with the next real declaration.
    private sealed class Index(SyntaxTree tree)
    {
        public ImmutableDictionary<int, SymbolInfo>.Builder Symbols { get; } =
            ImmutableDictionary.CreateBuilder<int, SymbolInfo>();
        public List<Binding> Completion { get; } = [];
        private readonly Dictionary<string, Binding?> globals = new(StringComparer.Ordinal);
        private readonly Dictionary<(string Owner, string Name), SymbolInfo?> members = [];
        private readonly int[] errors = [.. tree.Diagnostics.Select(d => d.Span.Start)];
        private readonly int[] boundaries = [.. tree.Tokens
            .Where(t => t.Kind is TokenKind.CloseBrace or TokenKind.Else or TokenKind.EndOfFile)
            .Select(t => t.Span.Start)];
        private readonly int eof = tree.SourceText.Text.Length;
        private readonly bool unfinished = tree.MissingTokens.Any(t =>
            t.Span.Start == tree.SourceText.Text.Length && t.Kind == TokenKind.CloseBrace);

        // A diagnostic anchored at the next declaration may be an insertion for
        // the previous one. Only errors inside the declaration invalidate it.
        private bool Intact(int start, int end)
        {
            int i = Array.BinarySearch(errors, start + 1);
            if (i < 0) i = ~i;
            return i == errors.Length || errors[i] >= end;
        }

        private static bool Real(SyntaxToken token) =>
            token is { Kind: TokenKind.Identifier, IsMissing: false, Span.Length: > 0 };

        private static bool Intrinsic(string name) =>
            name is "int" or "add" or "check" or "fail" or "opaque" or "read" or "write" or "value";

        private static void Declare(Dictionary<string, Binding?> names, SyntaxToken name,
            SymbolKind kind, int from, int through, string? owner = null)
        {
            if (!Real(name)) return;
            var entry = new Binding(new(name.Text, kind, name.Span), from, through, owner);
            // Keep a tombstone so a third duplicate cannot reintroduce the name.
            if (!names.TryAdd(name.Text, entry)) names[name.Text] = null;
        }

        private void Publish(Dictionary<string, Binding?> names)
        {
            foreach (var item in names.Values)
            {
                if (item is not { } binding) continue;
                Symbols[binding.Symbol.Definition.Start] = binding.Symbol;
                if (binding.Symbol.Kind != SymbolKind.Block) Completion.Add(binding);
            }
        }

        private void Member(string owner, SyntaxToken name, SymbolKind kind)
        {
            if (!Real(name)) return;
            var key = (owner, name.Text);
            if (!members.TryAdd(key, new(name.Text, kind, name.Span))) members[key] = null;
        }

        private bool HasTypeHeader(TypeDeclarationSyntax type)
        {
            if (!Real(type.Name) || Intrinsic(type.Name.Text) || type.Name.Text is "var" or "type")
                return false;
            if (type.Kind == DeclarationKind.Nominal)
                return type.UnderlyingType?.Text == "int" && Complete(type);

            var last = type.Interfaces.IsEmpty ? type.Name : type.Interfaces[^1];
            var brace = tree.FindToken(last.Span.End);
            return brace.Kind == TokenKind.OpenBrace && Intact(type.Span.Start, brace.Span.End);
        }

        private bool HasSignature(FunctionSyntax fn)
        {
            if (!Real(fn.Name) || fn.ReturnType != null && Intrinsic(fn.Name.Text)) return false;
            var open = tree.FindToken(fn.Name.Span.End);
            if (fn.ConstantKeyword != null)
                return fn.ReturnType is { } type && Real(type) && open.Kind == TokenKind.Equal &&
                    Intact(fn.Span.Start, open.Span.End);
            if (open.Kind != TokenKind.OpenParen) return false;
            var close = tree.FindToken(fn.Parameters.IsEmpty ? open.Span.End : fn.Parameters[^1].Span.End);
            return close.Kind == TokenKind.CloseParen && Intact(fn.Span.Start, close.Span.End)
                && fn.Parameters.All(Real)
                && fn.Parameters.DistinctBy(p => p.Text, StringComparer.Ordinal).Count() == fn.Parameters.Length;
        }

        public void Build()
        {
            foreach (var type in tree.Root.Types)
                if (HasTypeHeader(type)) Declare(globals, type.Name, SymbolKind.Type, 0, eof);
            foreach (var fn in tree.Root.Functions)
                if (HasSignature(fn)) Declare(globals, fn.Name,
                    fn.ConstantKeyword == null ? SymbolKind.Function : SymbolKind.Constant, 0, eof);
            Publish(globals);

            foreach (var type in tree.Root.Types)
            {
                foreach (var contract in type.Interfaces) TypeUse(contract);
                foreach (var alternative in type.Cases)
                {
                    foreach (var parameter in alternative.Parameters) TypeUse(parameter.Type);
                    if (Symbols.ContainsKey(type.Name.Span.Start) && Complete(alternative))
                        Member(type.Name.Text, alternative.Name, SymbolKind.Function);
                }
                foreach (var field in type.Fields)
                {
                    TypeUse(field.Type);
                    if (Real(type.Name) && Symbols.ContainsKey(type.Name.Span.Start) && Complete(field))
                        Member(type.Name.Text, field.Name, SymbolKind.Field);
                }
            }
            foreach (var fn in tree.Root.Functions)
                if (Real(fn.Name) && Symbols.ContainsKey(fn.Name.Span.Start))
                    foreach (var port in fn.Returns)
                        if (Real(port.Value.Name) && Intact(port.Span.Start, port.Span.End))
                            Member(fn.Name.Text, port.Name, SymbolKind.ResultPort);
            foreach (var member in members.Values)
                if (member != null) Symbols[member.Definition.Start] = member;

            foreach (var fn in tree.Root.Functions) Function(fn);
            foreach (var type in tree.Root.Types)
                foreach (var method in type.Members) Function(method);
        }

        private void TypeUse(SyntaxToken token)
        {
            if (Real(token) && globals.GetValueOrDefault(token.Text) is { Symbol.Kind: SymbolKind.Type } type)
                Symbols[token.Span.Start] = type.Symbol;
        }

        private bool Complete(SyntaxNode node) => node.Span.Length > 0 &&
            tree.FindToken(node.Span.End - 1).Kind == TokenKind.Semicolon && Intact(node.Span.Start, node.Span.End);

        private int ScopeEnd(SyntaxNode node) =>
            node.Span.End == eof && unfinished ? eof : node.Span.End - 1;

        // The first real delimiter separates siblings. A recovered arm can
        // instead end at an inserted brace just before a different statement.
        private int ArmEnd(ImmutableArray<StatementSyntax> body, SyntaxNode arm, int through)
        {
            if (body.IsEmpty) return through;
            int i = Array.BinarySearch(boundaries, body[^1].Span.End);
            int delimiter = boundaries[i < 0 ? ~i : i];
            return Math.Min(Math.Min(through, ScopeEnd(arm)), delimiter);
        }

        // Parameter declarations are navigable in the signature. Their values
        // enter scope together at a parsed precondition or the start of the body.
        private int ParameterScopeStart(FunctionSyntax fn)
        {
            if (fn.Requires is { } condition && condition.Span.Length > 0 &&
                condition.Span.Start >= fn.Parameters[^1].Span.End && condition.Span.End <= fn.Span.End &&
                Intact(condition.Span.Start, condition.Span.End))
                return condition.Span.Start;
            // A parameterless record method has only the implicit self,
            // anchored at the operation keyword before the method name.
            var next = tree.FindToken(fn.Parameters[^1].Span.End);
            if (fn.Parameters[^1].Span.Start < fn.Name.Span.Start)
            {
                next = tree.FindToken(fn.Name.Span.End);
                if (next.Kind == TokenKind.OpenParen) next = tree.FindToken(next.Span.End);
            }
            if (next.Kind == TokenKind.Comma) next = tree.FindToken(next.Span.End);
            if (next.Kind == TokenKind.CloseParen) next = tree.FindToken(next.Span.End);
            if (next.Kind == TokenKind.OpenBrace) return next.Span.End;
            // A missing opening brace can still leave a recovered body.
            if (next.Kind == TokenKind.Return) return next.Span.Start;
            if (!fn.Body.IsEmpty) return fn.Body[0].Span.Start;
            return fn.ConditionalReturn?.Span.Start ?? int.MaxValue;
        }

        private void Function(FunctionSyntax fn)
        {
            bool typed = fn.ReturnType != null;
            if (fn.ReturnType != null) TypeUse(fn.ReturnType);
            foreach (var type in fn.ParameterTypes) TypeUse(type);

            var locals = new Dictionary<string, Binding?>(StringComparer.Ordinal);
            var parents = new Stack<Dictionary<string, Binding?>>();
            var lexical = new Dictionary<string, List<Binding>>(StringComparer.Ordinal);
            int end = ScopeEnd(fn);
            int start = fn.Parameters.IsEmpty ? 0 : ParameterScopeStart(fn);
            for (int i = 0; i < fn.Parameters.Length; i++)
            {
                var parameter = fn.Parameters[i];
                if (ShadowsGlobal(parameter)) continue;
                Declare(locals, parameter, SymbolKind.Parameter, start, end,
                    i < fn.ParameterTypes.Length ? fn.ParameterTypes[i].Text : null);
            }
            // Schedule declarations in lexical order, including the point at
            // which each nested scope publishes its names and restores its parent.
            var pending = new Stack<Action>();
            if (fn.ConditionalReturn is { } choice) pending.Push(() => CollectArms(choice, end));
            Collect(fn.Body, end);
            while (pending.TryPop(out var visit)) visit();

            // A switch binding is visible only inside its own value.
            // Statement and lambda scopes have already been indexed, so a
            // sibling can reuse a name without inheriting the previous case.
            foreach (var arm in fn.DescendantNodes().OfType<SwitchArmSyntax>())
            {
                if (arm.Value.Span.Length == 0 || !Intact(arm.Case.Span.Start, arm.Value.Span.Start)) continue;
                var declarations = new Dictionary<string, Binding?>(StringComparer.Ordinal);
                foreach (var name in arm.Bindings)
                    if (!ShadowsGlobal(name) && Local(name) == null)
                        Declare(declarations, name, SymbolKind.Local, arm.Value.Span.Start, arm.Value.Span.End);
                Publish(declarations);
                foreach (var (id, entry) in declarations)
                {
                    if (entry == null) continue;
                    if (!lexical.TryGetValue(id, out var siblings)) lexical[id] = siblings = [];
                    int i = siblings.FindLastIndex(b => b.From <= entry.Value.From);
                    siblings.Insert(i + 1, entry.Value);
                }
            }

            void CollectArms(ConditionalReturnSyntax branch, int through)
            {
                pending.Push(() => CollectArm(branch.Else, through));
                CollectArm(branch.Then, through);
            }

            void CollectArm(ReturnArmSyntax arm, int through)
            {
                // A nested choice owns its internal braces. The outer locals
                // remain visible through both alternatives of that choice.
                int limit = arm.ConditionalReturn != null || arm.Expression != null
                    ? Math.Min(through, ScopeEnd(arm)) : ArmEnd(arm.Body, arm, through);
                EnterScope();
                pending.Push(LeaveScope);
                if (arm.ConditionalReturn is { } nested) pending.Push(() => CollectArms(nested, limit));
                Collect(arm.Body, limit);
            }
            Publish(locals);

            // Walk uses separately so a broken initializer can still refer to
            // earlier values, and duplicates are known before any use resolves.
            ArgumentSyntax? resource = null;
            foreach (var node in fn.DescendantNodes())
            {
                var write = node switch { AssignmentSyntax a => a.Name, LoopSyntax l => l.Target, _ => null };
                if (write != null && Real(write) && Local(write) is { Symbol.Kind: SymbolKind.Local } target &&
                    target.Visible(write.Span.Start))
                    Symbols[write.Span.Start] = target.Symbol;
                else if (node is TypeTestExpressionSyntax test) TypeUse(test.Target);
                else if (node is ConditionSyntax { TestType: { } targetType }) TypeUse(targetType);
                else if (node is InvocationSyntax call)
                {
                    if (!call.IsCall && call.Name.Text is "read" or "write" && !call.Arguments.IsEmpty)
                        resource = call.Arguments[0];
                    // Selectors are resolved against a receiver, never against
                    // an unrelated free function that happens to share a name.
                    if (typed && !call.IsMember && Real(call.Name) &&
                        Local(call.Name) is { Symbol.Kind: SymbolKind.Function } targetFunction &&
                        targetFunction.Visible(call.Name.Span.Start))
                        Symbols[call.Name.Span.Start] = targetFunction.Symbol;
                    else if (!call.IsMember && Real(call.Name) && globals.GetValueOrDefault(call.Name.Text) is { } callee &&
                        (typed && callee.Symbol.Kind != SymbolKind.Constant ||
                            call.IsCall && callee.Symbol.Kind == SymbolKind.Function))
                        Symbols[call.Name.Span.Start] = callee.Symbol;
                }
                else if (node is ReferenceSyntax reference && !ReferenceEquals(reference, resource) &&
                    Real(reference.Name) && Local(reference.Name) is { } local &&
                    local.Symbol.Kind != SymbolKind.Block && local.Visible(reference.Name.Span.Start))
                {
                    Symbols[reference.Name.Span.Start] = local.Symbol;
                    if (reference.Port is { } port && Real(port) && local.Owner != null &&
                        members.GetValueOrDefault((local.Owner, port.Text)) is { } member &&
                        member.Kind == (typed ? SymbolKind.Field : SymbolKind.ResultPort))
                        Symbols[port.Span.Start] = member;
                }
                else if (typed && node is ReferenceSyntax { Port: null } value &&
                    !ReferenceEquals(value, resource) && Real(value.Name) &&
                    globals.GetValueOrDefault(value.Name.Text) is { Symbol.Kind: SymbolKind.Constant } constant)
                    Symbols[value.Name.Span.Start] = constant.Symbol;
            }

            Binding? Local(SyntaxToken token)
            {
                // Sibling declarations of the same name have disjoint ranges.
                // Scope lookup never chooses a sibling by textual proximity.
                if (lexical.TryGetValue(token.Text, out var candidates))
                {
                    int start = 0, end = candidates.Count;
                    while (start < end)
                    {
                        int mid = (start + end) / 2;
                        var candidate = candidates[mid];
                        if (candidate.Visible(token.Span.Start)) return candidate;
                        if (candidate.From > token.Span.Start) end = mid;
                        else start = mid + 1;
                    }
                }
                return locals.GetValueOrDefault(token.Text);
            }

            void EnterScope()
            {
                parents.Push(locals);
                locals = new(StringComparer.Ordinal);
            }

            void LeaveScope()
            {
                Publish(locals);
                foreach (var (name, local) in locals)
                {
                    if (local == null) continue;
                    if (!lexical.TryGetValue(name, out var list)) lexical[name] = list = [];
                    list.Add(local.Value);
                }
                locals = parents.Pop();
            }

            void Block(BlockSyntax block, int through, RepeatSyntax? loop = null)
            {
                int limit = Math.Min(ScopeEnd(block), through);
                EnterScope();
                if (loop != null && !ShadowsGlobal(loop.Name))
                {
                    Declare(locals, loop.Name, SymbolKind.Local, block.Name.Span.End, limit);
                    if (locals.GetValueOrDefault(loop.Name.Text) is { } item)
                        foreach (var token in new[] { loop.TestName, loop.IncrementName })
                            if (token != null && Real(token) && token.Text == loop.Name.Text)
                                Symbols[token.Span.Start] = item.Symbol;
                }
                pending.Push(LeaveScope);
                Collect(block.Statements, limit);
            }

            void CollectLoop(LoopSyntax loop, int through)
            {
                int limit = Math.Min(through, ScopeEnd(loop));
                EnterScope();
                if (!ShadowsGlobal(loop.Name))
                {
                    Declare(locals, loop.Name, SymbolKind.Local, loop.BodyStart, limit);
                    if (locals.GetValueOrDefault(loop.Name.Text) is { } index)
                        foreach (var token in new[] { loop.TestName, loop.IncrementName })
                            if (token != null && Real(token) && token.Text == loop.Name.Text)
                                Symbols[token.Span.Start] = index.Symbol;
                }
                pending.Push(LeaveScope);
                Collect(loop.Body, limit);
            }

            void CollectLambda(LambdaSyntax lambda, int through)
            {
                int limit = Math.Min(through, lambda.Block == null ? lambda.Span.End : ScopeEnd(lambda.Block));
                EnterScope();
                for (int i = 0; i < lambda.Parameters.Length; i++)
                {
                    var name = lambda.Parameters[i];
                    if (i >= lambda.ParameterTypes.Length || ShadowsGlobal(name)) continue;
                    var type = lambda.ParameterTypes[i];
                    TypeUse(type);
                    Declare(locals, name, SymbolKind.Parameter, lambda.Arrow.End, limit, type.Text);
                }
                pending.Push(LeaveScope);
                if (lambda.Block is { } body) Collect(body.Statements, limit);
            }

            bool ShadowsGlobal(SyntaxToken token) =>
                typed && (token.Text == "int" || globals.ContainsKey(token.Text) ||
                    parents.Any(parent => parent.ContainsKey(token.Text)));

            void Collect(ImmutableArray<StatementSyntax> statements, int through)
            {
                for (int i = statements.Length - 1; i >= 0; i--)
                {
                    var statement = statements[i];
                    pending.Push(() => Visit(statement, through));
                }
            }

            void Visit(StatementSyntax statement, int through)
            {
                if (statement is CallStatementSyntax or AssignmentSyntax or TransferSyntax or LoopExitSyntax) return;
                if (statement is BlockSyntax block)
                {
                    Block(block, through);
                    return;
                }
                if (statement is BranchSyntax choice)
                {
                    if (choice.Else != null) pending.Push(() => Block(choice.Else, through));
                    Block(choice.Then, through);
                    return;
                }
                if (statement is WhileSyntax whileLoop)
                {
                    Block(whileLoop.Body, through);
                    return;
                }
                if (statement is RepeatSyntax repeat)
                {
                    Block(repeat.Body, through, repeat);
                    return;
                }
                if (statement is LoopSyntax loop)
                {
                    CollectLoop(loop, through);
                    return;
                }
                if (statement is LetSyntax let)
                {
                    if (let.DeclaredType != null) TypeUse(let.DeclaredType);
                    if (let.Expression is LambdaSyntax lambda)
                    {
                        pending.Push(() =>
                        {
                            if (!ShadowsGlobal(let.Name) && Complete(let))
                                Declare(locals, let.Name, SymbolKind.Function, let.Span.End, through);
                        });
                        CollectLambda(lambda, through);
                        return;
                    }
                    if (ShadowsGlobal(let.Name) || !Complete(let) ||
                        typed && tree.FindToken(let.Span.Start).Kind == TokenKind.Let)
                        return;
                    string? owner = let.DeclaredType?.Text ??
                        (let.Expression is InvocationSyntax call && (typed || call.IsCall) ? call.Name.Text : null);
                    Declare(locals, let.Name, SymbolKind.Local, let.Span.End, through, owner);
                }
                else
                {
                    Declare(locals, statement.Name, SymbolKind.Block, statement.Span.End, through);
                    if (statement is RegionSyntax region) Collect(region.Body, through);
                    else if (statement is IfSyntax branch)
                    {
                        if (branch.Else is { } other) Collect(other, ArmEnd(other, branch, through));
                        Collect(branch.Body, ArmEnd(branch.Body, branch, through));
                    }
                }
            }
        }
    }
}
