// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using ClrInterop;

namespace AsyncBench;

internal static class Checks
{
    public static async Task Run()
    {
        foreach (var work in Workload.All)
        foreach (var call in new[] { work.Direct, work.Generated })
        {
            await HeldReads(work, call).WaitAsync(TimeSpan.FromSeconds(10));
            if (work.Kind == PathKind.Serial) await RejectFailedPredecessor(call).WaitAsync(TimeSpan.FromSeconds(10));
        }
        Console.WriteLine("PASS results, read and parse counts, overlap, serial ordering and failure");
    }

    private static async Task HeldReads(Workload work, Call call)
    {
        int reads = 0, parses = 0;
        var first = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        int Parse(string json)
        {
            int rate = RateJson.Parse(json);
            Interlocked.Increment(ref parses);
            return rate;
        }

        Task<string> Fetch(int units, CancellationToken token)
        {
            Interlocked.Increment(ref reads);
            if (units == 10)
            {
                firstStarted.SetResult();
                return first.Task;
            }
            if (units != 20 || work.Reads != 2) throw new InvalidOperationException("Unexpected read.");
            if (work.Kind == PathKind.Serial && Volatile.Read(ref parses) != 1)
                throw new InvalidOperationException("Serial second read preceded first parse.");
            secondStarted.SetResult();
            return second.Task;
        }

        var run = call(Parse, Fetch);
        if (work.Reads > 0) await firstStarted.Task;
        if (work.Kind == PathKind.Parallel) await secondStarted.Task;
        // Every admitted provider is still held here, independent of timer precision.
        int expectedPending = work.Kind == PathKind.Serial ? 1 : work.Reads;
        if (reads != expectedPending || (work.Reads > 0 && run.IsCompleted))
            throw new InvalidOperationException($"Wrong pending reads for {work.Kind}.");
        if (work.Reads > 0) first.SetResult(Program.Body(10));
        if (work.Reads == 2)
        {
            await secondStarted.Task;
            if (run.IsCompleted) throw new InvalidOperationException("Second read was ignored.");
            second.SetResult(Program.Body(20));
        }

        if (await run != work.Result || reads != work.Reads || parses != work.Parses)
            throw new InvalidOperationException($"Wrong result or counts for {work.Kind}.");
    }

    private static async Task RejectFailedPredecessor(Call call)
    {
        int reads = 0;
        try
        {
            await call(RateJson.Parse, (_, _) => { Interlocked.Increment(ref reads); return Task.FromResult("{"); });
        }
        catch (InvalidDataException) when (reads == 1) { return; }
        throw new InvalidOperationException("Serial execution must stop on malformed JSON.");
    }
}
