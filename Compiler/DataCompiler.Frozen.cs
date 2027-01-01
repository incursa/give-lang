// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Cryptography;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.MapExecution;
using static Monad.Compiler.TextKind;

namespace Monad.Compiler;

/// <summary>Only an independently approved reader pin authorizes the complete
/// combination. A detached scalar plan on its own has ordinary input semantics.</summary>
public sealed record GiveFrozenResult(GiveBinding Binding, FrozenIndex? Index, FrozenReader? Reader)
{
    public ImmutableArray<Diagnostic> Diagnostics => Binding.Diagnostics;
    public ScalarPlan? ReaderPlan => Reader?.Plan;
}

public static partial class DataCompiler
{
    public static bool IsFrozenSource(SyntaxTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        return tree.Root.Functions.Any(f => f.ConstantKeyword != null && f.ReturnType?.Text == "FrozenBytes")
            && !tree.Root.Types.Any(t => t.Name.Text == "FrozenBytes");
    }

    /// <summary>Check and execute a closed page producer in a single standalone
    /// source. The destination must be fresh and private. Discard on any failure.
    /// Use Stream.Null to obtain diagnostics without persisting the result.</summary>
    public static GiveFrozenResult FreezeGive(SyntaxTree tree, Stream destination, GiveConstantLimits? limits = null,
        FrozenTableLimits? tableLimits = null, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(destination);
        tableLimits ??= new();
        tableLimits.CheckCounts(0, 0);
        var build = new ConstantBuild(limits ?? new(), cancellation);
        if (!tree.Diagnostics.IsEmpty) return new(new(tree.Diagnostics), null, null);
        var encoding = CheckEncoding(tree.SourceText);
        if (!encoding.IsEmpty) return new(new(encoding), null, null);
        if (tree.Unit is not { } unit || !unit.Imports.IsEmpty || !unit.Hooks.IsEmpty || !unit.Public.Contains("main"))
            return Fail("Expected one namespaced application with public main and no imports or host declarations.");
        if (VerifyTheorems(ref unit) is { } failure) return new(new([failure]), null, null);
        if (unit.Root.Types.FirstOrDefault(t => t.TypeParameter != null) is { } template)
            return new(new([new("GV2085", "Use a concrete table row type for a frozen byte application.", template.Name.Span)]), null, null);
        if (unit.Root.Types.FirstOrDefault(t => t.Name.Text == "FrozenBytes") is { } existing)
            return new(new([new("GV2081", "The type FrozenBytes is already declared. Use the ordinary compiler for this type or rename it before freezing tables.", existing.Name.Span)]), null, null);
        if (!IsFrozenSource(tree))
            return Fail("Declare a private const FrozenBytes table using FreezePages(count, Page).");
        return new Analysis(true, [], true) { Build = build }.BuildFrozen(tree, unit, destination, tableLimits);

        GiveFrozenResult Fail(string message) =>
            new(new([new("GV2081", message, tree.Tokens[0].Span)]), null, null);
    }

    private sealed record TableSource(FunctionSyntax Declaration, string Count, SyntaxToken Page, int Index);
    private sealed partial class Analysis
    {
        private Dictionary<string, TableSource>? tables;

