// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private static bool IsCollectionStage(string name, bool version2) =>
        name is "Map" or "Filter" or "CheckedMap" or "CheckedFilter" ||
        version2 && name is "WrappingMap" or "WrappingFilter";

    private static bool CollectionOperation(string name, bool segments, bool version2) =>
        IsCollectionStage(name, version2) || name == "Take" || (version2 && name == "Widen") ||
        (segments
            ? name is "Segments" or "CountWhere" or "SumBytes" or "Indexed" ||
                version2 && name is "Packets" or "Slice" or "WrappingCountWhere" or "Lengths"
            : name is "Decode" or "Sum" or "Histogram" or "Numbers" or "Http");

    // Bind nested collection operands into the same linear chain as named lets.
    // Scratch names contain '$', which cannot occur in a Give identifier. Keep
    // the source tree immutable and retain original spans for diagnostics.
    private static ImmutableArray<Diagnostic> NormalizeCollections(ref CompilationUnitSyntax root, bool segments)
    {
        var mains = root.Functions.Where(f => f.Name.Text == "main").ToArray();
        if (mains is not [var main] || main.Parameters.Length != 1 ||
            (main.ReturnExpression == null && main.ScalarReturn == null))
            return [];
        var helpers = root.Functions.Remove(main);
        var scalarRoot = root with { Functions = helpers };
        var locals = new HashSet<string>(StringComparer.Ordinal) { main.Parameters[0].Text };
        var constants = new List<StatementSyntax>();
        var body = new List<StatementSyntax>();
        var diagnostics = new List<Diagnostic>();
        string code = segments ? "GV1101" : "GV1001";
        var collections = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [main.Parameters[0].Text] = main.Parameters[0].Text
        };

        bool Collection(string name) => CollectionOperation(name, segments, version2: true);

        var reserved = root.Functions.Select(f => f.Name.Text).ToHashSet(StringComparer.Ordinal);
        bool Conflict(string name) => Collection(name) || reserved.Contains(name) ||
            name is "int" or "ReadText" || DataCatalog.Find(name) != null;
        if (Conflict(main.Parameters[0].Text))
            return [new(code, "Input shadows an operation or helper.", main.Parameters[0].Span)];

        static ExpressionSyntax Unwrap(ExpressionSyntax e)
        {
            while (e is ParenthesizedExpressionSyntax group) e = group.Expression;
            return e;
        }

        IntegerSyntax Bound(ExpressionSyntax expr)
        {
            int value = 0;
            // Bind with the normal type, recursion, expansion and guard rules.
            // The collection input is deliberately absent from this scope.
            var closed = new FunctionSyntax(main.Name, [], [.. constants], [], expr.Span)
            {
                ParameterTypes = [], ReturnType = main.Name with { Text = "int" }, ReturnExpression = expr
            };
            var analysis = new Analysis(library: true, []).RunLibrary(
                scalarRoot with { Functions = helpers.Add(closed) }, ["main"]);
            if (!analysis.Diagnostics.IsEmpty) diagnostics.AddRange(analysis.Diagnostics);
            else
            {
                try
                {
                    var graph = analysis.Functions.Single().Graph;
                    if (graph.Nodes.Any(n => n.Kind != TextKind.Int))
                        throw new InvalidDataException("Only integer helpers may determine a size.");
                    value = ConstantInteger(graph);
                }
                catch (Exception e) when (e is ArithmeticException or InvalidDataException or ArgumentOutOfRangeException)
                {
                    diagnostics.Add(new(code, "Expected a closed checked integer. " + e.Message, expr.Span));
                }
            }
            var number = new SyntaxToken(TokenKind.Number, Math.Abs((long)value).ToString(CultureInfo.InvariantCulture), expr.Span, []);
            return new(value < 0 ? new(TokenKind.Minus, "-", expr.Span, []) : null, number, expr.Span);
        }

        async Traversal<InvocationSyntax> Normalize(InvocationSyntax call)
        {
            var args = call.Arguments.ToBuilder();
            for (int i = 0; i < args.Count && diagnostics.Count == 0; i++)
            {
                var arg = args[i];
                var expr = arg is ComputedArgumentSyntax c ? Unwrap(c.Expression)
                    : new ReferenceExpressionSyntax((ReferenceSyntax)arg, arg.Span);
                if (i == 0 && expr is InvocationSyntax nested && Collection(nested.Name.Text))
                {
                    var value = await Normalize(nested);
                    var name = nested.Name with { Text = "$input" + body.Count };
                    body.Add(new LetSyntax(name, value, nested.Span));
                    args[i] = new ReferenceSyntax(name, null, nested.Span);
                }
                else if (i > 0 && call.Name.Text is "Take" or "Histogram" or "Segments" or "Packets" or "Slice")
                    args[i] = new ComputedArgumentSyntax(arg.Name, Bound(expr));
                else if (expr is ReferenceExpressionSyntax r)
                {
                    var reference = r.Reference;
                    if (i == 0 && collections.TryGetValue(reference.Name.Text, out var original))
                        reference = reference with { Name = reference.Name with { Text = original } };
                    args[i] = reference;
                }
            }
            return call with { Arguments = args.ToImmutable() };
        }

        foreach (var statement in main.Body)
        {
            if (statement is not LetSyntax let || Conflict(let.Name.Text) || !locals.Add(let.Name.Text))
                return [new(code, "Expected a fresh binding distinct from collection operations and helpers.", statement.Span)];
            var expr = Unwrap(let.Expression);
            if (expr is InvocationSyntax call && Collection(call.Name.Text))
            {
                body.Add(let with { Expression = Normalize(call).Run() });
                collections.Add(let.Name.Text, let.Name.Text);
            }
            else if (expr is ReferenceExpressionSyntax { Reference: { Port: null } alias } &&
                collections.TryGetValue(alias.Name.Text, out var original))
                collections.Add(let.Name.Text, original);
            else
            {
                // Keep each scalar as a binding. In particular, extracting a
                // dormant argument must not turn its failure into a forced one.
                constants.Add(let);
            }
            if (diagnostics.Count != 0) return [.. diagnostics];
        }
        if (constants.Count > 0)
        {
            var zero = new SyntaxToken(TokenKind.Number, "0", main.Span, []);
            Bound(new IntegerSyntax(null, zero, main.Span));
            if (diagnostics.Count != 0) return [.. diagnostics];
        }
        var result = main.ReturnExpression != null ? Unwrap(main.ReturnExpression)
            : new ReferenceExpressionSyntax(main.ScalarReturn!, main.ScalarReturn!.Span);
        if (result is InvocationSyntax terminal) result = Normalize(terminal).Run();
        else if (result is ReferenceExpressionSyntax { Reference: { Port: null } returned } &&
            collections.TryGetValue(returned.Name.Text, out var target) &&
            body.LastOrDefault() is LetSyntax final && final.Name.Text == target)
        {
            result = final.Expression;
            body.RemoveAt(body.Count - 1);
        }
        if (diagnostics.Count != 0) return [.. diagnostics];
        root = root with { Functions = helpers.Add(main with { Body = [.. body], ReturnExpression = result, ScalarReturn = null }) };
        return [];
    }

    // Evaluate only closed integer bounds. A dead arm may contain an arithmetic
    // trap, and a successful serial predecessor may be needed without its value.
    private static int ConstantInteger(DataGraph graph)
    {
        if (graph.Nodes[graph.Result - 1].Kind != TextKind.Int)
            throw new InvalidDataException("Only integer helpers may determine a size.");
        return checked((int)EvaluateConstant(graph, allowText: false).Number);
    }
}
