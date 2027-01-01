// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    // A closure is a lexical reference to one definition and a vector of
    // producer slots in the current frame. No callable enters a data port.
    private sealed record BoundLambda(Definition Target, ImmutableArray<Value> Captures)
    {
        internal int Arity => Target.Parameters.Length - Captures.Length;
    }

    private sealed partial class Analysis
    {
        private readonly List<Definition> lambdaBodies = [];
        private int nextLambda;
        public ImmutableDictionary<TextSpan, string> LocalResults()
        {
            var results = ImmutableDictionary.CreateBuilder<TextSpan, string>();
            foreach (var local in lambdaBodies)
                if (local.Syntax.ReturnType is { } type) results[local.Syntax.Name.Span] = DisplayRecord(type.Text);
            return results.ToImmutable();
        }

        private void BindLambda(SyntaxToken binding, LambdaSyntax lambda, Definition parent,
            Dictionary<string, Value> locals, HashSet<string> declared, Dictionary<string, BoundLambda> functionsInScope)
        {
            var owner = parent.Syntax;
            var names = lambda.Parameters.ToList();
            var types = lambda.ParameterTypes.Select(t => LexicalType(t, owner)).ToList();
            var kinds = types.Select(TypeOf).ToList();
            var captures = ImmutableArray.CreateBuilder<Value>();
            var direct = new HashSet<string>(StringComparer.Ordinal);
            foreach (var name in names)
                if (declared.Contains(name.Text))
                    Error("GV2036", name.Span, $"Parameter '{name.Text}' hides an existing binding.");
            foreach (var type in types)
                if (type.Text == "view")
                    Error("GV2038", type.Span, "Use an owned parameter in a local function. Retain the view before calling.");
            foreach (var reference in lambda.Body.DescendantNodes().Prepend(lambda.Body).OfType<ReferenceSyntax>())
            {
                string name = reference.Name.Text;
                if (!locals.TryGetValue(name, out var outer) || !direct.Add(name)) continue;
                Capture(outer, reference.Name);
            }

            var inherited = LiftFunctions([lambda.Body], functionsInScope, Capture);
            if (OriginalLayout && names.Count > MaxParameters)
            {
                Error("GV2038", binding.Span, $"The current call representation allows {MaxParameters} parameters including captures. This function needs {names.Count}.");
                return;
            }
            // Synthetic names are excluded from source lookup. Only a call
            // through the lexical binding can reach the body.
            string key;
            do { key = "Lambda" + nextLambda++.ToString(System.Globalization.CultureInfo.InvariantCulture); }
            while (functions.ContainsKey(key));
            var syntax = new FunctionSyntax(binding with { Text = key }, [.. names], [], [], lambda.Span)
            {
                ParameterTypes = [.. types], ReturnExpression = lambda.Expression,
                Body = lambda.Block == null ? [] : [lambda.Block],
                DeclaringType = owner.DeclaringType, PackageOrigin = owner.PackageOrigin, StringAlias = owner.StringAlias,
                PrimitiveAliases = owner.PrimitiveAliases
            };
            var target = new Definition(syntax, null, [.. kinds])
                { IsLambda = true, LexicalOwner = parent.LexicalOwner ?? parent };
            Bind(target, inherited, lambda, declared);
            lambdaBodies.Add(target);
            functionsInScope.Add(binding.Text, new(target, captures.DrainToImmutable()));

            Value Capture(Value outer, SyntaxToken name)
            {
                if (outer.Kind == TextKind.View)
                    Error("GV2038", name.Span, $"Cannot capture borrowed view '{name.Text}'. Bind Retain(view) outside the local function.");
                string type = outer.Product ?? (outer.Kind is { } k ? Name(k) : "int");
                names.Add(name);
                types.Add(name with { Text = type });
                kinds.Add(outer.Kind);
                captures.Add(outer);
                return outer with { Slot = names.Count - 1 };
            }
        }

        // A named retained callee has a pure contract. A nonescaping local
        // with an explicit hook belongs to its caller instead. Copy the bound
        // instructions at each use, preserving aliases, value guards and
        // successful predecessor intervals. Never copy the capture producers.
        private void ExpandHostLocals(HashSet<Definition> hostLocals)
        {
            if (hostLocals.Count == 0) return;
            bool Inline(Instruction step) => step.Target != null && hostLocals.Contains(step.Target);

            // An exponential call tree can exceed the host array size long
            // before its final body is reached. Size the entire dependency
            // chain first and only materialize locals needed by viable roots.
            var sizes = new Dictionary<Definition, int>();
            foreach (var owner in dependencyOrder)
            {
                int count = 0;
                foreach (var step in owner.Steps)
                {
                    int added = Inline(step) ? sizes[step.Target!] : 1;
                    if (added > EntryPackage.MaxExpansionSteps - owner.Parameters.Length - count)
                    {
                        owner.LocalExpansionLimit = step.Span;
                        count = int.MaxValue;
                        break;
                    }
                    count += added;
                }
                sizes.Add(owner, count);
            }
            var needed = new HashSet<Definition>();
            for (int i = dependencyOrder.Count - 1; i >= 0; i--)
            {
                var owner = dependencyOrder[i];
                if (owner.LocalExpansionLimit != null || hostLocals.Contains(owner) && !needed.Contains(owner)) continue;
                foreach (var step in owner.Steps)
                    if (Inline(step)) needed.Add(step.Target!);
            }
            foreach (var owner in dependencyOrder)
            {
                if (owner.LocalExpansionLimit != null || hostLocals.Contains(owner) && !needed.Contains(owner)) continue;
                var source = owner.Steps;
                if (!source.Any(Inline)) continue;
                int n = owner.Parameters.Length;

                var before = new int[source.Count + 1];
                for (int i = 0; i < source.Count; i++)
                    before[i + 1] = before[i] + (Inline(source[i]) ? sizes[source[i].Target!] : 1);
                var output = new List<Instruction>(before[^1]);
                var slots = new int[source.Count];
                int Slot(int id) => id < n ? id : slots[id - n];

                for (int i = 0; i < source.Count; i++)
                {
                    var step = source[i];
                    var outer = Map(step, Slot, j => before[j]);
                    if (!Inline(step))
                    {
                        slots[i] = n + output.Count;
                        output.Add(outer);
                        continue;
                    }

                    var local = step.Target!;
                    int prefix = output.Count;
                    int Inner(int id) => id < outer.Inputs.Length ? outer.Inputs[id] :
                        n + prefix + id - outer.Inputs.Length;
                    foreach (var child in local.Steps)
                    {
                        var mapped = Map(child, Inner, j => prefix + j);
                        var c = mapped.Context;
                        var context = outer.Context;
                        if (c.Start != c.End) context = context with { Start = c.Start, End = c.End };
                        foreach (int guard in c.Guards.AsSpan()) context = context.Under(guard);
                        output.Add(mapped with
                        {
                            Context = context with { Required = c.Required || context.Required },
                            PrivateUntil = mapped.PrivateUntil == 0 ? outer.PrivateUntil : mapped.PrivateUntil
                        });
                    }
                    slots[i] = Inner(local.Output);
                }
                owner.Output = Slot(owner.Output);
                source.Clear();
                source.AddRange(output);
            }

            static Instruction Map(Instruction step, Func<int, int> slot, Func<int, int> boundary)
            {
                var c = step.Context;
                return step with
                {
                    Inputs = [.. step.Inputs.Select(slot)],
                    Context = new(boundary(c.Start), boundary(c.End),
                        c.Guards.IsDefault ? default : [.. c.Guards.Select(g => Math.Sign(g) * (slot(Math.Abs(g) - 1) + 1))],
                        c.Required),
                    PrivateUntil = step.PrivateUntil == 0 ? 0 : boundary(step.PrivateUntil)
                };
            }
        }

        // Calling an outer lambda from a loop or another lambda must pass its
        // original captures, even if the accumulator now has a newer version.
        private static Dictionary<string, BoundLambda> LiftFunctions(IEnumerable<SyntaxNode> parts,
            Dictionary<string, BoundLambda> available, Func<Value, SyntaxToken, Value> capture)
        {
            var lifted = new Dictionary<string, BoundLambda>(StringComparer.Ordinal);
            if (available.Count == 0) return lifted;
            var aliases = new Dictionary<Value, Value>();
            foreach (var part in parts)
            foreach (var call in part.DescendantNodes().Prepend(part).OfType<InvocationSyntax>())
            {
                string name = call.Name.Text;
                if (call.IsMember || lifted.ContainsKey(name) || !available.TryGetValue(name, out var closure)) continue;
                var args = ImmutableArray.CreateBuilder<Value>();
                foreach (var original in closure.Captures)
                {
                    if (!aliases.TryGetValue(original, out var formal))
                    {
                        var token = call.Name with { Text = "$capture" + aliases.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) };
                        aliases.Add(original, formal = capture(original, token));
                    }
                    args.Add(formal);
                }
                lifted.Add(name, closure with { Captures = args.DrainToImmutable() });
            }
            return lifted;
        }
    }
}