        // Give the closed count expression its own ordinary int definition.
        // Pick a fresh name absent even from references and local declarations,
        // so malformed user expressions cannot accidentally name this helper.
        private CompilationUnitSyntax ExtractTables(SyntaxTree tree, GiveUnit unit)
        {
            var root = GiveTypeNames.Canonical(unit.Root);
            var reserved = tree.Tokens.Select(t => t.Text).ToHashSet(StringComparer.Ordinal);
            int next = 0;
            tables = new(StringComparer.Ordinal);
            var declarations = ImmutableArray.CreateBuilder<FunctionSyntax>();
            foreach (var fn in root.Functions)
            {
                if (fn.ConstantKeyword == null || fn.ReturnType?.Text != "FrozenBytes")
                {
                    declarations.Add(fn);
                    continue;
                }
                if (unit.Exposes(fn.Name.Text) || fn.Name.Text == "main" ||
                    Ungroup(fn.ReturnExpression) is not InvocationSyntax { IsMember: false, IsCall: false, Name.Text: "FreezePages",
                        Arguments: [var expression, var producer] } ||
                    PageName(producer) is not { } page)
                {
                    Error("GV2081", fn.Span, "Expected private const FrozenBytes Name = FreezePages(count, Page) with a named page function.");
                    continue;
                }
                string count;
                do count = "FrozenPageCount" + next++; while (!reserved.Add(count));
                if (!tables.TryAdd(fn.Name.Text, new(fn, count, page, tables.Count)))
                {
                    Error("MS5103", fn.Name.Span, $"Duplicate table '{fn.Name.Text}'.");
                    continue;
                }
                var value = expression is ComputedArgumentSyntax computed ? computed.Expression :
                    new ReferenceExpressionSyntax((ReferenceSyntax)expression, expression.Span);
                declarations.Add(fn with { ReturnType = fn.ReturnType with { Text = "int" },
                    Name = fn.Name with { Text = count }, ReturnExpression = value });
                declarations.Add(fn with { ReturnType = fn.ReturnType with { Text = "bytes" } });
            }
            if (root.Functions.Any(f => f.Name.Text == "FreezePages"))
                Error("GV2081", root.Functions.First(f => f.Name.Text == "FreezePages").Name.Span,
                    "FreezePages is reserved inside a frozen-table application.");
            return root with { Functions = declarations.ToImmutable() };

            static ExpressionSyntax? Ungroup(ExpressionSyntax? value)
            {
                while (value is ParenthesizedExpressionSyntax group) value = group.Expression;
                return value;
            }

            static SyntaxToken? PageName(ArgumentSyntax item) => item switch
            {
                ReferenceSyntax { Port: null } name => name.Name,
                ComputedArgumentSyntax computed when Ungroup(computed.Expression) is
                    ReferenceExpressionSyntax { Reference.Port: null } name => name.Reference.Name,
                _ => null
            };
        }

        private bool IsTable(Definition fn) => tables != null && fn.Syntax.ConstantKeyword != null &&
            tables.ContainsKey(fn.Syntax.Name.Text);

        private bool BindTable(Definition fn)
        {
            if (!IsTable(fn)) return false;
            fn.Steps.Add(new("FrozenInput", Bytes, [], fn.Syntax.Name.Span, default, null, null, fn.Syntax.Name.Text));
            fn.Output = 0;
            return true;
        }

        // This check precedes compaction. A dormant or aliased dependency
        // may not turn a closed build into a recursive read of its output.
        private void CheckPageSources()
        {
            var roots = dependencyOrder.Where(f => f.Syntax.ConstantKeyword != null && !IsTable(f)).ToList();
            foreach (var table in tables!.Values)
            {
                if (!functions.TryGetValue(table.Page.Text, out var fn) ||
                    fn.Parameters is not [Int] || fn.Result != Bytes || fn.Syntax.ConstantKeyword != null || fn.Syntax.MutParameter != null)
                {
                    Error("GV2081", table.Page.Span, "Expected a page producer with signature bytes Page(int index).");
                    continue;
                }
                roots.Add(fn);
            }
            foreach (var dependency in Closure(roots, includeDeclarations:true))
            {
                if (IsTable(dependency))
                    Error("GV2081", dependency.Syntax.Name.Span, "A frozen table cannot be read while building a constant.");
                if (effectful.Contains(dependency))
                    Error("GV2015", dependency.Syntax.Name.Span, "A page producer cannot require a host binding.");
            }
        }

