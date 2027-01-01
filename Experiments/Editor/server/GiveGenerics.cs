// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Compiler;
using Monad.Computation;

namespace Monad.Editor;

internal sealed partial class Document
{
    // EditorModel expects '(' after a function name. Index the extra Give
    // tokens on this snapshot, before the compiler closes private helpers.
    private bool? usesGenerics;
    private bool HasGenerics => usesGenerics ??= templates != null || Tree.Root.UsesClosedGenerics;
    private bool VerifiedGive => package?.Valid ?? diagnostics.IsEmpty;

    private ImmutableDictionary<TextSpan, GiveCallInfo> boundCalls = ImmutableDictionary<TextSpan, GiveCallInfo>.Empty;
    private ImmutableDictionary<TextSpan, string> inferredArguments = ImmutableDictionary<TextSpan, string>.Empty;
    private string? InferredArgumentAt(TextSpan span) => !VerifiedGive ? null :
        Tree.FindNode(span.Start) is InvocationSyntax call && call.Name.Span == span &&
        CallBinding(call) is { Inferred: true } verified ? verified.TypeArgument : package == null
        ? inferredArguments.GetValueOrDefault(span) : package.Current?.InferredArgumentAt(uri, span);

    // Only signature formatting sees this substitution. Never index an
    // inferred type name as a written reference at the callee's position.
    private SyntaxToken? SignatureArgument(InvocationSyntax call) => !VerifiedGive ? null :
        call.TypeArgument ?? (InferredArgumentAt(call.Name.Span) is { } actual ? call.Name with { Text = actual } : null);

    private Dictionary<TextSpan, SymbolInfo>? genericSymbols;
    private SymbolInfo? GenericSymbolAt(int offset)
    {
        if (!HasGenerics) return null;
        var token = Tree.FindToken(offset);
        if (token.Kind != TokenKind.Identifier || offset < token.Span.Start) return null;
        // An unchanged library can outlive a failed consumer edit. Check
        // validity here, outside the per-syntax declaration cache.
        if (VerifiedGive && Statements.OpenAnnotations.TryGetValue(token.Span, out var annotation)) return annotation;
        if (VerifiedGive && (callbackSymbols ??= IndexCallbacks()).TryGetValue(token.Span, out var local)) return local;
        var symbol = (genericSymbols ??= IndexGenerics()).GetValueOrDefault(token.Span);
        // A bare invocation can also be an ordinary call. Its spelling alone
        // must not turn a rejected use into a reference to a template.
        if (symbol is { Kind: SymbolKind.Function } && symbol.Definition != token.Span &&
            InferredArgumentAt(token.Span) == null && Tree.FindNode(token.Span.Start) is InvocationSyntax { TypeArgument: null })
            return null;
        return symbol;
    }

    // A failed package loses its imported angle grammar. The recovering parser
    // can read Pair<K,V>(...) as Pair < K and bind Pair to the very declaration
    // rejected by the binder. Keep ordinary comparisons and other locals intact.
    private bool ConflictingPairUse(int offset, SymbolInfo? symbol)
    {
        if (symbol is not { Kind: SymbolKind.Local or SymbolKind.Parameter } || Tree.Diagnostics.IsEmpty ||
            package?.Problem(uri) is not { Code: "MS5104" } issue || issue.Span != symbol.Definition) return false;
        var token = Tree.FindToken(offset);
        if (token.Span == symbol.Definition) return false;
        // A nested type can start in either slot. The comma may have been
        // consumed as a value separator by a surrounding call.
        var tail = Tree.Tokens.AsSpan()[(PreviousToken(token.Span.End) + 1)..];
        if (tail is not [{ Kind: TokenKind.Less }, { Kind: TokenKind.Identifier }, ..]) return false;
        return tail[2..] is [{ Kind: TokenKind.Less }, ..] or
            [{ Kind: TokenKind.Comma }, { Kind: TokenKind.Identifier }, { Kind: TokenKind.Less }, ..] or
            [{ Kind: TokenKind.Comma }, { Kind: TokenKind.Identifier }, { Kind: TokenKind.Greater }, { Kind: TokenKind.OpenParen }, ..];
    }

