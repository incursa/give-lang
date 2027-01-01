// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using Monad.Computation.Proofs;

namespace Monad.Compiler;

/// <summary>Verified, compile-time declarations. This path never links a
/// provider, evaluates an initializer or runs a user function.</summary>
public sealed class GiveTheorems
{
    private sealed record Declaration(GiveUnit File, TheoremSyntax Syntax)
    {
        internal string Qualified => File.Name + "." + Syntax.Name.Text;
        internal bool Public => File.PublicTheorems.Contains(Syntax.Name.Text);
        internal bool Visible(IReadOnlySet<string>? sealedNames) => Public ||
            sealedNames?.Contains(File.Name) != true && File.InternalTheorems.Contains(Syntax.Name.Text);
    }

    private readonly IReadOnlySet<string>? sealedNamespaces;
    private readonly Dictionary<string, GiveUnit?> editable = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> imports = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Declaration> names = new(StringComparer.Ordinal);
    private readonly List<Declaration> ordered = [];
    public ProofModel Model { get; }

    public GiveTheorems(ImmutableArray<SourceText> sources) : this(Parse(sources), standalone: true) { }

    private static ImmutableArray<GiveUnit> Parse(ImmutableArray<SourceText> sources)
    {
        var budget = new GiveBuildBudget();
        if (sources.IsDefaultOrEmpty || sources.Length > budget.Units)
            throw new InvalidDataException($"Expected 1..{budget.Units} theorem sources.");
        int bytes = 0;
        foreach (var source in sources)
        {
            ArgumentNullException.ThrowIfNull(source);
            int length = GiveProject.SourceByteCount(source);
            if (length > 1 << 20 || (bytes += length) > budget.SourceBytes)
                throw new InvalidDataException("Theorem source exceeds 1 MiB per file or 8 MiB in total.");
        }
        return [.. GiveTemplates.ParseSources(sources, null, budget, new(StringComparer.Ordinal), [])];
    }

