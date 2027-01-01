// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

namespace Monad.Editor;

internal sealed partial class Document
{
    private bool? usesGenericRecords;
    private bool HasGenericRecords => usesGenericRecords ??= Tree.Root.UsesGenericRecords || TemplateTypes().Any();

    // The parser combines a type into one token, but the original tape still
    // has separate identifiers and may share a >> or >>> between slots.
    private readonly Dictionary<TextSpan, (string Type, int Start, int End)> recordSlots = [];

    private readonly HashSet<TextSpan> pairedSlots = [];

    private void IndexRecordSlot(SyntaxToken slot, Dictionary<string, SymbolInfo> records,
        Dictionary<TextSpan, SymbolInfo> symbols)
    {
        int offset = 0;
        bool multiple = slot.Text.Contains(',');
        foreach (var token in TypeNames(slot))
        {
            while (offset < slot.Text.Length && slot.Text[offset] is '<' or '>' or ',') offset++;
            if (!slot.Text.AsSpan(offset).StartsWith(token.Text, StringComparison.Ordinal)) return;
            if (multiple) pairedSlots.Add(token.Span);
            if (records.TryGetValue(token.Text, out var record)) symbols.TryAdd(token.Span, record);
            // Preserve type positions even when the concrete argument belongs
            // to another file. Only its verified owner can resolve that use.
            recordSlots[token.Span] = (slot.Text, offset, TypeEnd(slot.Text, offset));
            offset += token.Text.Length;
        }
    }

    private static string RecordLabel(TypeDeclarationSyntax type) => type.TypeParameter is { } parameter
        ? $"{type.Name.Text}<{parameter.Text}>" : type.Name.Text;

    // Some bindings only report a layout identity. Fall back to the typed
    // expression in that case. A real user type can itself resemble a layout.
    private string? SourceType(string? name)
    {
        if (name == null || !HasGenericRecords || name.Contains('<')) return name;
        string type = ArrayElement(name) ?? name;
        return Enum.TryParse<TextKind>(type, true, out _) || type == "string" ||
            AllRecords().Any(t => t.Name.Text == type) || DataCompiler.ScalarOutcome(type) != null ||
            CheckedRecordOutcome(type) != null ? name : null;
    }

    // VisibleFrom supplies foreign templates only. Keep the original fields for
    // constructor accessibility even after projecting away hidden selectors.
    private TypeDeclarationSyntax? ImportedRecord(string name)
    {
        int angle = name.IndexOf('<');
        return templates?.GetValueOrDefault(angle < 0 ? name : name[..angle])?.Declaration as TypeDeclarationSyntax;
    }

    // Project the checked source application onto its declaration. The data-only
    // subset allows the parameter itself or an array of that parameter.
    // Preserve original definition spans and never reverse a layout key.
    private readonly Dictionary<string, TypeDeclarationSyntax> projectedRecords = [];
    private TypeDeclarationSyntax? AppliedRecord(string name)
    {
        int angle = name.IndexOf('<');
        if (!VerifiedGive || angle <= 0 || !name.EndsWith('>')) return null;
        if (projectedRecords.TryGetValue(name, out var known)) return known;
        string template = name[..angle];
        var imported = ImportedRecord(template);
        var owner = imported ?? Tree.Root.Types.FirstOrDefault(t => t.TypeParameter != null && t.Name.Text == template);
        if (owner == null) return null;
        string element = name[(angle + 1)..^1];
        return projectedRecords[name] = owner with
        {
            Name = owner.Name with { Text = name }, TypeParameter = null,
            Fields = [.. owner.Fields.Where(f => imported == null || !f.IsPrivate).Select(f => f with
            {
                Type = f.Type with { Text = ApplyArgument(f.Type.Text, owner.TypeParameter!.Text, element) }
            })]
        };
    }

    private TypeDeclarationSyntax? ConstructedRecord(InvocationSyntax call) =>
        call.TypeArgument is { } argument && !call.IsMember && HasGenericRecords && VerifiedGive
            ? AppliedRecord($"{call.Name.Text}<{argument.Text}>") : null;

