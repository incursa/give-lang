// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;

namespace WorkerChecks;

internal readonly record struct Trip(bool Eligible, int Quantity);
internal readonly record struct Tariff(int Cost, int Rides);
internal readonly record struct Charge(int? Fare, ScalarFailure? Failure, long Divisions, long Hits, long Products);

// The exercise can hold a live batch between calls. Only detached counts
// and values cross this gate. The binding never leaves the lane.
internal sealed class TripPause(int after)
{
    internal readonly TaskCompletionSource<(int Thread, Charge Charge)> Reached =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal readonly TaskCompletionSource Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal void After(int calls, Charge charge, CancellationToken token)
    {
        if (calls != after) return;
        Reached.SetResult((Environment.CurrentManagedThreadId, charge));
        Resume.Task.WaitAsync(TimeSpan.FromSeconds(15), token).GetAwaiter().GetResult();
    }
}

internal sealed class FareLanes(ScalarPlan plan, int workers, int capacity)
    : WorkLanes<Trip, (Tariff Tariff, TripPause? Pause), Charge[]>(workers, capacity)
{
    private readonly Lock observed = new();
    private int created, live, peak, calls;

    internal (int Created, int Live, int Peak, int Calls) Observations
    {
        get { lock (observed) return (created, live, peak, calls); }
    }

    internal Admission TrySubmit(Tariff tariff, ReadOnlySpan<Trip> trips, out Task<Charge[]>? result,
        CancellationToken token = default, TripPause? pause = null)
    {
        if (trips.Length is < 1 or > 64) throw new ArgumentOutOfRangeException(nameof(trips));
        return Submit(trips, (tariff, pause), out result, token);
    }

    protected override Charge[] Execute(int lane, Trip[] trips, (Tariff Tariff, TripPause? Pause) options,
        CancellationToken token)
    {
        var binding = new ScalarBinding(plan, new Dictionary<string, object>
            { ["cost"] = options.Tariff.Cost, ["rides"] = options.Tariff.Rides });
        lock (observed)
        {
            created++;
            peak = Math.Max(peak, ++live);
        }
        try
        {
            var prediction = binding.Inspect();
            var rate = prediction.Single(w => w.Operation == "Div");
            var price = prediction.Single(w => w.Operation == "Mul");
            if (!rate.Eligible || price.Eligible || !rate.ValueFields.SequenceEqual(["cost", "rides"]) ||
                !rate.RequiredFields.SequenceEqual(["cost", "rides", "eligible"]) ||
                prediction.Any(w => w.Executions != 0 || w.Reuses != 0))
                throw new InvalidOperationException("Unexpected fare dependencies or warm binding.");

            var results = new Charge[trips.Length];
            for (int i = 0; i < trips.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                int? fare = null;
                ScalarFailure? failure = null;
                var input = new Dictionary<string, object>
                    { ["eligible"] = trips[i].Eligible, ["quantity"] = trips[i].Quantity };
                try { fare = (int)binding.RunChecked(input); }
                catch (Exception e) when (ScalarRunner.Classify(e) is { } kind) { failure = kind; }
                var work = binding.Inspect();
                var div = work.Single(w => w.Slot == rate.Slot);
                var mul = work.Single(w => w.Slot == price.Slot);
                if (mul.Reuses != 0) throw new InvalidOperationException("Unexpected product reuse.");
                results[i] = new(fare, failure, div.Executions, div.Reuses, mul.Executions);
                lock (observed) calls++;
                options.Pause?.After(i + 1, results[i], token);
            }
            return results;
        }
        finally { lock (observed) live--; }
    }
}