    internal GiveTheorems(ImmutableArray<GiveUnit> files, bool standalone = false,
        IReadOnlySet<string>? sealedNames = null)
    {
        sealedNamespaces = sealedNames;
        foreach (var file in files)
        {
            if (!editable.TryAdd(file.Source.Path, file)) editable[file.Source.Path] = null;
            if (!imports.TryGetValue(file.Name, out var imported))
                imports.Add(file.Name, imported = new(StringComparer.Ordinal));
            imported.UnionWith(file.Imports);
            foreach (var t in file.Root.Theorems)
            {
                var declaration = new Declaration(file, t);
                if (names.Count == 32)
                    throw file.Error(new("GV2111", "Expected at most 32 theorems per build.", t.Name.Span));
                if (!names.TryAdd(declaration.Qualified, declaration))
                    throw file.Error(new("GV2113", $"Duplicate theorem '{declaration.Qualified}'.", t.Name.Span));
            }
        }
        if (names.Count == 0) throw new InvalidDataException("Expected at least one Give theorem.");
        foreach (var file in files)
            foreach (var token in file.Root.Functions.Select(f => f.Name)
                .Concat(file.Root.Types.Select(t => t.Name)).Concat(file.Hooks.Select(h => h.Signature.Name)))
                if (names.ContainsKey(file.Name + "." + token.Text))
                    throw file.Error(new("GV2113", $"'{token.Text}' also names a theorem.", token.Span));

        // Make every imported lemma available before bounded search in its
        // consumer, regardless of namespace spelling and source order. Only
        // the package binder can supply runtime imports outside these files.
        var pending = imports.Keys.ToDictionary(name => name, _ => 0, StringComparer.Ordinal);
        var dependents = imports.Keys.ToDictionary(name => name, _ => new List<string>(), StringComparer.Ordinal);
        foreach (var (name, dependencies) in imports)
        foreach (string dependency in dependencies.Order(StringComparer.Ordinal))
        {
            if (!dependents.TryGetValue(dependency, out var clients))
            {
                if (!standalone) continue;
                var file = files.First(f => f.Name == name && f.Imports.Contains(dependency));
                throw file.Error(new("GV2113", $"Missing theorem namespace '{dependency}'.", default));
            }
            clients.Add(name);
            pending[name]++;
        }
        var ready = new SortedSet<string>(pending.Keys.Where(n => pending[n] == 0), StringComparer.Ordinal);
        var rank = new Dictionary<string, int>(StringComparer.Ordinal);
        while (ready.Min is { } next)
        {
            ready.Remove(next);
            rank.Add(next, rank.Count);
            foreach (var client in dependents[next])
                if (--pending[client] == 0) ready.Add(client);
        }
        if (rank.Count != pending.Count)
            throw new InvalidDataException("GV2113 Cyclic namespace imports in theorem sources.");

        // Dependencies precede the declarations that cite them. No dependence
        // on file paths or on the order in which a host supplied the files.
        var bound = new Dictionary<string, ProofTheorem>(StringComparer.Ordinal);
        var active = new HashSet<string>(StringComparer.Ordinal);
        void Bind(Declaration d)
        {
            if (bound.ContainsKey(d.Qualified)) return;
            if (!active.Add(d.Qualified))
                throw d.File.Error(new("GV2112", "Circular proof derivation.", d.Syntax.Name.Span));
            ProofTheorem theorem = new Binder(d, call => Predicate(d, call), token =>
            {
                Declaration lemma = Resolve(d, token);
                Bind(lemma);
                return bound[lemma.Qualified];
            }).Build();
            if (theorem.Steps.IsEmpty)
            {
                bool Visible(string name)
                {
                    var declaration = names[name];
                    try { return ReferenceEquals(Resolve(d, declaration.Syntax.Name), declaration); }
                    catch (InvalidDataException) { return false; }
                }
                try
                {
                    theorem = GiveProofInference.InferVisible(theorem,
                        [.. ordered.Select(prior => bound[prior.Qualified])], Visible);
                }
                catch (InvalidDataException error)
                {
                    throw d.File.Error(new("GV2115", "Proof unknown. " + error.Message +
                        " Supply explicit by steps or check the hypotheses.", d.Syntax.Name.Span));
                }
            }
            active.Remove(d.Qualified);
            ordered.Add(d);
            bound.Add(d.Qualified, theorem);
        }
        foreach (var d in names.Values.OrderBy(d => rank[d.File.Name])
            .ThenBy(d => d.File.Source.Text, StringComparer.Ordinal).ThenBy(d => d.Syntax.Span.Start)) Bind(d);

        ProofModel all = new([.. ordered.Select(d => bound[d.Qualified])]);
        try { ProofChecker.Check(all); }
        catch (InvalidDataException)
        {
            // Only on failure, locate the first invalid declaration. Bound by
            // the model's 32-declaration cap, including dormant private lemmas.
            for (int i = 0; i < ordered.Count; i++)
            {
                try { ProofChecker.Check(new(all.Theorems[..(i + 1)])); }
                catch (InvalidDataException e)
                {
                    var d = ordered[i];
                    throw d.File.Error(new("GV2112", e.Message, d.Syntax.Steps.LastOrDefault()?.Span ?? d.Syntax.Name.Span));
                }
            }
            throw;
        }

        // Omit unrelated private declarations. A private lemma needed to
        // replay an exported derivation accompanies it with no rewrite.
        var needed = names.Values.Where(d => d.Public).Select(d => d.Qualified).ToHashSet(StringComparer.Ordinal);
        foreach (var theorem in all.Theorems.Reverse())
            if (needed.Contains(theorem.Name))
                foreach (var step in theorem.Steps)
                    if (step.Lemma != null) needed.Add(step.Lemma);
        Model = new([.. all.Theorems.Where(t => needed.Contains(t.Name))]);
    }

    internal bool Declares(string owner, string name) => names.ContainsKey(owner + "." + name);

    private Declaration Resolve(Declaration owner, SyntaxToken token)
    {
        if (names.TryGetValue(owner.File.Name + "." + token.Text, out var local)) return local;
        Declaration? result = null;
        foreach (var other in imports[owner.File.Name])
            if (names.TryGetValue(other + "." + token.Text, out var target) && target.Visible(sealedNamespaces))
            {
                if (result != null)
                    throw owner.File.Error(new("GV2113", $"Ambiguous imported theorem '{token.Text}'.", token.Span));
                result = target;
            }
        return result ?? throw owner.File.Error(new("GV2113", $"Unknown or inaccessible theorem '{token.Text}'.", token.Span));
    }

    public SyntaxTree? SourceTree(string path) =>
        editable.GetValueOrDefault(path) is { } file ? SyntaxTree.ForPackage(file) : null;

