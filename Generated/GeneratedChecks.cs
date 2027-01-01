// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad;

public static partial class GeneratedChecks
{
    // At most 6! schedules, including transitions for blocked and skipped nodes.
    private const int Limit = 721;
    private sealed record Finding(Issue Issue, Witness Witness);
    private sealed class Totals
    {
        public long Scripts;
        public long Schedules;
    }

    public static void Search(int seed, int count, string directory)
    {
        if (count <= 0) throw new InvalidDataException("Expected a positive generated program count.");
        if (string.IsNullOrWhiteSpace(directory)) throw new InvalidDataException("Expected a witness directory.");
        Directory.CreateDirectory(directory);
        Check(seed, count, directory);
    }

    private static void Check(int seed, int count, string? directory)
    {
        string prefix = FormattableString.Invariant($"generated-{Version}-seed{seed}");
        var totals = new Totals();
        for (int i = 0; i < count; i++)
        {
            string label = FormattableString.Invariant($"{prefix}-case{i}");
            try
            {
                var source = Frontend.Parse(Format.Json(Generate(seed, i)));
                var finding = Explore(source, totals);
                if (finding != null) Unexpected(finding, directory, label);
            }
            catch (InvalidDataException error)
            {
                throw new InvalidDataException($"{label} failed. {error.Message}", error);
            }
        }

        var controls = new Totals();
        foreach (Mutation mutation in new[] { Mutation.DisabledPort, Mutation.MissingSuccess })
        {
            string label = mutation == Mutation.DisabledPort ? "disabled-port" : "missing-success";
            var source = Control(mutation);
            var failure = Explore(source, controls);
            if (failure != null) Unexpected(failure, directory, $"{prefix}-{label}-original");
            var mutant = Explore(source, controls, mutation)
                ?? throw new InvalidOperationException($"{label} escaped detection.");
            var reduced = Shrink(mutant, mutation);
            Regression(reduced, mutation);
            var replay = Explore(reduced.Witness.Source, controls, mutation);
            if (replay == null || Format.Json(replay.Witness) != Format.Json(reduced.Witness))
                throw new InvalidOperationException($"Reduced {label} did not reproduce exactly.");
            failure = Explore(reduced.Witness.Source, controls);
            if (failure != null) Unexpected(failure, directory, $"{prefix}-{label}-fixed");
            Save(reduced, directory, $"{prefix}-{label}");
        }
        Console.WriteLine($"PASS generated {Version} seed={seed} programs={count} scripts={totals.Scripts} " +
            $"schedules={totals.Schedules} complete=true nodes<=6 namedResources<=2 regionDepth<=2 " +
            $"faults=none+single limitPerScript={Limit} controls=2 controlScripts={controls.Scripts} " +
            $"controlSchedules={controls.Schedules}");
    }

    private static Finding? Explore(Source source, Totals totals, Mutation mutation = Mutation.None)
    {
        var graph = Validation.Compile(source);
        Bounds(source, graph);
        var tested = Mutate(graph, mutation) ?? throw new InvalidOperationException($"Cannot apply {mutation}.");
        Verifier.Verify(tested);
        Finding? first = null;
        foreach (var faults in Validation.FaultSets(tested, 1))
        {
            var finding = Script(source, tested, faults, totals, mutation switch
            {
                Mutation.DisabledPort => new("unauthorized-attempt", "main/publish"),
                Mutation.MissingSuccess => new("unauthorized-attempt", "main/s/publish"),
                _ => null
            });
            first ??= finding;
        }
        return first;
    }

    private static Finding? Script(Source source, Flow graph, string[] faults, Totals totals,
        Issue? required = null, int limit = Limit)
    {
        var expected = Reference.Evaluate(source, faults);
        totals.Scripts++;
        Finding? first = null;
        bool complete = Simulator.Visit(graph, faults, limit, run =>
        {
            totals.Schedules++;
            var issue = Diagnose(source, run, expected);
            if (issue != null && (required == null || issue == required))
                first ??= new(issue, new(source, graph, faults, run));
            return true;
        });
        if (!complete)
            throw new InvalidDataException($"Incomplete generated exploration at {limit} runs, faults [{string.Join(',', faults)}].");
        return first;
    }

    private static void Unexpected(Finding finding, string? directory, string label)
    {
        var reduced = Shrink(finding, Mutation.None);
        Save(reduced, directory, label);
        throw new InvalidOperationException($"{label} failed with {reduced.Issue}. " +
            (directory == null ? Format.Json(reduced.Witness) : $"See {Path.Combine(directory, label + ".json")}"));
    }

    private static void Save(Finding finding, string? directory, string label)
    {
        string json = Format.Json(finding.Witness);
        var witness = Format.Parse<Witness>(json);
        var (actual, _) = Validation.Replay(witness);
        var expected = Reference.Evaluate(witness.Source, witness.Faults);
        if (Diagnose(witness.Source, actual, expected) != finding.Issue)
            throw new InvalidOperationException($"Replay lost {finding.Issue}.");
        if (directory == null) return;
        string path = Path.Combine(directory, label + ".json");
        File.WriteAllText(path, json + "\n");
        Console.WriteLine($"{label} {finding.Issue.Kind} {finding.Issue.Target} replay={path}");
    }

    public static void Test()
    {
        var independent = new Source([new("main", [],
            Enumerable.Range(0, 6).Select(i => new Step($"n{i}", "const", Value: i)).ToArray(), [])]);
        var totals = new Totals();
        if (Explore(independent, totals) != null || totals.Schedules != 720 || totals.Scripts != 1)
            throw new InvalidOperationException("Expected exactly 6! independent schedules.");
        try
        {
            Script(independent, Validation.Compile(independent), [], new(), limit: 719);
            throw new InvalidOperationException("Truncated exploration passed.");
        }
        catch (InvalidDataException error) when (error.Message.StartsWith("Incomplete generated", StringComparison.Ordinal)) { }
        Check(20261211, 64, null);
    }
}