        public GiveFrozenResult BuildFrozen(SyntaxTree tree, GiveUnit unit, Stream destination, FrozenTableLimits limits)
        {
            var root = ExtractTables(tree, unit);
            GiveFrozenResult Invalid()
            {
                // Count declarations are an implementation detail. Keep the
                // original expression spans and use the author's table names.
                var issues = Diagnostics().ToBuilder();
                foreach (var entry in tables!.Values)
                    for (int i = 0; i < issues.Count; i++)
                    {
                        var issue = issues[i];
                        if (issue.Message.Contains(entry.Count, StringComparison.Ordinal))
                            issues[i] = issue with { Message = issue.Message.Replace("'" + entry.Count + "'",
                                "'" + entry.Declaration.Name.Text + "'", StringComparison.Ordinal) };
                    }
                return new(new(issues.ToImmutable()), null, null);
            }
            if (errors.Count != 0) return Invalid();
            // Every declaration needs a binding even when its consumer is
            // dormant. Equal and empty payloads may all share a single blob.
            try { limits.CheckCounts(1, tables!.Count); }
            catch (FrozenTableLimitException error)
            {
                Error("GV2080", tables!.Values.First().Declaration.Name.Span, error.Message);
                return Invalid();
            }
            exposedArrayType = name => unit.Exposes(name);
            root = CloseGenerics(root);
            if (errors.Count != 0) return Invalid();
            CheckFunctions(root, name => unit.Exposes(name));
            CheckExports(["main"]);
            if (errors.Count != 0) return Invalid();
            var main = functions["main"];
            var at = main.Syntax.Name.Span;
            if (main.Parameters.Any(t => t is not (Int or Long or Bool) && !(t is { } kind && Extended(kind))) ||
                main.Result == View)
                Error("GV2081", at, "Frozen main takes numeric, bit, char or Boolean inputs and returns an owned result.");
            if ((long)main.Parameters.Length + tables!.Count > Plan.MaxActivities)
                Error("GV2081", at, $"Expected at most {Plan.MaxActivities} total tables and dynamic inputs.");
            if (errors.Count != 0) return Invalid();
            SizeEntry(main);
            if (main.Size is { } size && size.Nodes >= MaxSteps - main.Parameters.Length)
                Error("MS5111", at, $"Frozen main exceeds {MaxSteps} slots including its record input.");
            if (errors.Count != 0) return Invalid();
            try
            {
                var plan = ReadPlan(main);
                var storage = new PageStore(limits, Build.Cancellation);
                var bindings = new FrozenBinding[tables.Count];
                // Share the actual build of equal declarations by resolved
                // producer identity and count. Different producers may still
                // converge on the same blob, after both have been checked.
                var built = new Dictionary<(Definition, int), FrozenBlob>();
                foreach (var table in tables.Values)
                {
                    at = table.Declaration.ReturnExpression!.Span;
                    var countFn = functions[table.Count];
                    int count = countFn.Steps[countFn.Output].Literal!.Value;
                    var producer = functions[table.Page.Text];
                    if (!built.TryGetValue((producer, count), out var blob))
                    {
                        int page = -1;
                        try
                        {
                            blob = storage.BuildPages(PageRunner(producer), count, Build.Meter, ref page);
                        }
                        catch (CheckedWorkLimitException error)
                        {
                            errors.Add(ConstantBuild.Exhausted(table.Declaration.Name.Text, at, error));
                            return Invalid();
                        }
                        catch (Exception error) when (ScalarRunner.Classify(error) != null)
                        {
                            string location = page < 0 ? "" : $" at page {page}";
                            Error("GV2015", at, $"Invalid constant '{table.Declaration.Name.Text}'{location} ({ScalarRunner.Classify(error)}). {error.Message}");
                            return Invalid();
                        }
                        built.Add((producer, count), blob);
                    }
                    bindings[table.Index] = new(blob, FrozenReference.RawBytesTypeId, 0, blob.Length);
                    (constantInfo ??= [])[table.Declaration.Name.Span] = new(Bytes, null, checked((int)blob.Length));
                }
                at = main.Syntax.Name.Span;
                var index = FrozenIndex.Describe(bindings, limits, Build.Cancellation);
                var reader = FrozenReader.Create(plan, index);
                // A diagnostic request validates the producer, table layout and
                // every reader use without writing or allocating a dummy frame.
                if (!ReferenceEquals(destination, Stream.Null)) storage.Write(destination, bindings);
                return new(SuccessfulBinding(() => Unsupported(main.Syntax, "Use give freeze and an approved frozen reader.")),
                    index, reader);
            }
            catch (FrozenTableLimitException error)
            {
                Error("GV2080", at, error.Message);
                return Invalid();
            }
            catch (Exception error) when (error is InvalidDataException or ArithmeticException or RecordCapacityException)
            {
                Error("GV2081", at, error.Message);
                return Invalid();
            }
        }

