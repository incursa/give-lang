// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;

namespace Monad.Editor;

internal sealed partial class Document
{
    // The parser inserts a receiver parameter. Callers supply it before the dot.
    private static Signature MemberSignature(FunctionSyntax method)
    {
        var signature = SignatureFor(method);
        return method.Parameters is [{ Text: "self" }, ..] && method.Parameters[0].Span.Start < method.Name.Span.Start
            ? signature with
            {
                Parameters = signature.Parameters[1..],
                Result = method.MutParameter == 0 ? "mut operation " + signature.Result : signature.Result
            } : signature;
    }

    // Cross-file surfaces were already filtered by GivePackage. A private
    // operation is selectable only inside the exact declaring type.
    private IEnumerable<FunctionSyntax> GiveMethods(TypeDeclarationSyntax owner, int offset)
    {
        bool inside = Tree.Root.Types.Any(t => ReferenceEquals(t, owner)) &&
            owner.Members.Any(m => m.Span.Start <= offset && offset <= m.Span.End);
        var methods = owner.Members.Where(m => m.OperatorToken == null && m.VisibleMember(true, inside ? owner.Name.Text : null));
        return VerifiedGive ? methods : methods.GroupBy(m => m.Name.Text).Where(g => g.Count() == 1).Select(g => g.Single());
    }

    private FunctionSyntax? GiveMethod(TypeDeclarationSyntax? owner, SyntaxToken name) =>
        owner == null ? null : GiveMethods(owner, name.Span.Start).FirstOrDefault(m => m.Name.Text == name.Text);

    private Signature MemberSignatureAt(FunctionSyntax method, SyntaxToken name) =>
        Tree.FindNode(name.Span.Start) is InvocationSyntax { IsMember: true } call && call.Name.Span == name.Span
            ? CallSignature(method, call) : MemberSignature(method);

    private static string? PrimitiveHint(string name) => name switch
    {
        "bit" => "bit · one binary digit, 0 or 1. Compare it to produce a bool.",
        "char" => "char · one Unicode scalar. Convert to int for its code point.",
        _ when Integral.Integer(name) => $"{name} · {(Integral.Signed(name) ? "signed" : "unsigned")} " +
            $"{Integral.Width(name)}-bit integer · checked arithmetic",
        _ => null
    };

    private static Signature WithBitHint(string word) => new("WithBit", ["integer index", "bit value"], word);

    private readonly record struct ReceiverHint(TypeDeclarationSyntax? Owner, string? Word = null, string? Array = null);

    // Keep all candidates for ambiguous names. Only a standalone snapshot
    // owns its full set of visible types independently of project edits.
    private ILookup<string, TypeDeclarationSyntax>? localTypesByName;
    private IEnumerable<TypeDeclarationSyntax> RecordsNamed(string name) => package == null
        ? (localTypesByName ??= Tree.Root.Types.ToLookup(t => t.Name.Text, StringComparer.Ordinal))[name]
        : AllRecords().Where(t => t.Name.Text == name);

    private TypeDeclarationSyntax? GiveReceiver(int dot) => GiveReceiverInfo(dot).Owner;

    // Editing hints only. Follow the parsed receiver, including an incomplete
    // selector after a closing parenthesis. Never match a member by global name.
    private ReceiverHint GiveReceiverInfo(int dot)
    {
        if (dot < 1 || Tree.Tokens[dot].Kind is not (TokenKind.Dot or TokenKind.OpenBracket)) return default;
        var last = Tree.Tokens[dot - 1];
        if (last.Text == "self" && Receiver(last.Span.Start) is { } current) return new(current);
        if (Tree.Root.Types.FirstOrDefault(t => t.Kind == DeclarationKind.Static &&
            t.Name.Text == last.Text) is { } owner) return new(owner);

        // A checked selector knows its receiver even when the producer is a
        // switch or a chain the incomplete-expression walker cannot resolve.
        if (VerifiedGive && Tree.Tokens[dot].Kind == TokenKind.Dot && dot + 1 < Tree.Tokens.Length &&
            Tree.Tokens[dot + 1] is { Kind: TokenKind.Identifier } selector &&
            Tree.FindNode(selector.Span.Start) is InvocationSyntax { IsMember: true } invocation &&
            invocation.Name.Span == selector.Span && ContractAt(selector.Span) == null &&
            CallBinding(invocation)?.ReceiverType is { } type)
            return ValueHint(invocation, last.Span.Start, type);

        var expression = Tree.FindNode(last.Span.End - 1);
        // Without imported angle grammar, recovery can end Outer(F<K,V>(x,y)
        // at the inner ')'. Never suggest the result of Outer for that operand.
        if (!VerifiedGive && !Tree.Diagnostics.IsEmpty && last.Kind == TokenKind.CloseParen &&
            expression is InvocationSyntax { TypeArgument: null } call && !ClosesCall(call, dot - 1)) return default;
        return ValueHint(expression, last.Span.Start);
    }

