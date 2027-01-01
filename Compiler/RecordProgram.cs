// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using Monad.Computation;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    // The records profile uses ordinary parsed declarations. Only main has
    // collection semantics. Keep all helper spans in the original source.
    public static GiveAnalysis AnalyzeRecords(SyntaxTree tree, bool version2 = false)
    {
        var errors = CheckSource(tree);
        if (!errors.IsEmpty) return new(null, errors);
        var root = tree.Root;
        if (root.GiveContractDiagnostic() is { } issue) return new(null, [issue]);
        if (version2)
        {
            var issues = NormalizeCollections(ref root, segments: false);
            if (!issues.IsEmpty) return new(null, issues);
        }
        var mains = root.Functions.Where(f => f.Name.Text == "main").ToArray();
        if (mains.Length != 1) return Error(root, "Expected one main function.");
        var main = mains[0];
        if (main.SerialKeyword != null || main.ParameterTypes is not [{ Text: "lines" }] ||
            main.ReturnType?.Text is not ("counts" or "long") || main.ReturnExpression is not InvocationSyntax terminal)
            return Error(main, "Expected counts or long main(lines input) with a final Histogram or Sum call.");

        bool Reserved(string name) => CollectionOperation(name, segments: false, version2);
        var names = new HashSet<string>(StringComparer.Ordinal) { main.Parameters[0].Text };
        if (Reserved(main.Parameters[0].Text))
            return Error(main, "The input name shadows a record operation or decoder namespace.");
        string current = main.Parameters[0].Text;
        bool widened = false;
        string? decode = null, width = null;
        int? take = null;
        var steps = new List<(string Kind, string Name, bool Checked)>();
        int bins = 1;
        var helpers = root.Functions.Remove(main);
        if (helpers.Any(f => Reserved(f.Name.Text)))
            return Error(root, "Record operation names cannot be redefined in a records project.");

        foreach (var statement in main.Body)
        {
            if (statement is not LetSyntax let || Reserved(let.Name.Text) || !names.Add(let.Name.Text))
                return Error(statement, "Expected a fresh collection binding or histogram width.");
            if (let.Expression is IntegerSyntax { Minus: null } number && width == null &&
                int.TryParse(number.Number.Text, NumberStyles.None, CultureInfo.InvariantCulture, out bins) &&
                bins is >= 1 and <= 65536)
            {
                width = let.Name.Text;
                continue;
            }
            if (version2 && main.ReturnType.Text == "long" && decode != null && !widened &&
                let.Expression is InvocationSyntax { Name.Text: "Widen", Arguments: [ReferenceSyntax { Port: null } scalar] }
                && scalar.Name.Text == current)
            {
                widened = true;
                current = let.Name.Text;
                continue;
            }
            if (let.Expression is not InvocationSyntax call || take != null || widened ||
                call.Arguments is not [ReferenceSyntax source, var argument] ||
                source.Name.Text != current || source.Port != null)
                return Error(let, $"Expected a stage consuming '{current}' or a width between 1 and 65536.");
            switch (call.Name.Text, argument)
            {
                case ("Decode", ReferenceSyntax decoder) when decode == null:
                    decode = decoder.Name.Text + "." + decoder.Port?.Text;
                    if (decode is not ("Http.Status" or "Numbers.Int32"))
                        return Error(decoder, "Expected Http.Status or Numbers.Int32.");
                    break;
                case (var name, ReferenceSyntax { Port: null } operation)
                    when decode != null && IsCollectionStage(name, version2):
                    if (steps.Count == PipelinePlan.MaxStages)
                        return Error(call, "A pipeline permits up to 32 maps and filters.");
                    if (!helpers.Any(f => f.Name.Text == operation.Name.Text))
                        return Error(operation, $"Unknown record helper '{operation.Name.Text}'.");
                    steps.Add(Stage(call.Name.Text, operation.Name.Text, version2));
                    break;
                case ("Take", ComputedArgumentSyntax { Expression: IntegerSyntax { Minus: null } count })
                    when decode != null && int.TryParse(count.Number.Text, NumberStyles.None,
                        CultureInfo.InvariantCulture, out int limit):
                    take = limit;
                    break;
                default:
                    return Error(call, "Expected Decode, maps and filters, then optional Take(items, count).");
            }
            current = let.Name.Text;
        }

        if (decode == null || (!version2 && !steps.Any(s => s.Kind == "map")))
            return Error(main, "A record pipeline needs Decode and Map.");
        bool sum = main.ReturnType.Text == "long";
        if (terminal.Arguments is not [ReferenceSyntax { Port: null } input, ..] || input.Name.Text != current)
            return Error(terminal, $"The reduction must consume '{current}'.");
        if (sum)
        {
            if (terminal.Name.Text != "Sum" || width != null || terminal.Arguments.Length != 1)
                return Error(terminal, "Use long with Sum(items).");
        }
        else
        {
            if (terminal.Name.Text != "Histogram" || terminal.Arguments.Length != 2)
                return Error(terminal, "Use counts with Histogram(items, width).");
            switch (terminal.Arguments[1])
            {
                case ReferenceSyntax { Port: null } named when named.Name.Text == width:
                    break;
                case ComputedArgumentSyntax { Expression: IntegerSyntax { Minus: null } literal }
                    when width == null && int.TryParse(literal.Number.Text, NumberStyles.None,
                        CultureInfo.InvariantCulture, out bins) && bins is >= 1 and <= 65536:
                    break;
                default:
                    return Error(terminal.Arguments[1], "Expected a constant histogram width between 1 and 65536.");
            }
        }

        ImmutableArray<string> exports = [.. steps.Select(s => s.Name).Distinct(StringComparer.Ordinal)];
        var diagnostics = BindStages(root, main, names, exports, out var stages);
        if (!diagnostics.IsEmpty) return new(null, diagnostics);
        var range = new RangePlan("Lines.NextBlock", "Lines.NextLine", 1);
        string reduction = sum ? "sum" : "histogram";
        // Sum and Indexed already sign-extend each accepted value. Widen
        // makes this conversion explicit, before the final reduction.
        if (version2 && !steps.Any(s => s.Kind == "map"))
        {
            if (steps.Count == PipelinePlan.MaxStages)
                return Error(main, "A filter-only pipeline has room for 31 filters and an identity map.");
            stages.Add("$identity", MapPlan.Create(Plan.Create(
                [new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0)], 1)));
            steps.Add(("map", "$identity", true));
        }
        if (!version2 && take == null && !steps.Any(s => s.Checked) && steps is [{ Kind: "map" }] or [{ Kind: "filter" }, { Kind: "map" }])
            return new(new PipelinePlan(range, decode, steps.Count == 2 ? stages[steps[0].Name] : null,
                stages[steps[^1].Name], reduction, bins), []);
        ImmutableArray<PipelineStage> pipeline = [.. steps.Select(s => new PipelineStage(s.Kind, stages[s.Name], s.Checked))];
        return new(version2
            ? PipelinePlan.Explicit(range, decode, pipeline, take, reduction, bins)
            : new PipelinePlan(range, decode, pipeline, take, reduction, bins), []);

        static GiveAnalysis Error(SyntaxNode node, string message) =>
            new(null, [new("GV1001", message, node.Span)]);
    }

    private static (string Kind, string Name, bool Checked) Stage(string operation, string name, bool version2) =>
        (operation is "Map" or "CheckedMap" or "WrappingMap" ? "map" : "filter", name,
            operation is "CheckedMap" or "CheckedFilter" || version2 && operation is "Map" or "Filter");

    private static ImmutableArray<Diagnostic> BindStages(CompilationUnitSyntax root, FunctionSyntax main,
        HashSet<string> names, ImmutableArray<string> exports, out Dictionary<string, MapPlan> stages)
    {
        stages = new(StringComparer.Ordinal);
        var helpers = root.Functions.Remove(main);
        if (exports.Any(names.Contains)) return [new("GV1001", "A local binding shadows a stage function.", main.Span)];
        var analysis = new Analysis(library: true, []).RunLibrary(root with { Functions = helpers }, exports, allowEmpty: true);
        if (!analysis.Diagnostics.IsEmpty) return analysis.Diagnostics;

        foreach (var function in analysis.Functions)
        {
            if (function.ParameterKinds is not [TextKind.Int] || function.ReturnKind != TextKind.Int)
                return [new("GV1001", "Expected int stage(int item).", helpers.Single(f => f.Name.Text == function.Name).Span)];
            try { stages.Add(function.Name, MapPlan.Create(LibraryPlanning.Create(function))); }
            catch (InvalidDataException error)
            {
                return [new("GV1001", error.Message, helpers.Single(f => f.Name.Text == function.Name).Span)];
            }
        }
        return [];
    }
}