    // Inline expression parameters exist only inside their own body. Open
    // generic helpers can also invoke a typed predicate parameter directly.
    private Dictionary<TextSpan, SymbolInfo>? callbackSymbols;
    private Dictionary<TextSpan, SymbolInfo> IndexCallbacks()
    {
        var symbols = new Dictionary<TextSpan, SymbolInfo>();
        foreach (var fn in Tree.Root.Functions.Concat(Tree.Root.Types.SelectMany(t => t.Members)))
        foreach (var node in fn.DescendantNodes())
        {
            if (node is ComputedArgumentSyntax { Expression: LambdaSyntax { Parameters: [var parameter], Expression: not null } lambda })
            {
                var binding = new SymbolInfo(parameter.Text, SymbolKind.Parameter, parameter.Span);
                symbols[parameter.Span] = binding;
                foreach (var use in lambda.DescendantNodes().OfType<ReferenceSyntax>())
                    if (use.Name.Text == parameter.Text) symbols[use.Name.Span] = binding;
            }
            if (node is not InvocationSyntax { IsMember: false, TypeArgument: null } call || fn.TypeParameter == null) continue;
            for (int i = 0; i < fn.Parameters.Length; i++)
                if (fn.ParameterTypes[i].Text == "bool(int)" && call.Name.Text == fn.Parameters[i].Text)
                    symbols[call.Name.Span] = new(call.Name.Text, SymbolKind.Parameter, fn.Parameters[i].Span);
        }
        return symbols;
    }