    private bool ClosesCall(InvocationSyntax call, int close)
    {
        int open = PreviousToken(call.Name.Span.End) + 1;
        if (open >= close || close - open > 8192 || Tree.Tokens[open].Kind != TokenKind.OpenParen) return false;
        int depth = 1;
        for (int i = close - 1; i >= open; i--)
        {
            if (Tree.Tokens[i].Kind == TokenKind.CloseParen) depth++;
            if (Tree.Tokens[i].Kind == TokenKind.OpenParen && --depth == 0) return i == open;
        }
        return false;
    }

    private TypeDeclarationSyntax? Receiver(int offset) => Tree.Root.Types.FirstOrDefault(t => t.Members.Any(m =>
        m.OperatorToken == null && m.Span.Start <= offset && offset < m.Span.End));

    private ReceiverHint ValueHint(SyntaxNode expression, int through, string? checkedReceiver = null)
    {
        // Bound all recovery work and speculative expansions through aliases
        // or calls. Checked sibling arms do not consume each other's budget.
        int remaining = 128;
        // The two arms of a choice must agree on a declaration by identity.
        // Reuse implicit declarations for this lookup only, never across edits.
        Dictionary<string, TypeDeclarationSyntax>? outcomes = null;
        ReceiverHint ResolveType(string? name, ExpressionSyntax? origin = null)
        {
            if (name is null) return default;
            if (ArrayElement(name) != null) return new(null, Array: name);
            if (origin != null && GenericOutcomeName(name))
            {
                while (origin is ParenthesizedExpressionSyntax group) origin = group.Expression;
                bool attempt = origin is InvocationSyntax { IsMember: false, TypeArgument: null, Name.Text: "Attempt" } call &&
                    LocalTypeAt(call.Name.Span) == name;
                if (GenericOutcome(name, attempt) is { } result)
                {
                    outcomes ??= [];
                    outcomes.TryAdd(name, result);
                    return new(outcomes[name]);
                }
                if (origin is not InvocationSyntax { TypeArgument: not null }) return default;
            }
            if (name.Contains('<')) return new(AppliedRecord(name));
            var matches = RecordsNamed(name).Where(t => t.Kind != DeclarationKind.Static).Take(2).ToArray();
            if (matches.Length == 0)
            {
                if (outcomes?.TryGetValue(name, out var known) == true) return new(known);
                if (CheckedRecordOutcome(name) is { } result)
                {
                    (outcomes ??= [])[name] = result;
                    return new(result);
                }
                if (DataCompiler.ScalarOutcome(name) is { } scalar)
                {
                    // A failed bind cannot distinguish an extended scalar
                    // result from a local or imported record outcome.
                    if (!VerifiedGive && name.EndsWith("Result", StringComparison.Ordinal) &&
                        ExtendedOutcome(scalar)) return default;
                    return new(scalar);
                }
                if (Integral.Integer(name)) return new(null, name);
            }
            return new(matches.Length == 1 && matches[0].TypeParameter == null ? matches[0] : null);
        }
        ReceiverHint Field(ReceiverHint type, SyntaxToken field) =>
            type.Owner != null && FieldDeclaration(type.Owner, field.Text) is { } declaration
                ? ResolveType(declaration.Field.Type.Text.TrimStart('#')) : default;

        ReceiverHint Expand(SyntaxNode node) => VerifiedGive && --remaining < 0 ? default : Resolve(node);

        static bool Same(ReceiverHint a, ReceiverHint b) =>
            ReferenceEquals(a.Owner, b.Owner) && a.Word == b.Word && a.Array == b.Array;

        // Visit the written arms without recursive descent through choices.
        // Every arm must identify the same declaration, including across groups.
        ReceiverHint CheckedChoice(ConditionalExpressionSyntax choice)
        {
            var pending = new Stack<ExpressionSyntax>();
            pending.Push(choice);
            ReceiverHint? agreed = null;
            while (pending.TryPop(out var arm))
            {
                while (arm is ParenthesizedExpressionSyntax group) arm = group.Expression;
                if (arm is ConditionalExpressionSyntax nested)
                {
                    pending.Push(nested.Else);
                    pending.Push(nested.Then);
                    continue;
                }
                var hint = Resolve(arm);
                if (agreed is { } prior && !Same(prior, hint)) return default;
                agreed = hint;
            }
            return agreed.GetValueOrDefault();
        }

        ReceiverHint Resolve(SyntaxNode node)
        {
            if (VerifiedGive)
                while (node is ParenthesizedExpressionSyntax grouped) node = grouped.Expression;
            else if (--remaining < 0) return default;
            switch (node)
            {
                // Without a checked import, F<T>(arg) can parse as two
                // comparisons. The grouped argument is not a proven receiver.
                case ParenthesizedExpressionSyntax p:
                    int before = PreviousToken(p.Span.Start);
                    if (!VerifiedGive && before >= 0 && Tree.Tokens[before].Kind is TokenKind.Greater or
                        TokenKind.ShiftRight or TokenKind.UnsignedShiftRight) return default;
                    return Resolve(p.Expression);
                case BinaryExpressionSyntax b: return ResolveType(SelectionAt(b.Operator.Span)?.Result);
                case IntegerSyntax literal: return new(null, IntegerKind(literal));
                case UnaryExpressionSyntax { Operator.Kind: TokenKind.Identifier } cast:
                    return ResolveType(cast.Operator.Text);
                case IndexExpressionSyntax index: return ResolveType(IndexResult(index.Open.Span));
                case ComputedArgumentSyntax a: return Resolve(a.Expression);
                case ReferenceExpressionSyntax r: return Resolve(r.Reference);
                case ReferenceSyntax r:
                    var symbol = SymbolAt(r.Name.Span.Start) ?? Editor.GetVisibleSymbols(r.Name.Span.Start)
                        .FirstOrDefault(s => s.Name == r.Name.Text && s.Kind is SymbolKind.Local or SymbolKind.Parameter);
                    ReceiverHint value = default;
                    if (r.Name.Text == "self" && Receiver(r.Span.Start) is { } self) value = new(self);
                    else if ((symbol?.Kind is null or SymbolKind.Constant) &&
                        RecordConstant(r.Name.Text) is { } constant)
                        value = ResolveType(constant.Declaration.ReturnType?.Text);
                    else if (symbol?.Kind == SymbolKind.Constant &&
                        Tree.FindNode(symbol.Definition.Start) is FunctionSyntax { ReturnType: { } type } &&
                        ArrayElement(type.Text) != null) value = ResolveType(type.Text);
                    else if (symbol != null)
                    {
                        if (Tree.FindNode(symbol.Definition.Start) is LetSyntax let &&
                            let.Span.End <= r.Span.Start)
                            value = LocalTypeAt(symbol.Definition) is { } bound ? ResolveType(bound, let.Expression) : Expand(let.Expression);
                        else if (symbol.Kind == SymbolKind.Parameter) value = ResolveType(GiveDetail(symbol));
                        else if (VerifiedGive && (Statements.Items.Contains(symbol.Definition) ||
                            Tree.FindNode(symbol.Definition.Start) is SwitchArmSyntax))
                            value = ResolveType(LocalTypeAt(symbol.Definition));
                    }
                    return r.Port == null || r.Port.IsMissing || r.Port.Span.Start > through ? value : Field(value, r.Port);
                case FieldExpressionSyntax f: return Field(Resolve(f.Receiver), f.Field);
                case InvocationSyntax checkedCall when CallBinding(checkedCall) is { } fact:
                    return ResolveType(fact.ResultType, checkedCall);
                case InvocationSyntax { TypeArgument: not null } when !VerifiedGive: return default;
                case InvocationSyntax { IsMember: false } call:
                    if (ConstructedRecord(call) is { } record) return new(record);
                    if (VerifiedGive && call.Name.Text is "Append" or "ReplaceAt" && ArrayIntrinsic(call) &&
                        !call.Arguments.IsEmpty && Expand(call.Arguments[0]) is { Array: not null } array) return array;
                    return ResolveType(LocalTypeAt(call.Name.Span) ?? BasicCallHint(call)?.Result ?? call.Name.Text, call);
                case InvocationSyntax call when call.Arguments.Length != 0:
                    if (AlternativeAt(call.Name) is { Case: not null } site) return new(site.Type);
                    var staticType = call.Arguments[0] is ReferenceSyntax { Port: null } simple
                        ? Tree.Root.Types.FirstOrDefault(t => t.Kind == DeclarationKind.Static && t.Name.Text == simple.Name.Text)
                        : null;
                    var receiver = staticType == null ? Expand(call.Arguments[0]) : new ReceiverHint(staticType);
                    if (receiver.Word != null && call.Name.Text == "WithBit") return receiver;
                    if (ContractAt(call.Name.Span) != null) return ResolveType(LocalTypeAt(call.Name.Span));
                    return ResolveType(GiveMethod(receiver.Owner, call.Name)?.ReturnType?.Text);
                case ConditionalExpressionSyntax choice:
                    if (VerifiedGive) return CheckedChoice(choice);
                    var arm = Resolve(choice.Then);
                    var other = Resolve(choice.Else);
                    return Same(arm, other) ? arm : default;
                default: return default;
            }
        }
        return checkedReceiver != null ? ResolveType(checkedReceiver) : Resolve(expression);
    }

