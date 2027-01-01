// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad;

/// <summary>Extract an effectful choice arm while preserving its fault and event IDs.</summary>
public static class ExtractionFuzzTests
{
    private const string Read = "main/slow", Gate = "main/batch/work/gate",
        Send = "main/batch/work/send", Audit = "main/batch/audit";
    private const int Limit = 720; // At most 6! complete schedules, including skips and blocks.

    private sealed record Case(bool Active, bool ThenArm, bool SerialArm, bool SerialCaller, string Resource, string GateOp)
    {
        public Source Build(bool extract)
        {
            // The gate's value is deliberately unused. Only completion can protect a write.
            Step gate = GateOp == "check" ? new("gate", "check", ["slow"])
                : new("gate", GateOp, ["flag", "slow"]);
            Step send = Resource == "*" ? new("send", "opaque", ["flag"])
                : new("send", "write", ["flag"], Resource: Resource);
            Step work = extract ? new("work", "call", ["slow", "flag"], Function: "Publish")
                : new("work", SerialArm ? "serial" : "par", Body: [gate, send]);
            string value = extract ? "work.sent" : "send";

            // Exercise both polarities. The other arm forwards an outer value.
            Step choice = ThenArm
                ? new("pick", "choose", ["flag", value, "flag"], Body: [work], Else: [])
                : new("pick", "choose", ["flag", "flag", value], Body: [], Else: [work]);
            Function main = new("main", [], [
                new("flag", "const", Value: Active == ThenArm ? -7 : 0),
                new("slow", "read", Resource: "remote"),
                new("batch", SerialCaller ? "serial" : "par", Body: [
                    choice, new("audit", "write", ["pick"], Resource: "log")
                ])
            ], new() { ["result"] = "pick" });
            if (!extract) return new([main]);
            Function helper = new("Publish", ["slow", "flag"], [gate, send],
                new() { ["sent"] = "send" }) { Serial = SerialArm };
            return new([main, helper]);
        }
    }

    public static void Test()
    {
        int pairs = 0, scripts = 0, schedules = 0, holds = 0, controls = 0;
        bool[] both = [false, true];
        foreach (bool active in both)
        foreach (bool thenArm in both)
        foreach (bool serialArm in both)
        foreach (bool serialCaller in both)
        foreach (string resource in new[] { "sink", "remote", "*" })
        foreach (string op in new[] { "check", "add" })
        {
            var test = new Case(active, thenArm, serialArm, serialCaller, resource, op);
            var inline = test.Build(false);
            var extracted = test.Build(true);
            var before = Validation.Compile(inline);
            var after = Validation.Compile(extracted);
            pairs++;
            if (before.Nodes.Length != 6 || after.Nodes.Length != 6)
                throw new InvalidOperationException($"Review extraction bound for {test}.");

            Validation.CheckFaults(before, [Read, Send, Audit]);
            Validation.CheckFaults(after, [Read, Send, Audit]);
            foreach (var faults in Validation.FaultSets(before, 3))
            {
                scripts++;
                var expected = Reference.Evaluate(inline, faults);
                if (!Compare.Equal(expected, Reference.Evaluate(extracted, faults)))
                    throw new InvalidOperationException($"Source extraction mismatch: {test}, {string.Join(',', faults)}");

                foreach (var (source, graph) in new[] { (inline, before), (extracted, after) })
                {
                    bool complete = Simulator.Visit(graph, faults, Limit, run =>
                    {
                        if (!Compare.Equal(expected, run.Observation))
                            throw new InvalidOperationException(Format.Json(new Witness(source, graph, faults, run)));
                        schedules++;
                        return true;
                    });
                    if (!complete) throw new InvalidOperationException($"Incomplete extraction search for {test}.");
                }

                if (faults.Contains(Read)) continue;
                var baseline = Simulator.Pause(before, faults, [Read]);
                var moved = Simulator.Pause(after, faults, [Read]);
                holds++;
                // The independent send can overlap a held read only without an
                // inner success gate or resource conflict. A caller gate waits longer.
                bool attempt = active && !serialArm && resource == "sink";
                bool ready = !active || (attempt && !faults.Contains(Send));
                bool audit = ready && (!active || !serialCaller);
                var observed = moved.Observation;
                if (!Compare.Equal(baseline.Observation, observed) ||
                    observed.Effects.Any(e => e.Id == Send) != attempt ||
                    observed.Values.ContainsKey("result") != ready ||
                    observed.Effects.Any(e => e.Id == Audit) != audit)
                    throw new InvalidOperationException($"Held read mismatch: {test}, {string.Join(',', faults)}\n{Format.Json(moved)}");
            }

            if (active && !serialArm && serialCaller && op == "check")
            {
                // The write succeeds despite check(0), but the caller must not audit it.
                var weaker = Validation.RemoveSuccess(after, Audit, Gate);
                var normal = Simulator.Execute(after, []).Observation;
                var broken = Simulator.Execute(weaker, []).Observation;
                if (!normal.Values.ContainsKey("result") || normal.Effects.Any(e => e.Id == Audit) ||
                    !broken.Effects.Any(e => e.Id == Audit))
                    throw new InvalidOperationException($"Caller gate control failed for {test}.");
                controls++;
            }
            if (active && serialArm && resource == "sink")
            {
                // Removing just the permission edge must expose the premature attempt.
                var weaker = Validation.RemoveSuccess(after, Send, Gate);
                if (!Simulator.Pause(weaker, [], [Read]).Observation.Effects.Any(e => e.Id == Send))
                    throw new InvalidOperationException($"Missing success edge went undetected for {test}.");
                controls++;
            }
        }
        Console.WriteLine($"PASS effectful arm extraction, {pairs} pairs, {scripts} paired scripts, " +
            $"{schedules} schedules, {holds} paired holds, {controls} controls, complete=true limit={Limit}");
    }
}
