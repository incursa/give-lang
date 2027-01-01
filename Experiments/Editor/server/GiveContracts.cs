// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Compiler;

namespace Monad.Editor;

internal sealed partial class Document
{
    private ImmutableDictionary<TextSpan, string> operationContracts = ImmutableDictionary<TextSpan, string>.Empty;

    private string? ContractAt(TextSpan span) => !VerifiedGive ? null : package == null
        ? operationContracts.GetValueOrDefault(span) : package.Current?.OperationContractAt(uri, span);

    private TypeDeclarationSyntax? View(string name) => RecordsNamed(name).FirstOrDefault(t =>
        t.Kind is DeclarationKind.Interface or DeclarationKind.Shape);

    // Only the explicit extends chain contributes inherited fields. Interface
    // claims do not change which record actually declared a concrete field.
    private IEnumerable<TypeDeclarationSyntax> Lineage(TypeDeclarationSyntax owner)
    {
        yield return owner;
        if (!VerifiedGive) yield break;
        while (owner.BaseType is { } parent && View(parent.Text) is { } next)
        {
            yield return next;
            owner = next;
        }
    }

    private sealed record OperationTarget(SourceText Source, FunctionSyntax Function);

    private OperationTarget? Provider(string name)
    {
        if (Tree.Root.Functions.FirstOrDefault(f => f.Name.Text == name) is { } local)
            return new(Source, local);
        foreach (var (source, declaration) in OtherSources())
            if (declaration is FunctionSyntax fn && fn.Name.Text == name) return new(source, fn);
        return null;
    }

    private OperationTarget? Operation(TypeDeclarationSyntax view, string name)
    {
        if (view.Methods.FirstOrDefault(m => m.Signature.Name.Text == name) is { } typed)
        {
            var source = OtherSources().FirstOrDefault(s => ReferenceEquals(s.Declaration, view)).Source ?? Source;
            return new(source, typed.Signature);
        }
        return view.Operations.Any(t => t.Text == name) ? Provider(name) : null;
    }

    // A structural receiver can have no declared relationship to its view.
    // Resolve calls by the binder's exact member site, never by field shape.
    private OperationTarget? ContractCall(SyntaxToken token) =>
        ContractAt(token.Span) is { } owner && View(owner) is { } view ? Operation(view, token.Text) : null;

    private static Signature OperationLabel(FunctionSyntax fn, string? result = null)
    {
        if (result != null && fn.ReturnType?.Text == "Self")
            fn = fn with { ParameterTypes = [.. fn.ParameterTypes.Select(t => t.Text == "Self" ? t with { Text = result } : t)] };
        var signature = SignatureFor(fn);
        return signature with { Parameters = signature.Parameters[1..], Result = result ?? signature.Result };
    }

    private object? ContractLookup(SyntaxToken token, bool definition)
    {
        if (!VerifiedGive) return null;
        var target = ContractCall(token);
        bool provider = false;
        if (target == null)
        {
            if (Tree.FindNode(token.Span.Start) is not (FunctionSyntax or TypeDeclarationSyntax or
                OverrideSyntax or OperationSyntax)) return null;
            foreach (var type in Tree.Root.Types)
            {
                if (token.Span.Start < type.Span.Start || token.Span.End > type.Span.End) continue;
                if (type.Methods.Any(m => m.Default?.Span == token.Span) ||
                    type.Overrides.Any(o => o.Implementation.Span == token.Span))
                {
                    provider = true;
                    target = Provider(token.Text);
                }
                else if (type.Overrides.Any(o => o.Operation.Span == token.Span))
                {
                    // The binder requires one typed operation per override.
                    var owner = AllRecords().FirstOrDefault(t => t.Methods.Any(m => m.Signature.Name.Text == token.Text));
                    if (owner != null) target = Operation(owner, token.Text);
                }
                else if (type.Methods.Any(m => m.Signature.Name.Span == token.Span) ||
                    type.Operations.Any(o => o.Span == token.Span)) target = Operation(type, token.Text);
                break;
            }
        }
        if (target == null) return null;
        if (definition) return GiveLocation(target.Source, target.Function.Name);
        var signature = provider ? SignatureFor(target.Function) : OperationLabel(target.Function, LocalTypeAt(token.Span));
        return Hover(token, "Give · " + signature.Label);
    }

    private IEnumerable<Suggestion> ContractSuggestions(TypeDeclarationSyntax owner, SyntaxToken next)
    {
        if (!VerifiedGive) yield break;
        if (ContractCall(next) is { } selected)
            yield return new(next.Text, ItemKind.Function, OperationLabel(selected.Function, LocalTypeAt(next.Span)).Label);
        // Never suggest all structurally compatible shapes. Beyond the actual
        // checked selector only explicit bases and implementations qualify.
        foreach (var view in Lineage(owner).Concat(owner.Interfaces.Select(i => View(i.Text))
                     .OfType<TypeDeclarationSyntax>().SelectMany(Lineage)))
        {
            foreach (var method in view.Methods)
            {
                var fn = method.Signature;
                if (owner.Kind != DeclarationKind.Record &&
                    (fn.ReturnType?.Text == "Self" || fn.ParameterTypes.Any(t => t.Text == "Self"))) continue;
                yield return new(fn.Name.Text, ItemKind.Function, OperationLabel(fn).Label);
            }
            foreach (var name in view.Operations)
                if (Provider(name.Text) is { } free)
                    yield return new(name.Text, ItemKind.Function, OperationLabel(free.Function).Label);
        }
    }
}