    private string? RecordDescription(SyntaxToken token, SymbolInfo symbol)
    {
        var node = Tree.FindNode(symbol.Definition.Start);
        if (node is FieldSyntax field)
        {
            var owner = Tree.Root.Types.FirstOrDefault(t => (t.TypeParameter != null || field.Type.Text.Contains('<')) &&
                t.Span.Start <= field.Span.Start && field.Span.End <= t.Span.End);
            return owner == null ? null : $"Give · {field.Type.Text} {RecordLabel(owner)}.{field.Name.Text}" +
                (VerifiedGive ? "" : " · unverified");
        }
        if (node is not TypeDeclarationSyntax { TypeParameter: { } variable } type) return null;
        if (OwnsParameter(variable, symbol.Definition))
            return $"Give · open type parameter {symbol.Name} of {RecordLabel(type)}";
        if (token.Span == type.Name.Span) return $"Give · {TemplateAccess(type)} record {RecordLabel(type)}";
        if (!VerifiedGive) return $"Give · {RecordLabel(type)} · unverified";
        return RecordUse(token);
    }

    private string? RecordUse(SyntaxToken token)
    {
        if (recordSlots.TryGetValue(token.Span, out var slot))
            return $"Give · record {slot.Type[slot.Start..slot.End]} · {ProductStatus(token)}";
        if (Tree.FindNode(token.Span.Start) is InvocationSyntax call &&
            ConstructedRecord(call) is { } record && Constructor(record) is { } constructor)
            return $"Give · {constructor.Label} · {ProductStatus(token)}";
        return null;
    }

    private bool RecordTypeSite(SyntaxToken token) =>
        recordSlots.ContainsKey(token.Span) || ArraySlot(token) != null ||
        Statements.ItemTypes.ContainsKey(token.Span) || Tree.FindNode(token.Span.Start) switch
        {
            LetSyntax let => let.DeclaredType?.Span == token.Span,
            FieldSyntax field => field.Type.Span == token.Span,
            FunctionSyntax fn => fn.ReturnType?.Span == token.Span || fn.ParameterTypes.Any(t => t.Span == token.Span),
            _ => false
        };

    private (SourceText File, TypeDeclarationSyntax Type)? PeerRecord(SyntaxToken token)
    {
        if (package?.Valid != true) return null;
        var matches = OtherSources().Where(d => d.Declaration is TypeDeclarationSyntax
            { Kind: DeclarationKind.Record, TypeParameter: null } type && type.Name.Text == token.Text).Take(2).ToArray();
        return matches is [{ Declaration: TypeDeclarationSyntax record } peer] ? (peer.Source, record) : null;
    }