    public IEnumerable<(SourceText Source, SyntaxNode Declaration)> VisibleFrom(string path)
    {
        if (editable.GetValueOrDefault(path) is not { } file) yield break;
        foreach (var library in file.Templates.Libraries)
            foreach (var function in library.Root.Functions)
                if (library.Public.Contains(function.Name.Text)) yield return (library.Source, function);
        foreach (var d in ordered)
            if (d.File.Source.Path != path && (file.Name == d.File.Name ||
                d.Visible(sealedNamespaces) && imports[file.Name].Contains(d.File.Name) &&
                !Declares(file.Name, d.Syntax.Name.Text)))
                yield return (d.File.Source, d.Syntax);
    }

    private readonly Dictionary<FunctionSyntax, string?> interpretations = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<GiveUnit> checkedLibraries = new(ReferenceEqualityComparer.Instance);

    // Resolve a real template using the same scope as an ordinary call.
    // A template library is closed over its own declarations. It cannot
    // contain initializers, host hooks or aliases from an importing client.
    private string Predicate(Declaration context, InvocationSyntax call)
    {
        var file = context.File;
        string name = call.Name.Text;
        var local = file.Root.Functions.FirstOrDefault(f => f.Name.Text == name);
        var library = local != null ? file : file.Templates.Libraries
            .FirstOrDefault(l => l.Name == file.Templates.OwnerOf(name));
        var definition = local ?? library?.Root.Functions.FirstOrDefault(f => f.Name.Text == name);
        if (library == null || definition?.TypeParameter == null)
            throw file.Error(new("GV2113", $"Unknown or inaccessible predicate '{name}'.", call.Name.Span));
        if (!library.TemplateLibrary || call.TypeArgument?.Text != "int")
            throw file.Error(new("GV2115", "Proof unknown. Use a resolved unary predicate from a template library with int elements.", call.Span));
        if (checkedLibraries.Add(library))
            DataCompiler.CheckTemplateLibrary(library.WithoutTheorems(), new(new()));
        if (!interpretations.TryGetValue(definition, out string? kind))
        {
            // The open checker above has required Count to denote the
            // intrinsic array operation, with no competing declaration.
            kind = GivePredicateProof.Classify(definition, c => c.Name.Text == "Count" &&
                !library.Root.Functions.Any(f => f.Name.Text == c.Name.Text) &&
                !library.Root.Types.Any(t => t.Name.Text == c.Name.Text));
            interpretations.Add(definition, kind);
        }
        return kind ?? throw file.Error(new("GV2115",
            $"Proof unknown. The implementation of '{name}' does not establish a supported predicate.", call.Name.Span));
    }

