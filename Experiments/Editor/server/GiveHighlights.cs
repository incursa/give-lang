// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Monad.Compiler;
using Monad.MapExecution;
using static Monad.Compiler.TokenKind;

namespace Monad.Editor;

internal sealed partial class Document
{
    // Keep the existing mut keyword and modification indices stable.
    public static readonly string[] TokenTypes = ["keyword", "variable", "parameter", "function", "type", "property", "method", "operator"];
    public static readonly string[] TokenModifiers = ["modification", "declaration", "readonly"];

    private Dictionary<TextSpan, SymbolInfo>? members;
    private Dictionary<TextSpan, SymbolInfo>? boundOperationSites;
    private Dictionary<TextSpan, SymbolInfo>? boundFieldSites;

    // A verified standalone tree keeps inherited fields on their original
    // declarations. Index actual field reads once, including the short x.y
    // representation. A member invocation has a separate binding.
    private Dictionary<TextSpan, SymbolInfo> BoundFields()
    {
        var sites = new Dictionary<TextSpan, SymbolInfo>();
        var owners = new HashSet<TypeDeclarationSyntax>(ReferenceEqualityComparer.Instance);
        foreach (var owner in Tree.Root.Types)
        {
            owners.Add(owner);
            foreach (var field in owner.Fields)
                sites[field.Name.Span] = new(field.Name.Text, SymbolKind.Field, field.Name.Span);
        }
        if (sites.Count == 0) return sites;
        foreach (var node in Tree.Root.DescendantNodes())
        {
            if (node is FieldExpressionSyntax access)
                Add(access.Receiver, access.Receiver.Span.End, access.Field);
            else if (node is ReferenceSyntax { Port: { } port } reference)
                Add(reference, reference.Name.Span.Start, port);
        }
        return sites;

        void Add(SyntaxNode receiver, int through, SyntaxToken selector)
        {
            if (InVerifiedTemplate(selector.Span) ||
                ValueHint(receiver, through).Owner is not { } owner || !owners.Contains(owner)) return;
            if (FieldDeclaration(owner, selector.Text) is { } declaration &&
                sites.TryGetValue(declaration.Field.Name.Span, out var symbol))
                sites[selector.Span] = symbol;
        }
    }

    // Beyond the full highlighting budget, standalone references can still
    // use the checked call table. Index declarations once per snapshot instead
    // of walking every selector or inferring the owner from its spelling.
    private Dictionary<TextSpan, SymbolInfo> BoundOperations()
    {
        var sites = new Dictionary<TextSpan, SymbolInfo>();
        var operations = new Dictionary<(string Owner, string Name), SymbolInfo?>();
        foreach (var owner in Tree.Root.Types)
        foreach (var fn in owner.Members)
        {
            if (fn.OperatorToken != null) continue;
            var symbol = new SymbolInfo(fn.Name.Text, SymbolKind.Function, fn.Name.Span);
            sites[fn.Name.Span] = symbol;
            var key = (owner.Name.Text, fn.Name.Text);
            if (!operations.TryAdd(key, symbol)) operations[key] = null;
        }
        if (operations.Count == 0) return sites;
        foreach (var (span, call) in boundCalls)
        {
            if (call.DeclaringType is not { } owner ||
                call.Namespace != null && call.Namespace != Tree.Namespace ||
                operations.GetValueOrDefault((owner, call.Name)) is not { } symbol ||
                ContractAt(span) != null || InVerifiedTemplate(span)) continue;
            sites[span] = symbol;
        }
        return sites;
    }

    private Dictionary<TextSpan, SymbolInfo> LocalMembers()
    {
        var result = package == null && VerifiedGive ? BoundFields() : new Dictionary<TextSpan, SymbolInfo>();
        if (Tree.Root.Types.IsEmpty) return result;
        foreach (var owner in Tree.Root.Types)
        foreach (var fn in owner.Members)
            if (fn.OperatorToken == null)
                result[fn.Name.Span] = new(fn.Name.Text, SymbolKind.Function, fn.Name.Span);
        // Resolve selectors with the same receiver lookup used by F12.
        for (int i = 1; i < Tree.Tokens.Length; ++i)
        {
            var name = Tree.Tokens[i];
            if (name.Kind != Identifier || Tree.Tokens[i - 1].Kind != Dot || result.ContainsKey(name.Span) ||
                GiveReceiver(i - 1) is not { } owner || !Tree.Root.Types.Any(t => ReferenceEquals(t, owner))) continue;
            if (GiveMethod(owner, name) is { } method)
                result[name.Span] = new(name.Text, SymbolKind.Function, method.Name.Span);
            else if (owner.Fields.FirstOrDefault(f => f.Name.Text == name.Text) is { } field)
                result[name.Span] = new(name.Text, SymbolKind.Field, field.Name.Span);
        }
        return result;
    }

