// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

namespace Monad.Editor;

internal sealed partial class Document
{
    private sealed class StatementSites
    {
        public HashSet<TextSpan> Writes { get; } = [];
        public Dictionary<TextSpan, (SyntaxToken Operator, TextSpan Span)> Operators { get; } = [];
        public Dictionary<TextSpan, (SyntaxToken Keyword, SyntaxToken Item)> ItemTypes { get; } = [];
        public HashSet<TextSpan> Items { get; } = [];
        public Dictionary<TextSpan, string> OpenTypes { get; } = [];
        public Dictionary<TextSpan, string> OpenAliases { get; } = [];
        public Dictionary<TextSpan, SymbolInfo> OpenAnnotations { get; } = [];
    }

    private StatementSites? statementSites;
    private StatementSites Statements => statementSites ??= IndexStatements();

    private StatementSites IndexStatements()
    {
        var sites = new StatementSites();
        foreach (var node in Tree.Root.DescendantNodes())
        {
            switch (node)
            {
                case AssignmentSyntax update:
                    sites.Writes.Add(update.Name.Span);
                    break;
                case LoopSyntax simple:
                    sites.Writes.Add(simple.Target.Span);
                    Header(simple.Keyword, simple.DeclaredType, simple.Name);
                    break;
                case RepeatSyntax block:
                    Header(block.Keyword, block.DeclaredType, block.Name);
                    break;
                case BinaryExpressionSyntax { Operator: var op, UpdateSuffix: { } suffix }:
                    // Both source tokens share a range, including the second
                    // sign in x++ where the binder projects an implicit one.
                    sites.Operators[op.Span] = sites.Operators[suffix.Span] =
                        (op, TextSpan.FromBounds(op.Span.Start, suffix.Span.End));
                    break;
            }
        }
        // A template span can correspond to zero or many specializations.
        // The open checker allows one alias of an array or projection.
        // The loop source identifies it even when the accumulator is also
        // an array. Keep these syntax sites separate from package validity.
        if (HasGenerics)
            foreach (var fn in Tree.Root.Functions)
            {
                if (fn.TypeParameter is not { } parameter || parameter.Text.Contains(',')) continue;
                switch (fn.Body)
                {
                    case [.., LoopSyntax { Keyword.Text: "foreach" } loop]:
                        OpenItem(loop.Keyword, loop.Name, loop.DeclaredType, parameter, loop.Source, fn.Body.AsSpan());
                        Accumulator(fn, fn.Body.AsSpan(), loop.Target, fn.ScalarReturn);
                        break;
                    case [BlockSyntax { Statements: [.., RepeatSyntax { Keyword.Text: "foreach" } repeat, _] } block]:
                        OpenItem(repeat.Keyword, repeat.Name, repeat.DeclaredType, parameter, repeat.Source, block.Statements.AsSpan());
                        if (repeat.Body.Statements is [BranchSyntax { Then.Statements: [AssignmentSyntax update] }] &&
                            block.Statements[^1] is TransferSyntax { Kind: Transfer.Return } exit)
                            Accumulator(fn, block.Statements.AsSpan(), update.Name,
                                (exit.Value as ReferenceExpressionSyntax)?.Reference);
                        break;
                }
            }
        return sites;

        void Accumulator(FunctionSyntax fn, ReadOnlySpan<StatementSyntax> body, SyntaxToken target, ReferenceSyntax? result)
        {
            foreach (var statement in body)
                if (statement is LetSyntax seed && seed.Name.Text == target.Text &&
                    AccumulatorType(fn, seed, result) is { } type)
                    sites.OpenTypes[seed.Name.Span] = type;
        }

        // Only a bare return identifies the result type with the accumulator.
        // A projection (state.field), wrapper or Count may have a different type.
        static string? AccumulatorType(FunctionSyntax fn, LetSyntax seed, ReferenceSyntax? returned)
        {
            if (returned is { Port: null } result && result.Name.Text == seed.Name.Text)
                return fn.ReturnType?.Text;
            if (seed.DeclaredType != null) return seed.DeclaredType.Text;
            if (seed.Expression is InvocationSyntax { Arguments.IsEmpty: true } init && ArrayElement(init.Name.Text) != null)
                return init.Name.Text;
            if (seed.Expression is ReferenceExpressionSyntax { Reference: { Port: null } input })
                for (int i = 0; i < fn.Parameters.Length && i < fn.ParameterTypes.Length; i++)
                    if (fn.Parameters[i].Text == input.Name.Text) return fn.ParameterTypes[i].Text;
            return null;
        }

        void OpenItem(SyntaxToken keyword, SyntaxToken name, SyntaxToken? annotation, SyntaxToken parameter,
            ExpressionSyntax source, ReadOnlySpan<StatementSyntax> body)
        {
            sites.OpenTypes[keyword.Span] = parameter.Text + "[]";
            sites.OpenTypes[name.Span] = parameter.Text;
            if (annotation?.Text == parameter.Text)
                sites.OpenAnnotations[annotation.Span] = new(parameter.Text, SymbolKind.Type, parameter.Span);

            if (source is not ReferenceExpressionSyntax { Reference: { Port: null } receiver }) return;
            foreach (var statement in body)
            {
                if (statement is not LetSyntax local || local.Name.Text != receiver.Name.Text) continue;
                // Use the checked source tokens, never the body of the helper
                // or a closed specialization at the same span.
                string? origin = local.Expression switch
                {
                    ReferenceExpressionSyntax { Reference: var input } => input.Port == null
                        ? input.Name.Text : $"{input.Name.Text}.{input.Port.Text}",
                    InvocationSyntax { TypeArgument: { } type, Arguments: [ReferenceSyntax argument] } call =>
                        $"{call.Name.Text}<{type.Text}>({argument.Name.Text})",
                    _ => null
                };
                if (origin == null) continue;
                sites.OpenTypes[local.Name.Span] = sites.OpenTypes[keyword.Span];
                sites.OpenAliases[local.Name.Span] = origin;
            }
        }

        void Header(SyntaxToken keyword, SyntaxToken? type, SyntaxToken item)
        {
            if (keyword.Text != "foreach" || item.IsMissing) return;
            if (type == null)
            {
                int i = PreviousToken(item.Span.Start);
                if (i < 0 || Tree.Tokens[i].Text != "var") return;
                type = Tree.Tokens[i];
            }
            sites.ItemTypes[type.Span] = (keyword, item);
            sites.Items.Add(item.Span);
        }
    }