        // The compiler's private input is one flat, fully typed record.
        // Each read keeps its own guards and serial edges. Only the immutable
        // storage is shared. The original scalar body stays separately valid.
        private ScalarPlan ReadPlan(Definition main)
        {
            string? result = main.Result == Record ? main.Syntax.ReturnType!.Text : null;
            var graph = ProjectFields(ExpandEntry(main), publish:result);
            int count = tables!.Count;
            var fields = Enumerable.Range(0, count).Select(i => $"t{i}.bytes").Concat(
                main.Parameters.Select((t, i) => $"a{i}.{Name(t!.Value)}"));
            string layout = "record.FrozenInput." + string.Join('.', fields);
            var steps = new Dictionary<string, NamedPlan>(StringComparer.Ordinal);
            var captured = new Dictionary<string, int[]>(StringComparer.Ordinal);
            var extra = new SortedSet<int>();
            foreach (var node in graph.Nodes)
            {
                if (node.Op is "Fold" or "FoldBytes" || Iteration.IsOperation(node.Op) && node.Op != "IterateBytes")
                    throw new InvalidDataException("A frozen reader currently supports byte foreach, not folds or counted loops.");
                if (node.Op != "IterateBytes" || steps.ContainsKey(node.Resource!)) continue;
                var step = loopSteps[node.Resource!];
                var body = ProjectFields(ExpandEntry(step), step);
                if (body.Nodes.Any(s => Iteration.IsOperation(s.Op) || s.Op is "Fold" or "FoldBytes"))
                    throw new InvalidDataException("A frozen reader currently supports a single level of byte foreach.");
                int[] needed = [.. body.Nodes.Where(s => s.Op == "FrozenInput")
                    .Select(s => tables[s.Resource!].Index).Distinct().Order()];
                extra.UnionWith(needed);
                captured.Add(node.Resource!, needed);
                steps.Add(node.Resource!, new(node.Resource!, PurePlan(Capture(body, needed))));
            }

            var nodes = ImmutableArray.CreateBuilder<DataNode>(graph.Nodes.Length + 1 + extra.Count);
            nodes.Add(new(1, "Parameter", Record, [], main.Syntax.Name.Span) { Literal = 0, Resource = layout });
            var fieldSlots = new Dictionary<int, int>();
            foreach (int field in extra)
            {
                nodes.Add(new(nodes.Count + 1, "Field." + field, Bytes, [1], main.Syntax.Name.Span));
                fieldSlots.Add(field, nodes.Count);
            }
            int prefix = nodes.Count;
            if (nodes.Capacity > MaxSteps) throw new InvalidDataException("Table projections exceed 256 slots in main.");
            foreach (var step in graph.Nodes)
            {
                var shifted = Shift(step, 0, prefix);
                if (step.Op == "IterateBytes")
                    shifted = shifted with { Inputs = [.. shifted.Inputs, .. captured[step.Resource!].Select(i => fieldSlots[i])] };
                int? field = step.Op switch
                {
                    "Parameter" => count + step.Literal!.Value,
                    "FrozenInput" => tables[step.Resource!].Index,
                    _ => null
                };
                nodes.Add(field == null ? shifted : shifted with
                {
                    Op = "Field." + field.Value, Inputs = [1], Literal = null, Resource = null
                });
            }
            return new(PurePlan(new(nodes.MoveToImmutable(), graph.Result + prefix)), [.. steps.Values]);

            // A table named inside a step is an immutable capture. Carry the
            // reference exactly as for a local alias. Only demand the guarded
            // use in the step, never fetch an element when opening the loop.
            DataGraph Capture(DataGraph body, int[] needed)
            {
                if (needed.Length == 0) return body;
                int parameters = body.Nodes.TakeWhile(s => s.Op == "Parameter").Count();
                if (body.Nodes.Length + needed.Length > MaxSteps)
                    throw new InvalidDataException("Frozen loop captures exceed 256 slots.");
                var result = ImmutableArray.CreateBuilder<DataNode>(body.Nodes.Length + needed.Length);
                result.AddRange(body.Nodes.Take(parameters));
                foreach (int field in needed)
                    result.Add(new(result.Count + 1, "Parameter", Bytes, [], main.Syntax.Name.Span) { Literal = result.Count });
                foreach (var original in body.Nodes.Skip(parameters))
                {
                    var node = Shift(original, parameters, needed.Length);
                    if (node.Op == "FrozenInput")
                    {
                        int capture = parameters + 1 + Array.BinarySearch(needed, tables[node.Resource!].Index);
                        node = node with { Op = "Copy", Inputs = [capture], Resource = null };
                    }
                    result.Add(node);
                }
                return new(result.MoveToImmutable(), body.Result + needed.Length);
            }

            static DataNode Shift(DataNode node, int fixedPrefix, int by)
            {
                int Move(int id) => id <= fixedPrefix ? id : id + by;
                return node with
                {
                    Id = Move(node.Id), Inputs = [.. node.Inputs.Select(Move)],
                    Guards = [.. node.Guards.Select(i => Math.Sign(i) * Move(Math.Abs(i)))],
                    After = [.. node.After.Select(Move)]
                };
            }
        }

