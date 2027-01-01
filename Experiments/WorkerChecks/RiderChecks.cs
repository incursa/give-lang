// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using WorkerChecks;

internal static partial class Program
{
    // Per-trip division expectation: - skipped, D attempted, R reused.
    private sealed record Rider(string Name, Tariff Tariff, Trip[] Trips, string Expected, string Decisions);

    // The first rider is the exact input to give explain-binding. Keep hand
    // expectations independent of both the ordinary trace and the bound run.
    private static Rider[] Riders()
    {
        using var saved = JsonDocument.Parse(Source("trips.json").Text);
        var fixedFields = saved.RootElement.GetProperty("fixed");
        static int Number(JsonElement obj, string field) =>
            int.Parse(obj.GetProperty(field).GetString()!, CultureInfo.InvariantCulture);
        var tariff = new Tariff(Number(fixedFields, "cost"), Number(fixedFields, "rides"));
        var trips = saved.RootElement.GetProperty("calls").EnumerateArray()
            .Select(c => new Trip(c.GetProperty("eligible").GetBoolean(), Number(c, "quantity"))).ToArray();
        return [
            new("original", tariff, trips, "0 20 40", "-DR"),
            new("revision", new(30, 2), trips, "0 30 60", "-DR"),
            new("twin", tariff, [new(true, 4), new(false, 2), new(true, 2)], "40 0 20", "D-R"),
            new("dormant", new(30, 0), [new(false, 2), new(false, 4)], "0 0", "--"),
            new("zero", new(30, 0), trips, "0 DivisionByZero DivisionByZero", "-DD"),
            new("large", tariff, [new(true, int.MaxValue), new(true, 2)], "Overflow 20", "DR")
        ];
    }

    private static string Answers(IEnumerable<Charge> charges) => string.Join(" ",
        charges.Select(r => r.Failure?.ToString() ?? r.Fare!.Value.ToString(CultureInfo.InvariantCulture)));

    private static Charge[] Ordinary(ScalarPlan plan, Rider rider)
    {
        int divisions = 0, products = 0;
        var rows = new List<Charge>();
        foreach (var trip in rider.Trips)
        {
            var input = new PublishedRecord("Trip", new Dictionary<string, object> {
                ["cost"] = rider.Tariff.Cost, ["rides"] = rider.Tariff.Rides,
                ["eligible"] = trip.Eligible, ["quantity"] = trip.Quantity });
            var trace = ScalarRunner.TraceChecked(plan, input);
            Check(!trace.Truncated, "Incomplete checked history");
            // In this single body both arithmetic operations are strict. A
            // propagated division fault can settle Mul before it has operands.
            var settled = trace.Events.ToDictionary(e => e.Slot);
            bool Attempted(ScalarEvent e)
            {
                var a = plan.Body.Steps[e.Slot - 1].Activity;
                return e.Phase is "value" or "fault" &&
                    a.Inputs.Concat(a.After).All(id => settled.GetValueOrDefault(id)?.Phase == "value") &&
                    a.Guards.All(g => settled.GetValueOrDefault(Math.Abs(g)) is { Phase: "value" } guard &&
                        guard.Value == (g > 0 ? "1" : "0"));
            }
            divisions += trace.Events.Count(e => e.Operation == "Div" && Attempted(e));
            products += trace.Events.Count(e => e.Operation == "Mul" && Attempted(e));
            int? value = trace.Failure != null ? null :
                int.Parse(trace.Events.Single(e => e.Slot == plan.Body.Result).Value, CultureInfo.InvariantCulture);
            rows.Add(new(value, trace.Failure, divisions, 0, products));
        }
        Check(Answers(rows) == rider.Expected, $"Wrong ordinary {rider.Name}: {Answers(rows)}");
        return rows.ToArray();
    }