    // References compare the original field declaration across closed uses.
    // Resolve the receiver only for selectors, never by matching a field name alone.
    private SymbolInfo? ReferenceAt(int offset, out string path)
    {
        path = uri;
        if (IsGive && Tree.FindToken(offset) is { Kind: TokenKind.Identifier } useSite &&
            offset >= useSite.Span.Start)
        {
            if (AlternativeAt(useSite) is { } site)
            {
                path = site.File.Path;
                return site.Symbol;
            }
            if (CaseLabel(useSite) || RejectedCall(useSite)) return null;
            if (SourceCall(useSite) is { } callSite)
            {
                if (callSite.Symbol is not { } target) return null;
                path = target.Document.Path;
                return new(target.Declaration.Name.Text, SymbolKind.Function, target.Declaration.Name.Span);
            }
            if (Semantics is { } model && Tree.FindNode(offset) is FunctionSyntax sourceDeclaration &&
                sourceDeclaration.Name.Span == useSite.Span && sourceDeclaration.ConstantKeyword == null &&
                model.GetDeclaredSymbol(sourceDeclaration) is { } declared)
                return new(declared.Declaration.Name.Text, SymbolKind.Function, declared.Declaration.Name.Span);
        }
        if (OrdinaryGive)
        {
            var use = Tree.FindToken(offset);
            return use.Kind == TokenKind.Identifier && use.Span.Start <= offset ? OrdinarySymbol(use) : null;
        }
        var symbol = SymbolAt(offset);
        if (!IsGive || !VerifiedGive ||
            Tree.FindToken(offset) is not { Kind: TokenKind.Identifier } token || offset < token.Span.Start)
            return symbol;
        if (Tree.Tokens.Length <= 8192)
        {
            if ((members ??= LocalMembers()).TryGetValue(token.Span, out var member)) return member;
        }
        else if (package == null)
        {
            if ((boundOperationSites ??= BoundOperations()).TryGetValue(token.Span, out var operation) &&
                operation.Name == token.Text) return operation;
            if ((boundFieldSites ??= BoundFields()).TryGetValue(token.Span, out var fieldSite) &&
                fieldSite.Name == token.Text) return fieldSite;
        }
        if (symbol == null && ImportedUse(token) is { } item)
        {
            path = item.File.Path;
            return new(token.Text, item.Declaration is FunctionSyntax ? SymbolKind.Function : SymbolKind.Type, item.Name.Span);
        }
        // A field selector is never a free constant. For Saved.value the
        // receiver must be a checked record from the same visible source set.
        var node = symbol == null ? Tree.FindNode(offset) : null;
        if (node is ReferenceSyntax reference && reference.Name.Span == token.Span &&
            (package != null || reference.Port != null) &&
            VisibleConstant(token.Text, recordOnly: reference.Port != null) is { } constant)
        {
            path = constant.Source.Path;
            return new(token.Text, SymbolKind.Constant, constant.Declaration.Name.Span);
        }
        if (symbol == null && package?.Valid == true)
        {
            if ((RecordTypeSite(token) || node is InvocationSyntax { IsMember: false, TypeArgument: null } ctor &&
                ctor.Name.Span == token.Span) && PeerRecord(token) is { } peer)
            {
                path = peer.File.Path;
                return new(token.Text, SymbolKind.Type, peer.Type.Name.Span);
            }
            // Ordinary wrappers can re-export a computed value without
            // making the template in a dependency visible to their caller.
            if (node is FunctionSyntax declaration && declaration.Name.Span == token.Span &&
                Tree.Root.Functions.Any(f => ReferenceEquals(f, declaration)))
                return new(token.Text, SymbolKind.Function, token.Span);
            if (node is InvocationSyntax { IsMember: false, TypeArgument: null } call &&
                call.Name.Span == token.Span && !Tree.Root.Functions.Any(f => f.Name.Text == token.Text))
            {
                var imports = OtherSources().Where(d => d.Declaration is FunctionSyntax
                    { ConstantKeyword: null, TypeParameter: null } f && f.Name.Text == token.Text).Take(2).ToArray();
                if (imports is [{ Declaration: FunctionSyntax fn } imported])
                {
                    path = imported.Source.Path;
                    return new(token.Text, SymbolKind.Function, fn.Name.Span);
                }
            }
        }
        // Plain imported records also need the declaration's file. Match
        // the receiver used by Go to Definition against this package only.
        if (!HasGenericRecords && package?.Valid != true) return symbol;
        int dot = PreviousToken(token.Span.Start);
        if (dot >= 0 && Tree.Tokens[dot].Kind == TokenKind.Dot && GiveReceiver(dot) is { } owner)
        {
            if (ReferenceEquals(projectedRecords.GetValueOrDefault(owner.Name.Text), owner))
                path = TemplateOwner(owner)?.Path ?? uri;
            else if (OtherSources().FirstOrDefault(d => ReferenceEquals(d.Declaration, owner)).Source is { } file)
                path = file.Path;
            else return symbol;
            if (GiveMethod(owner, token) is { } method)
                return new(token.Text, SymbolKind.Function, method.Name.Span);
            if (owner.Fields.FirstOrDefault(f => f.Name.Text == token.Text) is not { } field || field.Name.Span.Length == 0)
                return null;
            return new(token.Text, SymbolKind.Field, field.Name.Span);
        }
        return symbol;
    }
}
