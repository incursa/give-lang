// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

namespace Monad.Editor;

internal sealed partial class Document
{
    private GiveSemanticModel? semantics;
    private GiveSemanticModel? Semantics => semantics ??= package?.Semantics(Tree);

    private HashSet<string>? ambiguousHelpers;
    private bool AmbiguousHelper(string name) => (ambiguousHelpers ??= Tree.Root.Functions
        .GroupBy(f => f.Name.Text).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal)).Contains(name);

    // Recovery can supply a signature for editing. It cannot turn a rejected
    // argument or a duplicate name into a resolved use of that declaration.
    private bool RejectedCall(SyntaxToken token)
    {
        if (VerifiedGive || Tree.FindNode(token.Span.Start) is not InvocationSyntax call ||
            call.Name.Span != token.Span) return false;
        if (!call.IsMember && AmbiguousHelper(token.Text)) return true;
        bool AtCall(Diagnostic issue) => issue.Span.Length > 0 && issue.Span.Start >= token.Span.Start &&
            issue.Span.End <= call.Span.End;
        return Tree.Diagnostics.IsEmpty && (package?.Problem(uri) is { } problem ? AtCall(problem) : diagnostics.Any(AtCall));
    }

    // A checked occurrence can have a result without a source declaration.
    // In that case don't let a spelling lookup invent a navigation target.
    private GiveCallSite? SourceCall(SyntaxToken token) =>
        Semantics is { } model && Tree.FindNode(token.Span.Start) is InvocationSyntax call &&
        call.Name.Span == token.Span && ContractAt(token.Span) == null ? model.GetCall(call) : null;

    private GiveCallInfo? CallBinding(InvocationSyntax call)
    {
        // Even a single closed use is not the type of an open body.
        if (!VerifiedGive || InVerifiedTemplate(call.Name.Span)) return null;
        if (Semantics is { } model) return model.GetCall(call)?.Binding;
        var fact = package == null ? boundCalls.GetValueOrDefault(call.Name.Span)
            : package.Current?.CallAt(uri, call.Name.Span);
        return fact?.Name == call.Name.Text ? fact : null;
    }

    // Compiled substitutions include conversions and the implicit receiver.
    // An open body can have several instantiations at one written position.
    private Signature CallSignature(FunctionSyntax fn, InvocationSyntax call)
    {
        // Preserve the caller's explicit spelling. An imported string alias
        // can mean text even when the caller sees a record named string.
        if (call.TypeArgument != null || fn is { TypeParameter: null, ReturnType: not null } && StringIsAlias ||
            CallBinding(call) is not { } fact || fact.Arguments.Length != fn.Parameters.Length ||
            fn.MutParameter != null)
            return call.IsMember ? MemberSignature(fn) : SignatureFor(fn, SignatureArgument(call));

        string name = fact.TypeArgument == null ? fact.Name : $"{fact.Name}<{fact.TypeArgument}>";
        var parameters = fact.Arguments.Select((argument, i) =>
            argument.IsReceiver ? null : $"{argument.ParameterType} {fn.Parameters[i].Text}").OfType<string>();
        return new(name, [.. parameters], fact.ResultType);
    }

    private string CallDescription(FunctionSyntax fn, InvocationSyntax call)
    {
        var label = CallSignature(fn, call).Label;
        if (fn.TypeParameter == null) return "Give · " + label;
        string status = call.TypeArgument is not { } argument ? "inferred" :
            GenericSymbolAt(argument.Span.Start) is { Kind: SymbolKind.Type } type &&
            Tree.FindNode(type.Definition.Start) is FunctionSyntax ? "open forwarding" : "closed";
        return $"Give · {label} · {status}";
    }
}
