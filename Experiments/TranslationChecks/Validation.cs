// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Monad.Computation;
using Monad.MapExecution;

namespace TranslationChecks;

internal sealed record Observation(string Outcome, IterationEvent[] Trace)
{
    internal long LogicalBytes { get; init; }
    internal bool Same(Observation other) => Outcome == other.Outcome && Trace.SequenceEqual(other.Trace);
}
internal sealed record ByteSample(long Before, long After, int Pairs);
internal sealed record Witness(string Entry, string InputType, int? Input, int VisitLimit, Observation Before, Observation After)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? SecondInput { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TextInput { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BytesHex { get; init; }
}
internal enum Verdict { Proved, Counterexample, Unknown }
internal sealed record Report(string BeforeSha256, string AfterSha256, Verdict Verdict, string Reason,
    int GraphBudget, int LiteralBudget, int FirstInput, int DifferentialPairs, int InconclusivePairs, Witness? Witness)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IdentityRead[]? IdentityReads { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ByteSample[]? SampledLogicalBytes { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? UnchangedCompletionRoots { get; init; }
}

internal static class Validation
{
    private static readonly string[] ByteSamples = ["", "00", "01", "FF", "0001", "0100", "FF0001"];
    private static readonly string[] TextSamples =
        ["", "a", "ab", "abc", "🚀", "a🚀b", "🚀🚀", "e\u0301", "\0", "\ud7ff\ue000", "\U0010ffff", "👩‍🚀"];
    internal const int WireLimit = 1 << 20;
    private static string Pin(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static EntryPackage Read(byte[] bytes)
    {
        if (bytes.Length > WireLimit) throw new InvalidDataException("artifact bound");
        var package = EntryPackage.Read(bytes);
        if (!package.Write().SequenceEqual(bytes)) throw new InvalidDataException("noncanonical artifact");
        return package;
    }

    internal static Report Check(byte[] before, byte[] after, int fuel = 65536, int literalBytes = 2 << 20, int first = 3)
    {
        var a = Read(before);
        var b = Read(after);
        int pairs = 0, skipped = 0;
        IdentityRead[]? reads = null;
        List<string> unchanged = [];
        List<(long Before, long After)> charges = [];
        Report Result(Verdict verdict, string why, Witness? w = null) =>
            new(Pin(before), Pin(after), verdict, why, fuel, literalBytes, first, pairs, skipped, w)
            {
                IdentityReads = verdict == Verdict.Proved ? reads : null,
                UnchangedCompletionRoots = verdict == Verdict.Proved && unchanged.Count > 0 ? [.. unchanged] : null,
                SampledLogicalBytes = verdict == Verdict.Proved && reads != null
                    ? [.. charges.GroupBy(pair => pair).Select(g => new ByteSample(g.Key.Before, g.Key.After, g.Count()))]
                    : null
            };
        bool identity = before.SequenceEqual(after);
        Report Outside(string why) => identity ? Result(Verdict.Proved, "byte identity only") :
            Result(Verdict.Unknown, why);
        if (!a.Exports.SequenceEqual(b.Exports) || a.Exports.Length > 8 ||
            a.Library != null || b.Library != null || a.RecordResults.Count + b.RecordResults.Count != 0)
            return Outside("root, library or publication boundary");
        List<string> pure = [], guarded = [];
        foreach (string name in a.Exports)
        {
            var entry = a.Analyze(name);
            var candidate = b.Analyze(name);
            bool supported = entry.Inputs is (["int" or "char"] or ["int", "int"]) && entry.Output == "int" ||
                entry.Inputs is ["bytes"] && entry.Output == "int" && a.UsesRetainedFolds ||
                entry.Inputs is ([] or ["text"]) && entry.Output == "text";
            if (!supported || !entry.Inputs.SequenceEqual(candidate.Inputs) || entry.Output != candidate.Output)
                return Outside("signature");
            if (entry.Requirements.IsEmpty && candidate.Requirements.IsEmpty) pure.Add(name);
            else guarded.Add(name);
        }
        if (pure.Count == 0) return Outside("no host-free root");
        int graphFuel = fuel, graphBytes = literalBytes;
        if (!identity && guarded.Count > 0 &&
            !ProtectedClosures.Match(a, b, guarded, ref graphFuel, ref graphBytes))
            return Result(Verdict.Unknown, "protected closure changed or exceeded budget");

        bool proof = identity;
        string reason = "byte identity";
        if (!identity)
        {
            try
            {
                // A validated product can carry an explicit After edge.
                // Keep such roots exact, even when a sibling loses a read.
                // They stay in the checked replay below, unlike host roots.
                if (pure.Count > 1)
                {
                    if (a.Definitions.Length > DemandGraph.MaxDefinitions || b.Definitions.Length > DemandGraph.MaxDefinitions)
                        throw new DemandGraph.Unsupported("definition bound");
                    foreach (string name in pure)
                        if (ProtectedClosures.HasAfter(a.Analyze(name), ref graphFuel) ||
                            ProtectedClosures.HasAfter(b.Analyze(name), ref graphFuel))
                            unchanged.Add(name);
                    if (unchanged.Count == pure.Count)
                        throw new DemandGraph.Unsupported("no pure graph root without completion edges");
                    if (unchanged.Count > 0 &&
                        !ProtectedClosures.SameBodies(a, b, unchanged, ref graphFuel, ref graphBytes))
                        throw new DemandGraph.Unsupported("completion closure changed or exceeded budget");
                }
                var left = new DemandGraph(a, graphFuel, graphBytes);
                var right = new DemandGraph(b, graphFuel, graphBytes);
                proof = pure.All(name => unchanged.Contains(name) || left.Matches(right, name));
                if (proof && left.Reads.Count > 0) reads = [.. left.Reads];
                reason = !proof ? "different demand graphs" : guarded.Count == 0
                    ? "ordered demand graphs match" : "identical protected closures and matching pure graphs";
                if (proof && unchanged.Count > 0) reason = "identical pure completion closures and " + reason;
            }
            catch (DemandGraph.Unsupported e) { reason = e.Message; }
        }

        // Samples can disprove, never establish, equivalence. No provider is linked.
        foreach (string name in pure)
        {
            var left = Runner(a, name);
            var right = Runner(b, name);
            var parameters = a.Analyze(name).Inputs;
            string type = parameters.Length == 2 ? "int,int" : parameters.SingleOrDefault() ?? "none";
            int[] samples = type == "none" ? [0] :
                type == "bytes" ? [.. Enumerable.Range(0, ByteSamples.Length)] :
                type == "text" ? [.. Enumerable.Range(0, TextSamples.Length)] :
                type == "char"
                ? [first, 0, '0', '9', ':', 'A', 'I', 'L', 'O', 'U', 'Z', 0xd7ff, 0xe000, 0x1f686, 0x10ffff]
                : [first, 3, 2, 0, 1, -1, 9, 10, 11, 12, 13, 14, int.MinValue, int.MaxValue];
            foreach (int limit in new[] { 16, 0, 1 })
            foreach (int n in samples.Distinct())
            foreach (int? secondInput in type == "int,int" ? new int?[] { ~n, n } : new int?[] { null })
            {
                object[] input = type switch
                {
                    "int,int" => [n, secondInput!.Value],
                    "int" => [n],
                    "char" => [new Rune(n)],
                    "bytes" => [Convert.FromHexString(ByteSamples[n])],
                    "text" => [TextSamples[n]],
                    _ => []
                };
                var x = Run(left, input, limit);
                var y = Run(right, input, limit);
                if (x == null || y == null) { skipped++; continue; }
                pairs++;
                if (reads != null) charges.Add((x.LogicalBytes, y.LogicalBytes));
                if (x.Same(y)) continue;
                // Reproduce on fresh models and fresh runners, including complete loop observations.
                var again = Run(Runner(Read(before), name), input, limit);
                var second = Run(Runner(Read(after), name), input, limit);
                if (again == null || second == null || !x.Same(again) || !y.Same(second))
                    return Result(Verdict.Unknown, "unstable replay");
                return Result(Verdict.Counterexample, proof ? "graph proof contradicted by checked replay" :
                    "checked mismatch repeated", new(name, type, type is "none" or "text" or "bytes" ? null : n, limit, x, y)
                    {
                        SecondInput = secondInput,
                        TextInput = type == "text" ? TextSamples[n] : null,
                        BytesHex = type == "bytes" ? ByteSamples[n] : null
                    });
            }
        }
        return Result(proof ? Verdict.Proved : Verdict.Unknown, reason);
    }

    private static EntryRunner Runner(EntryPackage model, string name) =>
        new(model.Link([name], [])[name], (_, _) => throw new InvalidOperationException("provider"), null, 0, 256);

    private static Observation? Run(EntryRunner runner, object[] inputs, int limit)
    {
        List<IterationEvent> trace = [];
        var meter = new CheckedWorkMeter(new(8192, 64, 1 << 20));
        string outcome;
        try
        {
            var value = runner.RunChecked(inputs, default, new(limit, trace.Add), meter);
            outcome = FormattableString.Invariant($"value {value}");
        }
        catch (IterationLimitException e) when (limit == e.Limit) { outcome = "visit limit"; }
        catch (Exception e) when (e is EntryCallLimitException or CheckedWorkLimitException) { return null; }
        catch (Exception e) when (ScalarRunner.Classify(e) is { } fault) { outcome = fault.ToString(); }
        return new(outcome, [.. trace]) { LogicalBytes = meter.Used.DataBytes };
    }
}