    private (TypeDeclarationSyntax Owner, FieldSyntax Field)? FieldDeclaration(TypeDeclarationSyntax owner, string name)
    {
        foreach (var type in Lineage(owner))
            foreach (var field in type.Fields)
                if (field.Name.Text == name) return (type, field);
        return null;
    }

    private object? GiveSelector(SyntaxToken token, bool definition)
    {
        if (ContractLookup(token, definition) is { } contract) return contract;
        // Imported record annotations are not constructor invocations.
        if (!definition && package?.Valid == true && HasGenerics && RecordTypeSite(token) &&
            SymbolAt(token.Span.Start) == null && PeerRecord(token) != null)
        {
            var detail = recordSlots.ContainsKey(token.Span) ? RecordUse(token) : GiveDescription(token, null);
            return Hover(token, detail ?? $"Give · record {token.Text}");
        }
        var owner = GiveReceiver(PreviousToken(token.Span.Start));
        if (owner == null || owner.IsUnion) return null;
        var method = GiveMethod(owner, token);
        FieldSyntax? field = null;
        if (method == null && FieldDeclaration(owner, token.Text) is { } declaration)
            (owner, field) = declaration;
        var name = method?.Name ?? field?.Name;
        if (name == null) return null;
        if (!definition && name.Span.Length == 0 && name.Text == "value" &&
            (GenericOutcomeName(owner.Name.Text) || CheckedRecordOutcome(owner.Name.Text) != null))
            return Hover(token, $"Give · {field!.Type.Text} {owner.Name.Text}.value · {PayloadAdvice}");
        if (!definition)
            return Hover(token, "Give · " + (method != null ? MemberSignatureAt(method, token).Label :
                $"{field!.Type.Text.TrimStart('#')} {owner.Name.Text}.{name.Text}"));
        // Implicit outcomes have no source declaration to navigate to.
        return name.Span.Length == 0 ? null : GiveLocation(owner, name);
    }

    // Look up the spelling in the current verified owner. A private edit
    // may shift source spans without changing a dependent's bound choices.
    private object? OperatorDefinition(GiveOperator choice)
    {
        var owner = AllRecords().FirstOrDefault(t => t.Name.Text == choice.Owner);
        var symbol = owner?.Members.FirstOrDefault(m => m.OperatorToken?.Text == choice.Symbol)?.OperatorToken;
        return owner == null || symbol == null ? null : GiveLocation(owner, symbol);
    }

    private object GiveLocation(TypeDeclarationSyntax owner, SyntaxToken name)
    {
        var source = TemplateOwner(owner) ??
            OtherSources().FirstOrDefault(d => ReferenceEquals(d.Declaration, owner)).Source ?? Source;
        return GiveLocation(source, name);
    }

    private object GiveLocation(SourceText source, SyntaxToken name) => GiveLocation(source, name.Span);

    private object GiveLocation(SourceText source, TextSpan span)
    {
        object At(int offset)
        {
            var (line, character) = source.GetLinePosition(offset);
            return new { line, character };
        }
        return new { uri = package?.Run?.Location(source.Path) ?? source.Path, range = new { start = At(span.Start), end = At(span.End) } };
    }
}
