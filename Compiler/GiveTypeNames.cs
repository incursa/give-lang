// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

namespace Monad.Compiler;

// A source spelling, never a new TextKind, model port or provider ABI.
// Normalize declaration copies only. Preserve source tokens, field names,
// paths, string contents and diagnostics, including after module relocation.
internal static class GiveTypeNames
{
    // Source libraries bind before being merged. A consumer or a sibling
    // may use a new contextual spelling for its own record. Protect only
    // the conflicting primitive ports while the joint binder runs. '#' is
    // outside the identifier grammar and never enters a layout or a pin.
    internal static string Spelling(string name) => name.StartsWith('#') ? name[1..] : name;
    internal static bool Extended(string name) => Integral.Extended(Spelling(name));

    internal static SyntaxToken Protect(SyntaxToken token, ImmutableHashSet<string>? primitives) =>
        primitives?.Contains(token.Text) == true ? token with { Text = "#" + token.Text } : token;

    internal static FunctionSyntax Protect(FunctionSyntax fn, ImmutableHashSet<string> primitives) =>
        primitives.IsEmpty ? fn : fn with
        {
            PrimitiveAliases = primitives,
            ReturnType = fn.ReturnType == null ? null : Protect(fn.ReturnType, primitives),
            ParameterTypes = [.. fn.ParameterTypes.Select(t => Protect(t, primitives))]
        };

    internal static TypeDeclarationSyntax Protect(TypeDeclarationSyntax type, ImmutableHashSet<string> primitives) =>
        primitives.IsEmpty ? type : type with
        {
            Fields = [.. type.Fields.Select(f => f with { Type = Protect(f.Type, primitives) })],
            Members = [.. type.Members.Select(m => Protect(m, primitives))],
            Methods = [.. type.Methods.Select(m => m with { Signature = Protect(m.Signature, primitives) })]
        };

    internal static CompilationUnitSyntax Protect(CompilationUnitSyntax root, IEnumerable<string> conflicts)
    {
        var primitives = conflicts.Where(Integral.Extended).Except(root.Types.Select(t => t.Name.Text))
            .ToImmutableHashSet(StringComparer.Ordinal);
        return primitives.IsEmpty ? root : root with
        {
            Functions = [.. root.Functions.Select(f => Protect(f, primitives))],
            Types = [.. root.Types.Select(t => Protect(t, primitives))]
        };
    }

    private static SyntaxToken Type(SyntaxToken token) =>
        token.Text == "string" ? token with { Text = "text" } : token;

    // Only the new unary-to-pair declarations need this lexical
    // substitution. Closed applications keep their original token and
    // resolve each argument in the ordinary caller's type environment.
    private static bool PairAlias(string? type) => type != null &&
        (type.Contains("<string,", StringComparison.Ordinal) || type.EndsWith(",string>", StringComparison.Ordinal) ||
         type.EndsWith(",string>[]", StringComparison.Ordinal));

    private static SyntaxToken OpenPort(SyntaxToken token) => PairAlias(token.Text)
        ? token with { Text = token.Text.Replace("<string,", "<text,").Replace(",string>", ",text>") }
        : Type(token);

    private static bool Unary(FunctionSyntax f) => f.TypeParameter != null && !f.TypeParameter.Text.Contains(',');

    private static bool UsesAlias(FunctionSyntax f) =>
        Unary(f) && (PairAlias(f.ReturnType?.Text) || f.ParameterTypes.Any(t => PairAlias(t.Text)) ||
            f.DescendantNodes().OfType<InvocationSyntax>().Any(c => PairAlias(c.Name.Text) || c.TypeArgument is { } args &&
                (args.Text.StartsWith("string,", StringComparison.Ordinal) ||
                 args.Text.EndsWith(",string", StringComparison.Ordinal)))) ||
        f.ReturnType?.Text == "string" || f.ParameterTypes.Any(t => t.Text == "string") ||
        f.DescendantNodes().OfType<InvocationSyntax>().Any(call => call.TypeArgument?.Text == "string") ||
        f.DescendantNodes().OfType<LambdaSyntax>().Any(l => l.ParameterTypes.Any(t => t.Text == "string")) ||
        f.DescendantNodes().Any(n => n is LetSyntax { DeclaredType.Text: "string" } or
            LoopSyntax { DeclaredType.Text: "string" } or RepeatSyntax { DeclaredType.Text: "string" });

    private static FunctionSyntax Signature(FunctionSyntax fn)
    {
        if (!UsesAlias(fn)) return fn;
        SyntaxToken Port(SyntaxToken token) => Unary(fn) ? OpenPort(token) : Type(token);
        return fn with
        {
            // A linked sibling may declare a record named string. Keep local
            // callable parameters in their lexical type environment.
            StringAlias = true,
            ReturnType = fn.ReturnType == null ? null : Port(fn.ReturnType),
            ParameterTypes = [.. fn.ParameterTypes.Select(Port)]
        };
    }

    // Resolve only after collecting all type declarations visible in this scope.
    // Old modules can declare a type named string. A function, field, parameter
    // or local of that name has no bearing on the meaning of a type annotation.
    internal static bool DeclaresString(CompilationUnitSyntax root) =>
        root.Types.Any(t => t.Name.Text == "string" && t.Kind != DeclarationKind.Static);

    internal static GiveUnit Canonical(GiveUnit unit, bool importsString = false)
    {
        var stored = DataCompiler.BindingForms(DataCompiler.WithUnionStorage(unit.Root));
        if (!ReferenceEquals(stored, unit.Root)) unit = unit with { Root = stored };
        if (importsString || DeclaresString(unit.Root)) return unit;
        var root = Normalize(unit.Root);
        if (unit.Hooks.Any(h => UsesAlias(h.Signature)))
            return unit with { Root = root, Hooks = [.. unit.Hooks.Select(h =>
                h with { Signature = Signature(h.Signature) })] };
        return ReferenceEquals(root, unit.Root) ? unit : unit with { Root = root };
    }

    internal static CompilationUnitSyntax Canonical(CompilationUnitSyntax root, bool importsString = false)
    {
        root = DataCompiler.BindingForms(DataCompiler.WithUnionStorage(root));
        return importsString || DeclaresString(root) ? root : Normalize(root);
    }

    private static CompilationUnitSyntax Normalize(CompilationUnitSyntax root)
    {
        static bool Changed(TypeDeclarationSyntax t) => t.Fields.Any(f => f.Type.Text == "string" ||
            t.TypeParameter != null && PairAlias(f.Type.Text)) ||
            t.Members.Any(UsesAlias) || t.Methods.Any(m => UsesAlias(m.Signature));
        if (!root.Functions.Any(UsesAlias) && !root.Types.Any(Changed)) return root;
        return root with
        {
            Functions = [.. root.Functions.Select(Signature)],
            Types = [.. root.Types.Select(t => !Changed(t) ? t : t with
            {
                Fields = [.. t.Fields.Select(f => f with { Type = t.TypeParameter == null ? Type(f.Type) : OpenPort(f.Type) })],
                Members = [.. t.Members.Select(Signature)],
                Methods = [.. t.Methods.Select(m => m with { Signature = Signature(m.Signature) })]
            })]
        };
    }
}