    private SymbolInfo? OrdinarySymbol(SyntaxToken token) =>
        AlternativeAt(token)?.Symbol ?? (members ??= LocalMembers()).GetValueOrDefault(token.Span) ?? SymbolAt(token.Span.Start);

    private bool MethodToken(SyntaxToken token, SymbolInfo symbol, bool local)
    {
        if (local) return (members ??= LocalMembers()).ContainsKey(symbol.Definition);
        return Tree.FindNode(token.Span.Start) is InvocationSyntax call && call.Name.Span == token.Span &&
            CallBinding(call)?.DeclaringType != null;
    }

    private bool IsWrite(TextSpan span) => Statements.Writes.Contains(span);

    public object[] Highlights(JsonElement position)
    {
        if (!OrdinaryGive) return [];
        int offset = Offset(position);
        var token = Tree.FindToken(offset);
        if (offset < token.Span.Start || token.Kind != Identifier || OrdinarySymbol(token) is not { } symbol) return [];
        return Tree.Tokens.Where(t => t.Kind == Identifier && t.Text == symbol.Name && OrdinarySymbol(t) == symbol)
            .Select(t => (object)new { range = Range(t.Span), kind = t.Span == symbol.Definition || IsWrite(t.Span) ? 3 : 2 })
            .ToArray();
    }

    public object GiveTokens()
    {
        var data = new List<int>();
        if (!IsGive || !VerifiedGive) return new { data };
        int line = 0, column = 0;
        bool ordinary = OrdinaryGive;
        // A verified package is eligible for read-only classification. It
        // does not make local rename, formatting or editing rules applicable.
        bool bound = package?.BoundEntries(uri) != null && Tree.Root.Theorems.IsEmpty &&
            Tree.Tokens.Length <= 8192;
        foreach (var token in Tree.Tokens)
        {
            int type, modifiers;
            int length = token.Span.Length;
            if (Statements.Operators.TryGetValue(token.Span, out var site))
            {
                if (token.Span != site.Operator.Span) continue;
                length = site.Span.Length;
                type = 7;
                modifiers = 0;
            }
            else if (Statements.ItemTypes.ContainsKey(token.Span))
            {
                type = token.Text == "var" ? 0 : 4;
                modifiers = 0;
            }
            else if (AppendsInt(token))
            {
                type = 7;
                modifiers = 0;
            }
            else if (token.Kind != Identifier) continue;
            else if ((ordinary || bound) && (Alternatives()?.Keywords.Contains(token.Span) == true ||
                token.Text == "while" && Tree.FindNode(token.Span.Start) is WhileSyntax cursor &&
                cursor.Name.Span == token.Span))
            {
                type = 0;
                modifiers = 0;
            }
            else if ((ordinary || bound) && KeyAt(token.Span) is { } clause &&
                token.Span == clause.Keyword.Span && KeyField(clause) != null)
            {
                type = 0;
                modifiers = 0;
            }
            else if (HasUpdates && Updates.Tokens.TryGetValue(token.Span.Start, out var mark))
            {
                type = mark.Write ? 1 : 0;
                modifiers = mark.Write ? 1 : 0;
            }
            else if (ordinary && Tree.ImportsConsole && Tree.FindNode(token.Span.Start) is InvocationSyntax call &&
                call.IsMember && call.Name.Span == token.Span && ConsoleOperations.Find("Console." + token.Text) != null &&
                PreviousToken(token.Span.Start) is var dot && dot > 0 && Tree.Tokens[dot-1].Text == "Console")
            {
                type = 6;
                modifiers = 0;
            }
            else if (ordinary || bound)
            {
                string owner = uri;
                var symbol = ordinary ? OrdinarySymbol(token) : ReferenceAt(token.Span.Start, out owner);
                if (symbol == null || symbol.Name != token.Text || symbol.Definition.Length == 0) continue;
                // Source offsets only identify a declaration within its own
                // file, including when a sealed dependency has the same offsets.
                bool local = owner == uri;
                type = symbol.Kind switch
                {
                    SymbolKind.Local or SymbolKind.Constant => 1,
                    SymbolKind.Parameter => 2,
                    SymbolKind.Function => MethodToken(token, symbol, local) ? 6 : 3,
                    SymbolKind.Type => 4,
                    SymbolKind.Field => 5,
                    _ => -1
                };
                if (type < 0) continue;
                modifiers = !local ? 0 : token.Span == symbol.Definition ? 2 : IsWrite(token.Span) ? 1 : 0;
                if (symbol.Kind is SymbolKind.Constant or SymbolKind.Field || local && Statements.Items.Contains(symbol.Definition))
                    modifiers |= 4;
            }
            else continue;
            var (next, start) = Source.GetLinePosition(token.Span.Start);
            data.AddRange([next - line, next == line ? start - column : start, length, type, modifiers]);
            (line,column) = (next,start);
        }
        return new { data };
    }
}
