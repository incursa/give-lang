// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

using Monad.Computation;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private sealed partial class Analysis
    {
        private const int MaxContracts = 16;
        private readonly Dictionary<string, ImmutableArray<TypeDeclarationSyntax>> lineage = new(StringComparer.Ordinal);
        private readonly Dictionary<string, ImmutableArray<Definition>> validators = new(StringComparer.Ordinal);

        private bool Compatible(TypeDeclarationSyntax source, TypeDeclarationSyntax target) =>
            CompatibleFields(source, target) && ProvidesMethods(source, target);

        private bool CompatibleFields(TypeDeclarationSyntax source, TypeDeclarationSyntax target) =>
            !source.IsUnion && !arrays.ContainsKey(source.Name.Text) && !representationOwners.ContainsKey(source.Name.Text) &&
            Provides(source, target) && (target.Kind == DeclarationKind.Shape ||
                target.Kind == DeclarationKind.Interface && Implements(source, target.Name.Text));

        // Resolve from the original declarations so a forward reference and a
        // backward reference produce the same field order. Keep syntax untouched.
        private void ResolveContracts()
        {
            var declarations = new Dictionary<string, TypeDeclarationSyntax>(records, StringComparer.Ordinal);
            foreach (var type in declarations.Values)
            {
                records[type.Name.Text] = ResolveContract(type, declarations, out var chain,
                    (at, message) => Error("GV2006", at.Span, message));
                lineage.Add(type.Name.Text, chain);
            }
        }

        private TypeDeclarationSyntax ResolveContract(TypeDeclarationSyntax type,
            Dictionary<string, TypeDeclarationSyntax> declarations, out ImmutableArray<TypeDeclarationSyntax> lineage,
            Action<SyntaxToken, string> invalid)
        {
            var chain = new Stack<TypeDeclarationSyntax>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var cursor = type;
            while (true)
            {
                chain.Push(cursor);
                seen.Add(cursor.Name.Text);
                if (cursor.BaseType is not { } parent) break;
                var expected = cursor.Kind == DeclarationKind.Record ? DeclarationKind.Shape : cursor.Kind;
                if (!declarations.TryGetValue(parent.Text, out cursor) || cursor.Kind != expected)
                {
                    invalid(parent, "A record can extend a shape. Contracts extend only their own kind.");
                    break;
                }
                if (seen.Contains(parent.Text) || chain.Count == MaxContracts)
                {
                    invalid(parent, "Expected an acyclic chain of at most 16 contracts.");
                    break;
                }
            }
            lineage = [.. chain];
            if (chain.Count == 1) return type;
            var fields = chain.SelectMany(t => t.Fields).ToImmutableArray();
            if (fields.Length > RecordLeaves || fields.Select(f => f.Name.Text).Distinct(StringComparer.Ordinal).Count() != fields.Length)
            {
                invalid(type.Name, $"Inherited fields must have distinct names and total at most {RecordLeaves}.");
                return type;
            }
            return type with { Fields = fields };
        }

        private bool Implements(TypeDeclarationSyntax source, string destination)
        {
            bool Includes(string name) => lineage.TryGetValue(name, out var chain) &&
                chain.Any(type => type.Name.Text == destination);
            return source.Kind == DeclarationKind.Interface && Includes(source.Name.Text) ||
                source.Interfaces.Any(token => Includes(token.Text));
        }

        private readonly HashSet<Definition> contractHelpers = [];
        private readonly HashSet<string> operations = new(StringComparer.Ordinal);

        // Named operations are pure helpers over immutable receivers. Each
        // validator sees the declaring contract's fields in declaration order.
        private void CheckRequirements()
        {
            foreach (var type in records.Values)
            {
                foreach (var member in type.Members)
                {
                    string key = type.Name.Text + "." + member.Name.Text;
                    if (!functions.TryGetValue(key, out var fn)) continue;
                    if (member.OperatorToken is { } token)
                    {
                        RegisterOperator(type.Name.Text, fn, token);
                        continue;
                    }
                    if (operations.Add(key)) contractHelpers.Add(fn);
                }
                foreach (var operation in type.Operations)
                {
                    if (!functions.TryGetValue(operation.Text, out var method) ||
                        method.Syntax.MutParameter != null || method.Syntax.ParameterTypes.Length == 0 ||
                        method.Syntax.ParameterTypes[0].Text != type.Name.Text ||
                        !operations.Add(operation.Text))
                        Error("GV2011", operation.Span, "Expected a unique operation taking this contract as its first argument.");
                    else contractHelpers.Add(method);
                }
                var checks = ImmutableArray.CreateBuilder<Definition>();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var owner in lineage[type.Name.Text])
                {
                    var fields = records[owner.Name.Text].Fields;
                    foreach (var name in owner.Requirements)
                    {
                        if (!seen.Add(name.Text) || seen.Count > MaxContracts)
                        {
                            Error("GV2006", name.Span, "Expected at most 16 distinct validators including inherited ones.");
                            break;
                        }
                        if (!functions.TryGetValue(name.Text, out var fn) || fn.Syntax.MutParameter != null || fn.Result is not (TextKind.Int or TextKind.Bool) ||
                            !fields.Select(f => f.Type.Text).SequenceEqual(fn.Syntax.ParameterTypes.Select(p => p.Text)))
                        {
                            Error("GV2006", name.Span, $"'{name.Text}' must accept the declared fields in order and return bool or int.");
                            continue;
                        }
                        if (fields.Length <= type.Fields.Length) checks.Add(fn);
                    }
                }
                validators.Add(type.Name.Text, checks.ToImmutable());
            }
        }

        // A nested serial helper creates an unconditional completion obligation.
        // A validator must remain lazy when its projected value is unused.
        private void CheckValidatorBarriers()
        {
            // Fold steps are named resources, outside the inline expansion
            // graph. Follow them even through other pure helper calls.
            var pending = new Queue<Definition>(validators.Values.SelectMany(f => f).Union(contractHelpers));
            var seen = new HashSet<Definition>();
            while (pending.TryDequeue(out var fn))
            {
                if (!seen.Add(fn)) continue;
                if (fn.Barrier is { } span)
                {
                    Error("GV2006", span, "A contract helper or operation cannot use serial execution.");
                    continue;
                }
                foreach (var step in fn.Steps)
                {
                    if (step.Target != null) pending.Enqueue(step.Target);
                    else if (Iteration.IsOperation(step.Op) && step.Resource is { } key)
                        pending.Enqueue(loopSteps[key]);
                    else if (step.Op is "Fold" or "FoldBytes" && step.Resource is { } name &&
                        functions.TryGetValue(name, out var stepFunction)) pending.Enqueue(stepFunction);
                }
            }
        }
    }
}
