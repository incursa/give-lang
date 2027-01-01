// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    public static GiveAnalysis ObserveApplication(SyntaxTree tree, out ApplicationSites sites)
    {
        sites = new();
        var build = new ConstantBuild(new()) { Sites = sites };
        return BindGiveCore(tree, GiveTextMode.Inline, false, build).Plan();
    }
}

/// <summary>Ephemeral UTF-16 origins keyed by the exact retained plan, outside its wire format.</summary>
public sealed partial class ApplicationSites
{
    private readonly Dictionary<Plan, (TextSpan[] Spans, bool Frozen)> locations = new(ReferenceEqualityComparer.Instance);
    public IReadOnlyList<TextSpan> For(Plan plan) => locations.TryGetValue(plan, out var entry) ? entry.Spans : [];
    public bool IsFrozen(Plan plan) => locations.TryGetValue(plan, out var entry) && entry.Frozen;

    internal void RememberPart(Plan plan, TextSpan[] spans, bool frozen = false)
    {
        if (declarations == null) locations.Add(plan, (spans, frozen));
    }

    internal void Remember(ImmutableArray<NamedPlan> parts, IEnumerable<TextSpan> steps, bool frozen = false,
        FunctionSyntax? declaration = null)
    {
        if (declarations != null)
        {
            if (parts is not [var body] || declaration is not
                { TypeParameter: null, DeclaringType: null, ClosedLabel: null, TemplateOwner: null }) return;
            declarations.Add(body.Plan, declaration.Name.Span);
        }
        // Split emits the suffix first, in reverse order of the original body.
        // Ignore forwarded argument slots and synthesized continuation calls.
        using var source = steps.GetEnumerator();
        for (int i = parts.Length - 1; i >= 0; --i)
        {
            var plan = parts[i].Plan;
            var spans = new TextSpan[plan.Steps.Length];
            int end = spans.Length - (i == 0 ? 0 : 1);
            for (int j = 0; j < end; ++j)
                if (plan.Steps[j].Activity.Form != Form.Argument && source.MoveNext())
                    spans[j] = source.Current;
            locations.Add(plan, (spans, frozen));
        }
    }
}
