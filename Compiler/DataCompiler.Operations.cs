// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private sealed partial class Analysis
    {
        private const int OriginalDispatchWidth = 16;

        // A contract carries one private selector per virtual operation. The
        // selector travels with the immutable value through calls and choices.
        // Concrete records have no hidden fields. Projection supplies the tags.
        private sealed class Dispatch(Definition entry, OperationSyntax syntax)
        {
            public Definition Entry { get; } = entry;
            public OperationSyntax Syntax { get; } = syntax;
            public List<Definition> Alternatives { get; } = [];
            public Dictionary<Definition, int> Selectors { get; } = [];
            public Dictionary<string, int> Overrides { get; } = new(StringComparer.Ordinal);
            public bool Relative { get; } = syntax.Signature.ReturnType!.Text == "Self" ||
                syntax.Signature.ParameterTypes.Skip(1).Any(p => p.Text == "Self");
            public Dictionary<string, Definition> Instances { get; } = new(StringComparer.Ordinal);
            public int Fallback { get; set; } = -1;
        }

        // Each instance has a concrete signature, but its public clauses see
        // only the declaring view. An erased receiver cannot recover its type.
        private sealed record Instance(Dispatch Method, Definition Provider);
        private readonly Dictionary<Definition, Instance> instances = [];

        private static FunctionSyntax Substitute(FunctionSyntax fn, string type)
        {
            SyntaxToken Replace(SyntaxToken token) => token.Text == "Self" ? token with { Text = type } : token;
            return fn with
            {
                ParameterTypes = [fn.ParameterTypes[0] with { Text = type }, .. fn.ParameterTypes.Skip(1).Select(Replace)],
                ReturnType = Replace(fn.ReturnType!)
            };
        }

        private readonly Dictionary<string, Dispatch> dispatch = new(StringComparer.Ordinal);
        private readonly Dictionary<string, ImmutableArray<Dispatch>> slotsByContract = new(StringComparer.Ordinal);

        private ImmutableArray<Dispatch> Methods(TypeDeclarationSyntax type) =>
            slotsByContract.TryGetValue(type.Name.Text, out var methods) ? methods : [];

        private void CheckOperations(List<Definition> definitions)
        {
            foreach (var type in records.Values)
            foreach (var declaration in type.Methods)
            {
                var fn = Substitute(declaration.Signature, type.Name.Text);
                string name = fn.Name.Text;
                if (name == "main" || IsOperation(name) || functions.ContainsKey(name) || !operations.Add(name))
                {
                    Error("GV2012", fn.Name.Span, "Operation names must be unique.");
                    continue;
                }
                CheckLibraryParameters(fn);
                var entry = new Definition(fn, TypeOf(fn.ReturnType!), fn.ParameterTypes.Select(TypeOf).ToArray());
                functions.Add(name, entry);
                definitions.Add(entry);
                contractHelpers.Add(entry);
                dispatch.Add(name, new(entry, declaration));
            }

            foreach (var type in records.Values.Where(t => t.Kind is DeclarationKind.Shape or DeclarationKind.Interface))
            {
                var methods = lineage[type.Name.Text].SelectMany(t => t.Methods)
                    .Select(m => dispatch.GetValueOrDefault(m.Signature.Name.Text)).OfType<Dispatch>().ToImmutableArray();
                if (retainedCalls && (long)type.Fields.Length + methods.Length > RecordLeaves)
                    Error("GV2004", type.Name.Span, $"The retained contract and its selectors exceed {RecordLeaves} fields.");
                if (OriginalLayout && methods.Length > OriginalDispatchWidth)
                    Error("GV2012", type.Name.Span, "At most 16 virtual operations per contract.");
                slotsByContract.Add(type.Name.Text, methods);
            }

            // A Self operation has a separate checked wrapper for each
            // concrete implementation. Give each wrapper a private body name
            // without changing its source operation or the provider lookup.
            HashSet<string>? bodyNames = null;
            int nextLabel = 0;
            string WrapperLabel()
            {
                bodyNames ??= functions.Values.Select(f => f.Syntax.BodyName).ToHashSet(StringComparer.Ordinal);
                string label;
                do label = "_Self" + (++nextLabel).ToString(System.Globalization.CultureInfo.InvariantCulture);
                while (!bodyNames.Add(label));
                return label;
            }

            int Register(Dispatch method, SyntaxToken token, string? receiver = null)
            {
                var signature = method.Entry.Syntax;
                if (method.Relative)
                {
                    if (receiver == null)
                    {
                        Error("GV2014", token.Span, "Self operations need a concrete override for each provider.");
                        return -1;
                    }
                    signature = Substitute(method.Syntax.Signature, receiver);
                }
                if (!functions.TryGetValue(token.Text, out var candidate) || candidate.Syntax.MutParameter != null || operations.Contains(token.Text) ||
                    candidate.Syntax.ReturnType?.Text != signature.ReturnType?.Text ||
                    !candidate.Syntax.ParameterTypes.Select(t => t.Text).SequenceEqual(signature.ParameterTypes.Select(t => t.Text)))
                {
                    Error("GV2012", token.Span, method.Relative
                        ? "Self and the receiver must match the concrete provider throughout the signature."
                        : "Implementation must take the declaring view first and match the signature exactly.");
                    return -1;
                }
                if (method.Selectors.TryGetValue(candidate, out int index)) return index;
                if (OriginalLayout && method.Alternatives.Count == OriginalDispatchWidth)
                {
                    Error("GV2012", token.Span, "At most 16 distinct implementations per operation.");
                    return -1;
                }
                if (method.Relative)
                {
                    var wrapper = new Definition(signature with { ClosedLabel = WrapperLabel() },
                        candidate.Result, candidate.Parameters);
                    method.Instances.Add(receiver!, wrapper);
                    instances.Add(wrapper, new(method, candidate));
                    definitions.Add(wrapper);
                    contractHelpers.Add(wrapper);
                }
                contractHelpers.Add(candidate);
                index = method.Alternatives.Count;
                method.Selectors.Add(candidate, index);
                method.Alternatives.Add(candidate);
                return index;
            }

            foreach (var method in dispatch.Values)
                if (method.Syntax.Default is { } helper)
                    method.Fallback = Register(method, helper);

            foreach (var concrete in records.Values.Where(t => t.Kind == DeclarationKind.Record))
            {
                foreach (var item in concrete.Overrides)
                {
                    if (!dispatch.TryGetValue(item.Operation.Text, out var method) ||
                        !CompatibleFields(concrete, records[method.Entry.Syntax.ParameterTypes[0].Text]) ||
                        method.Overrides.ContainsKey(concrete.Name.Text))
                        Error("GV2012", item.Operation.Span, "Expected one override of an applicable operation.");
                    else
                        method.Overrides.Add(concrete.Name.Text, Register(method, item.Implementation, concrete.Name.Text));
                }
                foreach (var token in concrete.Interfaces.Append(concrete.BaseType).OfType<SyntaxToken>())
                    if (records.TryGetValue(token.Text, out var target) && !ProvidesMethods(concrete, target))
                        Error("GV2012", token.Span, "Missing a required operation implementation.");
            }
        }

        private bool ProvidesMethods(TypeDeclarationSyntax source, TypeDeclarationSyntax target) =>
            Methods(target).All(m => Methods(source).Contains(m) ||
                m.Overrides.GetValueOrDefault(source.Name.Text, m.Fallback) >= 0);
    }
}