    private object? CompoundLookup(SyntaxToken token, bool definition)
    {
        if (!VerifiedGive || !Statements.Operators.TryGetValue(token.Span, out var site)) return null;
        var (op, span) = site;
        var choice = SelectionAt(op.Span);
        if (definition) return choice == null ? null : OperatorDefinition(choice);
        var spelling = Source.Text[span.Start..span.End];
        string help = spelling switch
        {
            "++" => "Increase the current integer by one.",
            "--" => "Decrease the current integer by one.",
            _ when AppendsInt(op) => "Append the integer as decimal text using invariant FormatInt.",
            _ when choice != null => choice.Signature + ".",
            _ => $"Apply {op.Text} to the current value and the entire right expression."
        };
        return Hover(token with { Span = span }, $"Give · {spelling} · {help} Store the result in the same binding.");
    }

    // Only the receiver fact distinguishes int[] from bytes, or char[] from text.
    private string? IterationArray(SyntaxToken keyword) =>
        VerifiedGive && LocalTypeAt(keyword.Span) is { } type && ArrayElement(type) != null ? type : null;

    private object? ForeachFix(int start, int end)
    {
        if (!IsGive || diagnostics is not [{ Code: "GV2034" } issue] || package != null || IsFrozen ||
            Tree.Tokens.Length > 8192 || !Tree.Diagnostics.IsEmpty || !Tree.Root.Theorems.IsEmpty || HasGenerics) return null;
        var span = issue.Span;
        if (span.Start > end || span.End < start || !Statements.ItemTypes.TryGetValue(span, out var header) ||
            Tree.FindToken(span.Start).Text == "var") return null;

        // GV2034 also covers invalid sequences and changing loop bounds.
        // Require an exact type-token match and a valid, rechecked snapshot.
        const string replacement = "var";
        var candidate = new Document(uri, version, Source.WithChanges([new(span, replacement)]).Text, Selection, Manifest);
        var annotation = new TextSpan(span.Start, replacement.Length);
        if (!candidate.OrdinaryGive || !candidate.Statements.ItemTypes.TryGetValue(annotation, out var repaired) ||
            repaired.Item.Text != header.Item.Text || candidate.LocalTypeAt(repaired.Item.Span) == null) return null;
        var change = new { range = Range(span), newText = replacement };
        var edit = new { textDocument = new { uri, version }, edits = new[] { change } };
        return new { title = "Infer the foreach item type with var", kind = "quickfix",
            edit = new { documentChanges = new[] { edit } } };
    }
}