        private EntryRunner PageRunner(Definition fn)
        {
            string Port(string t) => records.ContainsKey(t) ? RetainedDescriptor(t) + "@unit.Program" : GiveTypeNames.Spelling(t);
            var closure = Closure([fn]);
            var bodies = Defer(closure, "Program", Port, records.ContainsKey, [],
                d => new InvalidDataException(d.Message));
            string key = "Program." + fn.Syntax.Name.Text;
            var package = GivePackage.Emit(bodies, [key]);
            var linked = package.Link([key], [])[key];
            return new(linked, static (_, _) => throw new InvalidDataException("No host is available to a page producer."), null, 0);
        }
    }

    // A private bounded spool. Each checked result is an ordinary owned bytes
    // value. Never widen its limit or grant a source function stream access.
    private sealed class PageStore(FrozenTableLimits limits, CancellationToken cancellation)
    {
        private readonly Dictionary<FrozenBlob, byte[]> data = [];
        private long stored;

        public FrozenBlob BuildPages(EntryRunner producer, int count, CheckedWorkMeter meter, ref int index)
        {
            if (count < 0) throw new ArgumentOutOfRangeException(nameof(count), "Expected a nonnegative page count.");
            using var buffer = new MemoryStream();
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            for (int i = 0; i < count; i++)
            {
                index = i;
                cancellation.ThrowIfCancellationRequested();
                // Empty results still consume a page visit. Body work and
                // output bytes are debited by the same required evaluator.
                meter.Charge(new(0, 1, 0));
                byte[] page = (byte[])producer.RunChecked([i], cancellation, null, meter);
                long length = buffer.Length + page.Length;
                if (length > FrozenIndex.MaxBlobBytes)
                    throw new InvalidDataException($"Frozen bytes exceed {FrozenIndex.MaxBlobBytes} bytes.");
                if (length > limits.BlobBytes)
                    throw new FrozenTableLimitException(nameof(limits.BlobBytes), length, limits.BlobBytes);
                if (length > limits.BuildBytes - stored)
                    throw new FrozenTableLimitException(nameof(limits.BuildBytes), stored + length, limits.BuildBytes);
                hash.AppendData(page);
                buffer.Write(page);
            }
            var blob = new FrozenBlob(buffer.Length, Convert.ToHexStringLower(hash.GetHashAndReset()));
            if (data.TryAdd(blob, buffer.GetBuffer()))
            {
                stored += blob.Length;
                if (stored > limits.StoredBytes)
                    throw new FrozenTableLimitException(nameof(limits.StoredBytes), stored, limits.StoredBytes);
            }
            return blob;
        }

        public void Write(Stream destination, ReadOnlySpan<FrozenBinding> bindings) =>
            FrozenTable.Create(destination, bindings,
                blob => new MemoryStream(data[blob], 0, checked((int)blob.Length), false, false), limits, cancellation);
    }
}
