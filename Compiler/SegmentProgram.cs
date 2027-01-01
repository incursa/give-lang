// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using Monad.Computation;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    // The collection is linear. Only the reduction consumes borrowed slices.
    // Scalar helpers bind through the same library path as the records profile.
    public static GiveAnalysis AnalyzeSegments(SyntaxTree tree, bool version2 = false)
    {
        static GiveAnalysis Error(SyntaxNode node, string message) =>
            new(null, [new("GV1101", message, node.Span)]);
        bool Reserved(string name) => CollectionOperation(name, segments: true, version2);
        static bool Literal(InvocationSyntax call, out int value)
        {
            value = 0;
            return call.Arguments is [_, ComputedArgumentSyntax { Expression: IntegerSyntax { Minus: null } n }]
                && int.TryParse(n.Number.Text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
        }

        var errors = CheckSource(tree);
        if (!errors.IsEmpty) return new(null, errors);
        var root = tree.Root;
        if (root.GiveContractDiagnostic() is { } issue) return new(null, [issue]);
        if (version2)
        {
            var issues = NormalizeCollections(ref root, segments: true);
            if (!issues.IsEmpty) return new(null, issues);
        }
        var mains = root.Functions.Where(f => f.Name.Text == "main").ToArray();
        if (mains.Length != 1) return Error(root, "Expected one main function.");
        var main = mains[0];
        if (main.SerialKeyword != null || main.ParameterTypes is not [{ Text: "bytes" }] ||
            main.ReturnType?.Text != "indexed" || main.ReturnExpression is not InvocationSyntax terminal ||
            terminal.Name.Text != "Indexed")
            return Error(main, "Expected indexed main(bytes input) with a final Indexed call.");
        if (root.Functions.FirstOrDefault(f => Reserved(f.Name.Text)) is { } conflict)
            return Error(conflict, "Segment operations cannot be redefined.");
        string current = main.Parameters[0].Text;
        if (Reserved(current)) return Error(main, "The input name shadows a segment operation.");
        var names = new HashSet<string>(StringComparer.Ordinal) { current };
        var steps = new List<(string Kind, string Name, bool Checked)>();
        var exports = new List<string>();
        string framing = SegmentPlan.Contract, reduction = "sumBytes";
        bool checkedPredicate = false, widened = false;
        SegmentSlice? slice = null;
        int width = 0;
        bool reduced = false;
        int? take = null;
        string? predicate = null;
        foreach (var statement in main.Body)
        {
            if (statement is not LetSyntax let || Reserved(let.Name.Text) || !names.Add(let.Name.Text) ||
                let.Expression is not InvocationSyntax call || widened ||
                (take != null && !(version2 && call.Name.Text == "Widen")) ||
                call.Arguments is not [ReferenceSyntax { Port: null } input, ..] || input.Name.Text != current)
                return Error(statement, $"Expected a fresh binding consuming '{current}', before Take.");
            current = let.Name.Text;
            if (width == 0)
            {
                if (version2 && call.Name.Text == "Packets") framing = SegmentPlan.PacketContract;
                else if (call.Name.Text != "Segments") return Error(call, "Expected a segment source.");
                if (!Literal(call, out width) || width is < 1 or > 1048576)
                    return Error(call, "Expected a segment size from 1 to 1048576.");
                continue;
            }
            if (version2 && !reduced && slice == null && call.Name.Text == "Slice" &&
                call.Arguments is [_, ComputedArgumentSyntax { Expression: IntegerSyntax { Minus: null } start },
                    ComputedArgumentSyntax { Expression: IntegerSyntax { Minus: null } count }])
            {
                int offset = int.Parse(start.Number.Text, CultureInfo.InvariantCulture);
                int length = int.Parse(count.Number.Text, CultureInfo.InvariantCulture);
                if ((long)offset + length > width) return Error(call, "Slice exceeds the maximum segment size.");
                slice = new(offset, length);
                continue;
            }
            if (!reduced && (call.Name.Text == "SumBytes" || version2 && call.Name.Text == "Lengths")
                && call.Arguments.Length == 1)
            {
                reduction = call.Name.Text == "Lengths" ? "lengths" : "sumBytes";
                reduced = true;
                continue;
            }
            if (version2 && reduced && call.Name.Text == "Widen" && call.Arguments.Length == 1)
            {
                widened = true;
                continue;
            }
            if (reduced && call.Name.Text == "Take" && Literal(call, out int limit))
            {
                take = limit;
                continue;
            }
            if (call.Arguments is not [_, ReferenceSyntax { Port: null } helper] ||
                (reduced ? !IsCollectionStage(call.Name.Text, version2)
                    : call.Name.Text != "CountWhere" && !(version2 && call.Name.Text == "WrappingCountWhere")))
                return Error(call, reduced ? "Expected a map, filter or Take." : "Expected CountWhere or SumBytes.");
            string function = helper.Name.Text;
            if (function == "main" || !root.Functions.Any(f => f.Name.Text == function))
                return Error(helper, $"Unknown segment helper '{function}'.");
            if (!reduced)
            {
                reduction = "countWhere";
                checkedPredicate = version2 && call.Name.Text == "CountWhere";
                predicate = function;
                reduced = true;
            }
            else
            {
                if (steps.Count == PipelinePlan.MaxStages)
                    return Error(call, "A segment pipeline permits up to 32 post-reduction stages.");
                steps.Add(Stage(call.Name.Text, function, version2));
            }
            exports.Add(function);
        }
        if (!reduced || terminal.Arguments is not [ReferenceSyntax { Port: null } result] ||
            result.Name.Text != current)
            return Error(terminal, "Indexed must consume the final reduced collection.");
        var diagnostics = BindStages(root, main, names, [.. exports.Distinct(StringComparer.Ordinal)], out var rules);
        if (!diagnostics.IsEmpty) return new(null, diagnostics);
        var match = predicate == null ? null : rules[predicate];
        var stages = steps.Select(s => new PipelineStage(s.Kind, rules[s.Name], s.Checked)).ToImmutableArray();
        return new(null, [], version2
            ? new SegmentPlan(framing, width, slice, reduction, match, checkedPredicate, stages, take)
            : new SegmentPlan(width, match, stages, take));
    }
}