    private static void Compare(Rider rider, Charge[] reference, Charge[] actual)
    {
        Check(actual.Length == reference.Length, $"Missing trip for {rider.Name}");
        int attempts = 0, hits = 0, products = 0;
        for (int i = 0; i < actual.Length; i++)
        {
            if (rider.Decisions[i] == 'D') attempts++;
            if (rider.Decisions[i] == 'R') hits++;
            if (rider.Trips[i].Eligible && rider.Tariff.Rides != 0) products++;
            Check(reference[i].Divisions == attempts + hits && reference[i].Products == products &&
                  actual[i] == (reference[i] with { Divisions = attempts, Hits = hits }),
                  $"{rider.Name} trip {i + 1}: {actual[i]}, ordinary {reference[i]}");
        }
    }

    private static Task<Charge[]> Submit(FareLanes scope, Rider rider, TripPause? pause = null,
        CancellationToken token = default)
    {
        var status = scope.TrySubmit(rider.Tariff, rider.Trips, out var result, token, pause);
        Check((status is Admission.Assigned or Admission.Queued) && result != null, $"Missing rider: {status}");
        return result!;
    }

    private static void Batches(ScalarPlan plan, Rider[] riders, Charge[][] reference, int workers)
    {
        var scope = new FareLanes(plan, workers, capacity: 2);
        var original = new TripPause(2);
        var revision = workers == 2 ? new TripPause(2) : null;
        using var queued = new CancellationTokenSource();
        var jobs = new Task<Charge[]>[riders.Length];
        try
        {
            foreach (int length in new[] { 0, 65 })
            {
                try { scope.TrySubmit(riders[0].Tariff, new Trip[length], out _); }
                catch (ArgumentOutOfRangeException) { continue; }
                throw new InvalidOperationException("Unbounded or empty batch admitted");
            }
            jobs[0] = Submit(scope, riders[0], original);
            var first = original.Reached.Task.WaitAsync(Limit).GetAwaiter().GetResult();
            Check(first.Charge == new Charge(20, null, 1, 0, 1), "Original not warm");
            jobs[1] = Submit(scope, riders[1], revision);
            if (revision != null)
            {
                var other = revision.Reached.Task.WaitAsync(Limit).GetAwaiter().GetResult();
                Check(first.Thread != other.Thread && other.Charge == new Charge(30, null, 1, 0, 1),
                      "Expected two owners with distinct warm rates");
                jobs[2] = Submit(scope, riders[2]);
            }

            // Hold every lane while one real batch waits. Fill the remaining
            // slot, refuse another offer, then withdraw the extra ticket.
            var trial = riders[0];
            Check(scope.TrySubmit(trial.Tariff, trial.Trips, out var ticket, queued.Token) == Admission.Queued &&
                  scope.Counts == (workers, 2), "Missing queued rider");
            Check(scope.TrySubmit(trial.Tariff, trial.Trips, out var refused) == Admission.Full &&
                  refused == null, "Full admitted a rider");
            queued.Cancel();
            Join(Canceled(ticket!, queued.Token));
            Check(scope.Counts == (workers, 1) && scope.Observations == (workers, workers, workers, workers * 2),
                  "Queued or refused work reached the binding");

            int completedWhileHeld = 0;
            if (revision == null)
            {
                jobs[2] = Submit(scope, riders[2]);
                Check(!jobs[1].IsCompleted && !jobs[2].IsCompleted && scope.Counts == (1, 2),
                      "Second batch ran on a held single lane");
                original.Resume.SetResult();
            }
            else revision.Resume.SetResult();

            Join(Task.WhenAll(jobs[1], jobs[2]));
            // At least one lane and two waiting slots are available.
            for (int i = 3; i < jobs.Length; i++) jobs[i] = Submit(scope, riders[i]);
            Join(Task.WhenAll(jobs[3..]));
            if (revision != null)
            {
                completedWhileHeld = jobs.Skip(1).Count(t => t.IsCompletedSuccessfully);
                Check(completedWhileHeld == riders.Length - 1 && !jobs[0].IsCompleted && scope.Observations.Live == 1,
                      "Lost held original or independent batch");
                original.Resume.SetResult();
            }

            var results = Task.WhenAll(jobs).WaitAsync(Limit).GetAwaiter().GetResult();
            for (int i = 0; i < riders.Length; i++) Compare(riders[i], reference[i], results[i]);
            var stats = scope.Observations;
            Check(scope.Counts == (0, 0) && stats == (riders.Length, 0, workers, riders.Sum(r => r.Trips.Length)),
                  $"Wrong batch lifetime: {stats}");
            Console.WriteLine($"  Lane limit {workers}, queue limit 2, peak active batches {stats.Peak}, " +
                $"peers finished while original held {completedWhileHeld}");
            Console.WriteLine($"    {stats.Created} bindings for {stats.Calls} trips, full + withdrawn created 0 bindings");
            for (int i = 0; i < riders.Length; i++)
            {
                var rider = riders[i];
                var final = results[i][^1];
                Console.WriteLine($"    {rider.Name,-8} {rider.Tariff.Cost}/{rider.Tariff.Rides}  " +
                    $"Div {reference[i][^1].Divisions} -> {final.Divisions}, hits {final.Hits}, " +
                    $"skips {rider.Trips.Length - final.Divisions - final.Hits}, " +
                    $"Mul {final.Products}  {Answers(results[i])}");
            }
            Console.WriteLine($"    Total Div {reference.Sum(r => r[^1].Divisions)} -> " +
                $"{results.Sum(r => r[^1].Divisions)}, hits {results.Sum(r => r[^1].Hits)}");
            Restart(scope, trial, reference[0]);
        }
        finally
        {
            original.Resume.TrySetResult();
            revision?.Resume.TrySetResult();
            Join(scope.DisposeAsync().AsTask());
        }
    }

