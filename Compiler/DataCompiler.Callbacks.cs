// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private sealed partial class Analysis
    {
        // The open checker admits a single nonescaping predicate. Each use
        // receives a distinct private definition with ordinary, owned ports.
        // Its lexical predicate points at a caller-owned lambda. Capturing
        // the original slots preserves sharing and leaves evaluation lazy.
        private readonly Dictionary<string, FunctionSyntax> callbacks = new(StringComparer.Ordinal);

        private BoundLambda? BindCallback(FunctionSyntax template, ref InvocationSyntax call, Definition parent,
            Dictionary<string, Value> locals, HashSet<string> declared, Dictionary<string, BoundLambda> available)
        {
            int position = template.ParameterTypes.IndexOf(template.ParameterTypes.First(p => p.Text == "bool(int)"));
            if (call.IsMember || call.Arguments.Length != template.Parameters.Length ||
                call.Arguments[position] is not ComputedArgumentSyntax
                {
                    Expression: LambdaSyntax { Parameters.Length: 1, ParameterTypes: [{ Text: "int" }],
                        Expression: not null } lambda
                } || call.Arguments.Count(a => a is ComputedArgumentSyntax { Expression: LambdaSyntax }) != 1)
            {
                Error("GV2036", call.Span, $"Expected one inline (int index) => bool expression at argument {position + 1}.");
                return null;
            }

            var binding = call.Name with { Text = "$predicate", Span = lambda.Span };
            var scope = new Dictionary<string, BoundLambda>(available, StringComparer.Ordinal);
            BindLambda(binding, lambda, parent, locals, declared, scope);
            if (!scope.TryGetValue(binding.Text, out var predicate) || errors.Count != 0) return null;
            if (predicate.Target.Result != TextKind.Bool || predicate.Target.Parameters[0] != TextKind.Int)
            {
                Error("GV2036", lambda.Span, "The predicate must accept int and return bool.");
                return null;
            }

            var names = template.Parameters.RemoveAt(position);
            var types = template.ParameterTypes.RemoveAt(position);
            int offset = names.Length;
            if (OriginalLayout && offset + predicate.Captures.Length > MaxParameters)
            {
                Error("GV2038", call.Span, $"At most {MaxParameters} predicate helper inputs including captures are supported.");
                return null;
            }
            names = names.AddRange(Enumerable.Range(0, predicate.Captures.Length).Select(i =>
                binding with { Text = "$capture" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) }));
            types = types.AddRange(predicate.Target.Syntax.ParameterTypes.Skip(1));
            string key;
            do { key = "Lambda" + nextLambda++.ToString(System.Globalization.CultureInfo.InvariantCulture); }
            while (functions.ContainsKey(key));

            var syntax = template with
            {
                Name = call.Name with { Text = key }, Parameters = names, ParameterTypes = types,
                ClosedLabel = null, PackageOrigin = parent.Syntax.PackageOrigin
            };
            var target = new Definition(syntax, TextKind.Bool,
                [.. types.Take(offset).Select(TypeOf), .. predicate.Captures.Select(c => c.Kind)])
                { IsLambda = true, LexicalOwner = parent.LexicalOwner ?? parent };
            var inherited = new Dictionary<string, BoundLambda>(StringComparer.Ordinal)
            {
                [template.Parameters[position].Text] = new(predicate.Target,
                    [.. predicate.Captures.Select((c, i) => c with { Slot = offset + i })])
            };
            Bind(target, inherited);
            if (errors.Count != 0) return null;
            lambdaBodies.Add(target);
            call = call with { Arguments = call.Arguments.RemoveAt(position) };
            return new(target, predicate.Captures);
        }
    }
}
