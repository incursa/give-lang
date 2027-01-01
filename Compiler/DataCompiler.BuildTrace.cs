// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Monad.Computation;
using Monad.MapExecution;

namespace Monad.Compiler;

public sealed record BuildEvent(string Function, int Iteration, int Slot, string Operation,
    string Phase, string Value, int Line, int Column, string Initializer, string Evaluator,
    string Origin, string? Operands);

public sealed record BuildIssue(string Code, int Line, int Column);
public sealed record GiveBuildTrace(ImmutableArray<BuildEvent> Events, bool Truncated,
    BuildIssue? Diagnostic, string SourceSha256)
{
    public string Stage => "compiler";
    public bool Success => Diagnostic == null;
}

public static partial class DataCompiler
{
    /// <summary>One fresh single-file binding. Never publishes an executable or runs main.
    /// A diagnostic is independent of truncation of the evaluation prefix.</summary>
    public static GiveBuildTrace TraceBuild(SyntaxTree tree, int limit = 4096, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(tree);
        if (limit is < 1 or > 4096) throw new ArgumentOutOfRangeException(nameof(limit));
        var recorder = new BuildRecorder(tree, limit);
        var build = new ConstantBuild(new(), cancellation) { Recorder = recorder };
        var binding = BindGiveCore(tree, GiveTextMode.Inline, false, build);
        return recorder.Finish(binding.Diagnostics.FirstOrDefault());
    }

    internal sealed class BuildRecorder(SyntaxTree? tree, int limit)
    {
        internal BuildDocuments? Documents { get; init; }
        private int initializerDocument = -1;
        private readonly List<BuildEvent> events = [];
        private string name = "";
        private string evaluator = "";
        private TextSpan initializer;
        internal int Remaining => limit - (Documents?.Events.Count ?? events.Count);
        internal bool Truncated { get; set; }

        internal void Begin(FunctionSyntax syntax, bool retained)
        {
            name = syntax.Name.Text;
            initializer = syntax.ReturnExpression!.Span;
            initializerDocument = Documents?.Current ?? -1;
            evaluator = retained ? "BuildConstant" : "FoldConstant";
        }

        internal void Frozen(string preview) =>
            Record(initializer, 0, "Freeze", preview, false, "frozen result");

        internal void Record(TextSpan? location, int slot, string operation, string value,
            bool fault, string origin, string? operands = null, int iteration = -1, int? document = null)
        {
            if (Remaining == 0) { Truncated = true; return; }
            var site = Documents?.Location(document ?? initializerDocument, location);
            var anchor = Documents?.Location(initializerDocument, initializer);
            var span = location ?? initializer;
            var owner = Documents == null ? tree!.Root.Functions.FirstOrDefault(f =>
                    f.Span.Start <= span.Start && span.End <= f.Span.End)
                : site is { } actual ? Documents.Owner(actual) : null;
            if (owner?.ConstantKeyword != null && (owner.Name.Text != name || site?.Document != anchor?.Document))
                origin = "previously frozen";
            if (location == null || Documents != null && site == null) origin = "initializer anchor";
            var (line, column) = Documents == null ? tree!.SourceText.GetLinePosition(span.Start)
                : (site ?? anchor) is { } p ? Documents.Sources[p.Document].GetLinePosition(p.Span.Start) : (-1, -1);
            var item = new BuildEvent(owner?.Name.Text ?? name, iteration, slot, operation, fault ? "fault" : "value",
                value, line + 1, column + 1, name, evaluator, origin, operands);
            if (Documents == null) events.Add(item);
            else Documents.Events.Add(new(item, site, anchor));
        }

        internal void RecordEvaluation(CheckedEntryTrace trace, ImmutableArray<NamedPlan> definitions, ApplicationSites local)
        {
            var plans = definitions.ToDictionary(body => body.Name, body => body.Plan, StringComparer.Ordinal);
            foreach (var item in trace.Events)
            {
                // The emitted slot may have moved into a continuation. Use
                // the same exact-plan map as runtime replay, including blanks
                // for compiler-generated arguments, records and calls.
                GiveLinkSite? site = null;
                if (plans.TryGetValue(item.Method, out var plan))
                {
                    if (Documents != null) site = Documents.Step(plan, item.Slot, local);
                    else
                    {
                        var spans = local.For(plan);
                        if (item.Slot > 0 && item.Slot <= spans.Count && spans[item.Slot - 1] is { Length: > 0 } span)
                            site = new(0, span);
                    }
                }
                Record(site?.Span, item.Slot, item.Operation, item.Value, item.Fault,
                    "evaluation", item.Operands, item.Iteration, site?.Document);
            }
            Truncated |= trace.Truncated;
        }

        internal GiveLinkedBuild FinishPackage(GiveSourceError? failure)
        {
            var docs = Documents!;
            BuildIssue? issue = null;
            GiveLinkSite? site = null;
            if (failure != null)
            {
                int doc = docs.Sources.IndexOf(failure.File);
                var diagnostic = failure.Issue;
                site = docs.Location(doc, diagnostic.Span);
                var (line, column) = failure.File.GetLinePosition(diagnostic.Span.Start);
                issue = new(diagnostic.Code, line + 1, column + 1);
                if (docs.Events.Count != 0 && doc == initializerDocument && diagnostic.Span == initializer)
                    Record(initializer, 0, "Diagnostic", diagnostic.Code, true, "diagnostic");
            }
            return new(docs.Sources, [.. docs.Events], Truncated, issue, site);
        }

        internal GiveBuildTrace Finish(Diagnostic? failure)
        {
            BuildIssue? issue = null;
            if (failure != null)
            {
                var (line, column) = tree!.SourceText.GetLinePosition(failure.Span.Start);
                issue = new(failure.Code, line + 1, column + 1);
                // Only attach a diagnostic to its own initializer. Other
                // binding errors still appear in the recording header.
                if (events.Count != 0 && failure.Span == initializer)
                    Record(failure.Span, 0, "Diagnostic", failure.Code, true, "diagnostic");
            }
            return new([.. events], Truncated, issue,
                Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(tree!.SourceText.Text))));
        }
    }

    private static string Preview(Constant value) =>
        value.Text is { } text ? $"{text.Length} UTF-16 units" :
        value.Bytes is { } bytes ? $"{bytes.Length} bytes" :
        value.Lines is { } lines ? $"{lines.Length} lines" :
        value.Product != null ? "structured value" : value.Number.ToString(CultureInfo.InvariantCulture);

    private static void RecordFold(BuildRecorder recorder, DataNode node, Constant?[] values,
        string value, bool fault, bool reused)
    {
        // Inspect only already available operands. Never demand another input.
        string? operands = null;
        if (node.Inputs is [var left, var right] && values[left] is { } x && values[right] is { } y &&
            node.Op is "Mul" or "Add" or "Sub" or "Div" or "Mod")
            operands = $"{Preview(x)}, {Preview(y)}";
        recorder.Record(node.Span, node.Id, node.Op, value, fault, reused ? "literal cache" : "evaluation", operands);
    }
}
