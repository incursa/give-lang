// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using Monad.Runtime;

internal static partial class ShiftChecks
{
    // Test-only adapter. Python supplies inputs, never predictions. Read and
    // compare the actual source and pinned plans once per program variant.
    internal static void PolicyOracle()
    {
        using var budget = CpuExecution.Limit(3);
        static SourceText Load(string name) => new(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "warehouse", name)), name);
        var caller = Load("Allowance.gv");
        var policy = Load("RepairPolicy.gv");
        var plans = new Dictionary<string, ScalarPlan[]>();
        ScalarPlan[] Programs(string variant)
        {
            if (plans.TryGetValue(variant, out var pair)) return pair;
            string body = caller.Text, rule = policy.Text;
            switch (variant)
            {
                case "ordinary": break;
                case "smaller": rule = rule.Replace("crew > tools", "crew < tools"); break;
                case "scaled": rule = rule.Replace("baseMinutes + allowance", "baseMinutes + allowance * 2"); break;
                case "trap":
                    body = body.Replace("PickMinutes(jobs.setup, jobs.perUnit, pieces)", "1 / (pieces - 2)");
                    break;
                default: throw new InvalidDataException("Unknown policy case.");
            }
            Check(variant == "ordinary" || rule != policy.Text || body != caller.Text, "Missing policy edit.");
            var link = HandlingLink(Load("Handling.gv"), Load("Limits.gv"), new SourceText(rule, policy.Path));
            pair = [link(body, caller.Path), link(SwapMiddle(body), caller.Path)];
            Check(pair[0].Write() != pair[1].Write(), "Missing loop order variant.");
            return plans[variant] = pair;
        }

        while (Console.ReadLine() is { } line)
        {
            using var document = JsonDocument.Parse(line);
            var request = document.RootElement;
            var fields = request.GetProperty("job").EnumerateObject().ToDictionary(p => p.Name,
                p => p.Value.ValueKind == JsonValueKind.Array ?
                    (object)p.Value.EnumerateArray().Select(x => x.GetByte()).ToArray() : p.Value.GetInt32());
            var input = new PublishedRecord("Worklist", fields);
            var results = Programs(request.GetProperty("variant").GetString()!).Select(p => ObservePolicy(p, input));
            Console.WriteLine(JsonSerializer.Serialize(results));
        }
    }

    private static object ObservePolicy(ScalarPlan p, PublishedRecord input)
    {
        var parent = p.Body.Steps.Select(s => s.Activity).ToArray();
        var calls = parent.Where(a => Iteration.StepName(a.Name) != null).ToArray();
        // Identify each loop by the source it traverses, not its relative slot.
        string Source(Activity call)
        {
            var value = parent[call.Inputs[0] - 1];
            while (value.Name == "Copy") value = parent[value.Inputs[0] - 1];
            Check(value.Name.StartsWith("Field.", StringComparison.Ordinal), "Unknown loop source.");
            int offset = int.Parse(value.Name.AsSpan(6), System.Globalization.CultureInfo.InvariantCulture);
            return p.InputLayout!.Fields.Single(f => f.Offset == offset).Name;
        }
        var sites = calls.ToDictionary(Source, a => a.Id);
        Check(sites.Count == 4, "Expected four worklist loops.");
        int policySum = parent.First(a => a.Name == "Add").Id;
        object Summarize(object result, LoopMeasurement[] lanes)
        {
            var loops = lanes.SelectMany(l => l.ByCaller).ToDictionary();
            var visits = sites.ToDictionary(kv => kv.Key, kv =>
                loops.TryGetValue(kv.Value, out var c) ? c.Visits : -1);
            var prices = new Dictionary<string, int>();
            foreach (string name in new[] { "local", "remote", "repairs" })
            {
                int site = sites[name];
                int price = Step(p, site).Steps.Single(s => s.Activity.Name is "Mul" or "Div").Activity.Id;
                prices[name] = loops.TryGetValue(site, out var c) ?
                    c.Executions[price] + c.Hits[price] : 0;
            }
            return new
            {
                result = result is ScalarFailure kind ? kind.ToString() : result,
                visits, prices,
                sums = lanes.Sum(l => l.Parent!.Executions[policySum])
            };
        }

        var reference = new LoopMeasurement(true) { Parent = new(parent.Length + 1) };
        var baseline = Outcome(() => ScalarRunner.RunWithProof(p, input, null, new(default, null) { Loops = reference }));
        var prepared = Outcome(() => ScalarRunner.Run(p, input));
        Check(prepared.Equals(baseline), "Prepared and fully checked plans differ.");
        object Scheduled(int width)
        {
            var evidence = new PairEvidence();
            object result = Outcome(() => ScalarRunner.RunPairChecked(p, input, width, evidence));
            return new
            {
                observed = Summarize(result, evidence.Lanes),
                fork = evidence.Fork.HasValue,
                early = evidence.EarlyEligible,
                eligible = evidence.EligibleSibling.HasValue
            };
        }
        return new { baseline = Summarize(baseline, [reference]), worker = new[] { Scheduled(1), Scheduled(2), Scheduled(3) } };
    }
}