    private Dictionary<TextSpan, SymbolInfo> IndexGenerics()
    {
        var symbols = new Dictionary<TextSpan, SymbolInfo>();
        var helpers = Tree.Root.Functions.GroupBy(f => f.Name.Text)
            .Where(g => g.Count() == 1 && g.First().TypeParameter != null && !g.First().Name.IsMissing)
            .ToDictionary(g => g.Key, g => new SymbolInfo(g.Key, SymbolKind.Function, g.First().Name.Span));
        var records = Tree.Root.Types.Where(t => t.Kind == DeclarationKind.Record && !t.Name.IsMissing)
            .GroupBy(t => t.Name.Text).Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => new SymbolInfo(g.Key, SymbolKind.Type, g.First().Name.Span));
        foreach (var type in Tree.Root.Types)
        {
            // A closed application can also be a field of an ordinary record.
            // Index its physical names before the enclosing parameter binds T.
            foreach (var field in type.Fields)
                if (field.Type.Text.Contains('<')) IndexRecordSlot(field.Type, records, symbols);
            if (type.TypeParameter is not { } variable || !records.TryGetValue(type.Name.Text, out var record)) continue;
            symbols[type.Name.Span] = record;
            var parameters = DeclareParameters(variable, symbols);
            foreach (var field in type.Fields)
            {
                IndexOpenSlot(field.Type, parameters, symbols);
                symbols[field.Name.Span] = new(field.Name.Text, SymbolKind.Field, field.Name.Span);
            }
        }
        foreach (var fn in Tree.Root.Functions)
        {
            if (fn.ReturnType is { } result && result.Text.Contains('<')) IndexRecordSlot(result, records, symbols);
            foreach (var input in fn.ParameterTypes)
                if (input.Text.Contains('<')) IndexRecordSlot(input, records, symbols);
            var locals = fn.DescendantNodes().OfType<LetSyntax>()
                .Select(let => let.DeclaredType).OfType<SyntaxToken>().ToArray();
            foreach (var local in locals)
                if (local.Text.Contains('<')) IndexRecordSlot(local, records, symbols);
            if (fn.TypeParameter is not { IsMissing: false } parameter) continue;
            if (helpers.TryGetValue(fn.Name.Text, out var helper)) symbols[fn.Name.Span] = helper;
            var parameters = DeclareParameters(parameter, symbols);
            if (fn.ReturnType != null) IndexOpenSlot(fn.ReturnType, parameters, symbols);
            foreach (var token in fn.ParameterTypes.Concat(locals)) IndexOpenSlot(token, parameters, symbols);
            foreach (var call in fn.DescendantNodes().OfType<InvocationSyntax>())
            {
                if (call.TypeArgument != null) IndexOpenSlot(call.TypeArgument, parameters, symbols, call.Name);
                if (ArrayElement(call.Name.Text) != null) IndexOpenSlot(call.Name, parameters, symbols);
            }
        }
        foreach (var call in Tree.Root.DescendantNodes().OfType<InvocationSyntax>())
        {
            if (call.IsMember) continue;
            if (helpers.TryGetValue(call.Name.Text, out var helper)) symbols[call.Name.Span] = helper;
            if (call.TypeArgument is not { } argument) continue;
            if (records.TryGetValue(call.Name.Text, out var constructor)) symbols[call.Name.Span] = constructor;
            IndexRecordSlot(argument, records, symbols);
        }
        return symbols;
    }

    private string? GenericDescription(SyntaxToken token, SymbolInfo? symbol)
    {
        if (!HasGenerics) return null;
        if (VerifiedGive && symbol?.Kind == SymbolKind.Local &&
            Statements.OpenAliases.TryGetValue(symbol.Definition, out var input))
            return $"Give · {Statements.OpenTypes[symbol.Definition]} {symbol.Name} · read-only iteration source from {input}";
        if (symbol?.Kind is SymbolKind.Type or SymbolKind.Field && RecordDescription(token, symbol) is { } record)
            return record;
        if (symbol?.Kind == SymbolKind.Type && Tree.FindNode(symbol.Definition.Start) is FunctionSyntax owner &&
            OwnsParameter(owner.TypeParameter, symbol.Definition))
            return $"Give · open type parameter {symbol.Name} of {owner.Name.Text}<{owner.TypeParameter!.Text}>";

        if (VerifiedGive && pairedSlots.Contains(token.Span) &&
            TypePosition(PreviousToken(token.Span.Start)) is { } slot && slot.Parameters.Text.Contains(','))
        {
            string formal = slot.Parameters.Text.Split(',')[slot.Position];
            return $"Give · {token.Text} · type argument {formal} of {slot.Name}<{slot.Parameters.Text}>";
        }

        var node = Tree.FindNode(token.Span.Start);
        if (node is FunctionSyntax { TypeParameter: not null } declaration && declaration.Name.Span == token.Span)
            return $"Give · {SignatureFor(declaration).Label} · {TemplateAccess(declaration)} generic helper";
        if (node is not InvocationSyntax { IsMember: false } call ||
            !VerifiedGive && AmbiguousHelper(call.Name.Text) ||
            call.Name.Span != token.Span && call.TypeArgument?.Span != token.Span ||
            (Tree.Root.Functions.FirstOrDefault(f => f.Name.Text == call.Name.Text) ??
                templates?.GetValueOrDefault(call.Name.Text)?.Declaration as FunctionSyntax) is not { TypeParameter: not null } fn)
            return null;
        if (call.TypeArgument == null && SignatureArgument(call) == null) return "Give · unverified generic call";
        return VerifiedGive ? CallDescription(fn, call) :
            $"Give · {SignatureFor(fn).Label} · unverified type argument {call.TypeArgument?.Text}";
    }

    private IEnumerable<Suggestion> GenericArguments(FunctionSyntax? caller, int position)
    {
        if (caller?.TypeParameter is { } parameter)
        {
            if (TypeNames(parameter).ElementAtOrDefault(position) is { } variable)
                yield return new(variable.Text, ItemKind.Class, "Forward the enclosing type parameter");
            yield break;
        }
        foreach (var type in Tree.Root.Types)
            if (type.Kind == DeclarationKind.Record && package?.IsPort(type) != true)
                yield return new(type.Name.Text, ItemKind.Class, "Local record " + RecordLabel(type));
        foreach (var type in TemplateTypes())
            yield return new(type.Name.Text, ItemKind.Class, "Imported record " + RecordLabel(type));
        if (StringIsAlias) yield return new("string", ItemKind.Class, "Unicode string · same type as text");
        foreach (var kind in Enum.GetValues<TextKind>())
            if (kind is TextKind.Int or TextKind.Long or TextKind.Bool or TextKind.Text or TextKind.Bytes or TextKind.Lines
                || Integral.Extended(Spelling(kind)))
                yield return new(Spelling(kind), ItemKind.Class, "Owned value");
    }
}
