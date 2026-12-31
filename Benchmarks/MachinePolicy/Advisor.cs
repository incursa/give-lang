using Monad.Computation;

namespace MachinePolicy;

internal sealed record Sample(int Workers, int Peak, long ElapsedNs, long CpuNs, Dictionary<int, long> StageNs);
internal sealed record Profile(string Schema, string PlanSha256, string Scope, string Workload, Sample[] Samples);

internal static class Advisor
{
    private static decimal Median(IEnumerable<decimal> input)
    {
        var sorted = input.Order().ToArray();
        return (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
    }

    internal static object Recommend(NamedPlan export, string hash, Profile profile, int limit, decimal price)
    {
        if (limit is < 1 or > 256 || price is < 0 or > 1000)
            throw new InvalidDataException("Worker limit must be 1..256 and CPU price 0..1000.");
        if (profile.Schema != "monad.profile.v1" || profile.PlanSha256 != hash ||
            profile.Scope is not ("stream" or "invocation") || string.IsNullOrWhiteSpace(profile.Workload) ||
            profile.Samples is not { Length: > 0 and <= 4096 })
            throw new InvalidDataException("Invalid or mismatched profile.");

        var body = export.Plan;
        var stream = profile.Scope == "stream" ? StreamPlan.Create(body) : null;
        var applies = body.Steps.Select(s => s.Activity).Where(a => a.Form == Form.Apply).ToArray();
        if (applies.Length == 0) throw new InvalidDataException("No operations to profile.");
        foreach (var trial in profile.Samples)
        {
            if (trial == null || trial.Workers is < 1 or > 256 || trial.Peak < 1 || trial.Peak > trial.Workers ||
                trial.ElapsedNs <= 0 || trial.CpuNs < 0 || trial.StageNs.Count != applies.Length ||
                applies.Any(a => !trial.StageNs.TryGetValue(a.Id, out long ns) || ns < 0 || ns > trial.ElapsedNs))
                throw new InvalidDataException("Invalid sample or missing per-operation duration.");
            // OrderedStream times disjoint phases. General invocation slots may overlap.
            if (stream != null && trial.StageNs.Values.Sum(n => (decimal)n) > trial.ElapsedNs)
                throw new InvalidDataException("Stream phases exceed elapsed time.");
        }

        var candidates = profile.Samples.GroupBy(t => t.Workers).OrderBy(g => g.Key).Select(g =>
        {
            var scores = g.Select(t => t.ElapsedNs + price * t.CpuNs).ToArray();
            decimal score = Median(scores);
            int peak = g.Max(t => t.Peak);
            string? excluded = g.Key > limit ? "over-limit" : scores.Length < 3 ? "insufficient-samples" :
                g.Key > 1 && peak == 1 ? "no-observed-overlap" : null;
            return new
            {
                workers = g.Key, count = scores.Length, peak, excluded,
                elapsedNs = Median(g.Select(t => (decimal)t.ElapsedNs)),
                cpuNs = Median(g.Select(t => (decimal)t.CpuNs)),
                scoreNs = score, madNs = Median(scores.Select(s => Math.Abs(s - score))),
                stageNs = applies.ToDictionary(a => a.Id, a => Median(g.Select(t => (decimal)t.StageNs[a.Id])))
            };
        }).ToArray();

        var eligible = candidates.Where(c => c.excluded == null).ToArray();
        var best = eligible.MinBy(c => c.scoreNs) ??
            throw new InvalidDataException("No adequately measured worker width within this limit.");
        // Use the least concurrency within one measured deviation of the best score.
        var pick = eligible.First(c => c.scoreNs <= best.scoreNs + best.madNs);
        var largest = applies.MaxBy(a => pick.stageNs[a.Id])!;
        var single = eligible.SingleOrDefault(c => c.workers == 1);
        // Compare phases at the selected global width. Mixing individually best
        // phases would invent an unmeasured schedule.
        var stages = applies.Select(a => new
        {
            a.Id,
            elapsedNs = pick.stageNs[a.Id],
            savedVsSingleNs = single?.stageNs[a.Id] - pick.stageNs[a.Id]
        });
        return new
        {
            schema = "monad.policy.v1", export = export.Name, planSha256 = hash,
            profile.Scope, profile.Workload, workerLimit = limit, cpuPrice = price,
            recommendedWorkers = pick.workers, lowestScoreWorkers = best.workers,
            reason = pick.workers == best.workers ? "lowest-measured-score" : "fewer-workers-within-mad",
            largestStage = largest.Id, stages, body.Roots,
            constraints = body.Steps.Select(s =>
            {
                var a = s.Activity;
                bool map = stream != null && (a.Id == stream.Project || a.Id == stream.Transform);
                return new
                {
                    a.Id, a.Name, effect = a.Effect.ToString().ToLowerInvariant(),
                    a.Inputs, a.Guards, a.After, a.Resource,
                    groups = a.Groups.IsDefault ? [] : a.Groups,
                    orderedAfter = s.Previous is int prev ? [prev] : s.Predecessors.IsDefault ? [] : s.Predecessors,
                    dispatch = map ? "bounded-map" : a.Effect == Effect.Ordered ? "ordered" :
                        a.Form == Form.Select ? "selected-arm-only" : "retain",
                    mapLimit = map ? pick.workers : (int?)null
                };
            }),
            candidates
        };
    }
}