    private sealed class Binder(Declaration declaration, Func<InvocationSyntax, string> resolvePredicate,
        Func<SyntaxToken, ProofTheorem> lemma)
    {
        private readonly Dictionary<string, string> environment = new(StringComparer.Ordinal);
        private InvalidDataException Error(TextSpan span, string message) =>
            declaration.File.Error(new("GV2111", message, span));

        internal ProofTheorem Build()
        {
            var t = declaration.Syntax;
            var parameters = ImmutableArray.CreateBuilder<ProofParameter>();
            for (int i = 0; i < t.Parameters.Length; i++)
            {
                string type = t.ParameterTypes[i].Text;
                if (type is not ("int" or "int[]" or "bool"))
                    throw Error(t.ParameterTypes[i].Span, "Expected an int, int[] or bool theorem parameter.");
                var p = t.Parameters[i];
                if (!environment.TryAdd(p.Text, type))
                    throw Error(p.Span, $"Repeated theorem parameter '{p.Text}'.");
                parameters.Add(new(p.Text, type));
            }
            if (t.Rewrite != null && t.Rewrite.Text != "forward")
                throw Error(t.Rewrite.Span, "Expected rewrite forward.");
            return new(declaration.Qualified, parameters.ToImmutable(),
                [.. t.Premises.Select(p => Term(p, 1))], Term(t.Conclusion, 1),
                [.. t.Steps.Select(Step)], t.Rewrite != null && declaration.Public ? "forward" : "none");
        }

        private static SyntaxNode Unwrap(SyntaxNode node) => node switch
        {
            ComputedArgumentSyntax a => a.Expression,
            ReferenceExpressionSyntax e => e.Reference,
            _ => node
        };

        private static int? Integer(SyntaxNode node) =>
            Unwrap(node) is IntegerSyntax n &&
            int.TryParse((n.Minus == null ? "" : "-") + n.Number.Text,
                NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int value) ? value : null;

        private ProofTerm Term(SyntaxNode node, int depth)
        {
            if (depth > 16) throw Error(node.Span, "Expected a theorem expression up to depth 16.");
            ProofTerm Child(SyntaxNode n) => Term(n, depth + 1);
            switch (Unwrap(node))
            {
                case ComputedArgumentSyntax or ReferenceExpressionSyntax:
                    return Child(Unwrap(node));
                case ReferenceSyntax { Port: null } v:
                    if (environment.TryGetValue(v.Name.Text, out var type)) return new("Var", type, [], v.Name.Text);
                    throw Error(v.Span, $"Unknown theorem variable '{v.Name.Text}'.");
                case IntegerSyntax when Integer(node) is int value:
                    return new("Const", "int", [], Number: value);
                case ParenthesizedExpressionSyntax group:
                    return Child(group.Expression);
                case BinaryExpressionSyntax b:
                    string op = b.Operator.Text switch
                    {
                        "==" => "Eq", "+" => "Add", "-" => "Sub", "*" => "Mul",
                        _ => throw Error(b.Operator.Span, "Expected checked theorem arithmetic or equality.")
                    };
                    return new(op, op == "Eq" ? "bool" : "int", [Child(b.Left), Child(b.Right)]);
                case IndexExpressionSyntax { Range: null, Replacement: null, Start: { FromEnd: null } index } get:
                    return new("ColumnGet.int", "int", [Child(get.Receiver), Child(index.Distance)]);
                case InvocationSyntax { IsMember: false, IsCall: false, FromEnd: false,
                    TypeArgument: not null, Arguments: [var input, var second] } call:
                    if (environment.ContainsKey(call.Name.Text))
                        throw Error(call.Name.Span, "A theorem variable cannot be invoked as a predicate.");
                    string operation = resolvePredicate(call);
                    var column = Child(input);
                    if (operation == "InBounds") return new(operation, "bool", [column, Child(second)]);
                    if (operation != "ForAll" || Unwrap(second) is not LambdaSyntax
                        { Parameters: [var binder], ParameterTypes: [{ Text: "int" }], Expression: { } predicate })
                        throw Error(second.Span, "Expected an inline (int index) => bool expression.");
                    string name = binder.Text;
                    if (!environment.TryAdd(name, "int")) throw Error(binder.Span, "A row binder must have a fresh name.");
                    var condition = Child(predicate);
                    environment.Remove(name);
                    return new(operation, "bool", [column, condition], name);
                default: throw Error(node.Span, "Expected a typed theorem expression.");
            }
        }

        private ProofStep Step(ExpressionSyntax expression)
        {
            if (expression is not InvocationSyntax { IsMember: false, TypeArgument: null } call)
                throw Error(expression.Span, "Expected a proof step.");
            var args = call.Arguments;
            string kind = call.Name.Text;
            int Cite(ArgumentSyntax arg) => Integer(arg) is int i && i >= 0 ? i :
                throw Error(arg.Span, "Expected a nonnegative proof reference.");
            if (kind == "Instantiate" && args is [var all, var index, var bound])
                return new(kind, [Cite(all), Cite(bound)], [Term(index, 1)]);
            if (kind == "Use" && args is [ReferenceSyntax { Port: null } name, ..])
            {
                var earlier = lemma(name.Name);
                int count = earlier.Parameters.Length;
                if (args.Length != 1 + count + earlier.Premises.Length)
                    throw Error(call.Span, "Expected one argument per lemma parameter followed by premise references.");
                return new(kind, [.. args.Skip(1 + count).Select(Cite)],
                    [.. args.Skip(1).Take(count).Select(a => Term(a, 1))], earlier.Name);
            }
            if (kind == "Congruence" && args.Length >= 2)
                return new(kind, [.. args.Skip(2).Select(Cite)], [Term(args[0], 1), Term(args[1], 1)]);
            if (kind is "Symmetry" or "Transitive")
                return new(kind, [.. args.Select(Cite)], []);
            return new(kind, [], [.. args.Select(a => Term(a, 1))]);
        }
    }
}