    private static void Restart(FareLanes scope, Rider rider, Charge[] reference)
    {
        var previous = scope.Observations;
        using var stop = new CancellationTokenSource();
        var pause = new TripPause(2);
        var started = Submit(scope, rider, pause, stop.Token);
        Join(pause.Reached.Task);
        stop.Cancel();
        Join(Canceled(started, stop.Token));
        var fresh = Submit(scope, rider).WaitAsync(Limit).GetAwaiter().GetResult();
        Compare(rider, reference, fresh);
        var now = scope.Observations;
        Check(now.Created == previous.Created + 2 && now.Live == 0 && scope.Counts == (0, 0) &&
              now.Calls == previous.Calls + 2 + rider.Trips.Length, "Canceled batch leaked work");
        Console.WriteLine($"    canceled after trip 2, fresh batch {Answers(fresh)}, Div {fresh[^1].Divisions}, hits {fresh[^1].Hits}");
    }

    private static void RiderChecks()
    {
        var riders = Riders();
        var source = GiveModule.Create("Transit", [Source("Tariff.gv")]);
        var bytes = source.Write();
        string pin = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var saved = GiveModule.Read(bytes, pin);
        var caller = SyntaxTree.ParseGiveText(Source("Trip.gv"));
        var direct = GiveModule.LinkForBinding(caller, source).Plan;
        var pinned = GiveModule.LinkForBinding(caller, saved).Plan;
        Check(direct.Write() == pinned.Write(), "Source/pin plans differ");
        Console.WriteLine($"Transit {pin}");
        foreach (var (route, plan) in new[] { ("Source", direct), ("Pinned", pinned) })
        {
            Console.WriteLine($"{route}: fixed cost and rides make Div eligible, Mul depends on quantity");
            var ordinary = riders.Select(rider => Ordinary(plan, rider)).ToArray();
            foreach (int workers in new[] { 1, 2 }) Batches(plan, riders, ordinary, workers);
        }
        Console.WriteLine("PASS independent fare batches");
    }
}
