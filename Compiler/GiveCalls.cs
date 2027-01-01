// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

namespace Monad.Compiler;

/// <summary>Types before and after argument conversion. Instance receivers occupy slot zero.</summary>
public sealed record GiveArgumentInfo(string Type, string ParameterType, bool IsReceiver);

/// <summary>One checked function or member call. Type arguments are in declaration order.</summary>
public sealed record GiveCallInfo(string? Namespace, string? DeclaringType, string Name, string ResultType,
    string? TypeArgument, bool Inferred, ImmutableArray<GiveArgumentInfo> Arguments)
{
    public string? ReceiverType => Arguments is [{ IsReceiver: true } receiver, ..] ? receiver.Type : null;
}

public static partial class DataCompiler
{
    private sealed partial class Analysis
    {
        private string? sourceNamespace;
        private Dictionary<Definition, string>? importedDeclarations;
        private Dictionary<TextSpan, GiveCallInfo?>? resolvedCalls;

        private string SourceType(TextKind kind, string? product) =>
            kind == TextKind.Record && product != null ? DisplayRecord(product) : Name(kind);

        // Capture the actual selected declaration and converted input types
        // on the same binding path that supplies the call to lowering. Do
        // not run a second match on syntax to answer a later editor query.
        private void NoteCall(InvocationSyntax call, Definition helper, GiveArgumentInfo[] arguments)
        {
            if (helper.Result is not { } result || helper.IsLambda || arguments.Any(a => a == null)) return;
            var signature = helper.Syntax;
            string? owner = signature.TemplateOwner ??
                importedDeclarations?.GetValueOrDefault(helper) ?? sourceNamespace;
            var fact = new GiveCallInfo(owner, signature.DeclaringType, call.Name.Text,
                SourceType(result, signature.ReturnType?.Text),
                signature.ClosedType is { } actual ? ProductSpelling(actual) : null,
                inferredArguments?.ContainsKey(call.Name.Span) == true, [.. arguments]);
            var table = resolvedCalls ??= [];
            var key = call.Name.Span;
            // A source position can occur under several closed substitutions.
            // A query without a substitution must not return the last one.
            if (!table.TryAdd(key, fact) && table[key] is { } previous &&
                (previous with { Arguments = fact.Arguments } != fact ||
                 !previous.Arguments.SequenceEqual(fact.Arguments)))
                table[key] = null;
        }

        private ImmutableDictionary<TextSpan, GiveCallInfo> ResolvedCalls() => resolvedCalls == null
            ? ImmutableDictionary<TextSpan, GiveCallInfo>.Empty
            : resolvedCalls.Where(p => p.Value != null).ToImmutableDictionary(p => p.Key, p => p.Value!);
    }
}
