// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

namespace Monad.Compiler;

public sealed partial class GivePackage
{
    // One cold, source-only binding. The editor owns file identities and
    // lifetimes. A rebind, even to the same bytes, needs fresh evidence.
    internal static GivePackage ObserveBoundSources(ImmutableArray<SourceText> sources, string entry,
        out ImmutableArray<(SourceText Source, ApplicationSites Sites)> documents)
    {
        if (sources.IsDefault || sources.Length is < 2 or > 16 ||
            sources.Any(s => s == null || string.IsNullOrWhiteSpace(s.Path)) ||
            sources.Select(s => s.Path).Distinct(StringComparer.Ordinal).Count() != sources.Length)
            throw new InvalidDataException("Select a saved caller and 1..15 different library sources.");

        var capture = sources.Select(s => (Source: s, Sites: ApplicationSites.BoundCapture())).ToList();
        var package = new GivePackage(GiveTextMode.Inline, sources, null, null, default, [entry],
            new(), false, operationSites: capture);
        var observed = ImmutableArray.CreateBuilder<(SourceText, ApplicationSites)>(capture.Count);
        var units = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (source, sites) in capture)
        {
            var file = package.EditableDeclarations(source.Path);
            if (file == null || !ReferenceEquals(file.Source, source) || !units.Add(file.Name))
                throw new InvalidDataException($"Cannot identify a unique declaration file for {source.Path}.");
            if (!file.Hooks.IsEmpty)
                throw new InvalidDataException($"{source.Path}: Select a pure scoped module and caller. Even unused hooks require a different host.");
            if (observed.Count == 0 && (entry != file.Name + ".main" || !file.Public.Contains("main")))
                throw new InvalidDataException($"{source.Path}: Select the file declaring public int main(int).");
            observed.Add((source, sites.Verified(file, package.Model.Definitions)));
        }
        documents = observed.MoveToImmutable();
        return package;
    }
}

public sealed partial class ApplicationSites
{
    // Only the cold editor capture records declaration tokens. Hand out a
    // separate, closed set of sites on final Plan objects. Do not consult
    // another body with equal bytes, or expose a lazy definition emitted later.
    private Dictionary<Plan, TextSpan>? declarations;
    internal static ApplicationSites BoundCapture() =>
        new() { declarations = new(ReferenceEqualityComparer.Instance) };

    internal ApplicationSites Verified(GiveUnit file, IEnumerable<NamedPlan> definitions)
    {
        var result = new ApplicationSites();
        if (declarations == null || file.TemplateLibrary || !file.Parts.IsEmpty) return result;
        var methods = file.Root.Functions.Where(f => f.TypeParameter == null)
            .ToLookup(f => file.Name + "." + f.Name.Text, StringComparer.Ordinal);
        foreach (var body in definitions)
        {
            if (!declarations.TryGetValue(body.Plan, out var name) ||
                !locations.TryGetValue(body.Plan, out var observed) ||
                methods[body.Name].ToArray() is not [var method] || method.Name.Span != name ||
                name.Length == 0 || method.Span.End > file.Source.Text.Length ||
                observed.Frozen != (method.ConstantKeyword != null)) continue;

            var spans = new TextSpan[body.Plan.Steps.Length];
            result.locations.Add(body.Plan, (spans, observed.Frozen));
            // The named plan of a constant loads its value. Only the caller's
            // actual reference can be a runtime stop, never its initializer.
            if (observed.Frozen) continue;
            var nodes = method.LocalNodes().ToLookup(node => node.Span);
            for (int i = 0; i < spans.Length; ++i)
            {
                var span = observed.Spans[i];
                if (span.Length == 0 || span.Start < method.Span.Start || span.End > method.Span.End) continue;
                string operation = body.Plan.Steps[i].Activity.Name;
                if (nodes[span].Count(node => Matches(node, operation)) == 1) spans[i] = span;
            }
        }
        return result;
    }

    // Lowering can give a synthetic step the span of its enclosing syntax.
    // Admit a direct source operation only, including calls across imports.
    private static bool Matches(SyntaxNode node, string operation)
    {
        bool Calls(string name) => operation.StartsWith("call.", StringComparison.Ordinal) &&
            operation.EndsWith("." + name, StringComparison.Ordinal);
        return node switch
        {
            InvocationSyntax call => operation == call.Name.Text || Calls(call.Name.Text),
            ReferenceSyntax reference => Calls(reference.Name.Text),
            FieldExpressionSyntax => operation.StartsWith("Field.", StringComparison.Ordinal),
            ConditionSyntax => operation == "Require",
            IntegerSyntax => operation == "Const",
            BinaryExpressionSyntax { UpdateSuffix: null } binary => operation == (binary.Operator.Kind switch
            {
                TokenKind.Plus => "Add", TokenKind.Minus => "Sub", TokenKind.Star => "Mul",
                TokenKind.Slash => "Div", TokenKind.Percent => "Mod", TokenKind.Less => "Less",
                TokenKind.Greater => "Greater", TokenKind.LessEqual => "AtMost", TokenKind.GreaterEqual => "AtLeast",
                TokenKind.EqualEqual => "Same", TokenKind.NotEqual => "Different",
                _ => null
            }),
            _ => false
        };
    }
}
