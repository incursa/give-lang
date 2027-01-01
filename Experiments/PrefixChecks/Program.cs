// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Monad.Runtime;

internal static class Program
{
    private static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    // Fill one more position with a symbol not used in earlier positions.
    private static void Permute(byte[] b, int row, int n, int split, PrefixState state)
    {
        state.Check();
        for (int v = 0; v < n; v++)
        {
            state.Candidates++;
            b[row] = (byte)v;
            int i = 0;
            for (; i < row; i++)
            {
                state.Pairs++;
                if (b[i] == v) break;
            }
            int length = row + 1;
            if (i < row) state.Rejected++;
            else if (length == b.Length) state.Solutions++;
            else if (length == split) state.Enqueue(b, length, split);
            else if (!state.Offer(b, length)) Permute(b, length, n, split, state);
        }
    }

    private static void Counts(int n, int depth, int split, int workers)
    {
        long live = 1, candidates = 0, rejected = 0, pairs = 0, frontier = 0;
        for (int row = 0; row < depth; row++)
        {
            candidates += live * n;
            rejected += live * row;
            // Each rejection ends at its matching symbol. All other
            // candidates compare against every previous symbol.
            pairs += live * (row * (row + 1) / 2 + (n - row) * row);
            live *= Math.Max(0, n - row);
            if (row + 1 == split && split < depth) frontier = live;
        }
        using var trace = TraversalTrace.Begin(65536);
        var report = PrefixExecution.Run(n, depth, split, workers, default, Permute);
        Require(report.Solutions == live && report.Candidates == candidates && report.Rejected == rejected &&
            report.Pairs == pairs && report.Frontier == frontier && report.MapThreads <= workers,
            $"Permutation counts changed at n={n} depth={depth} split={split}");
        var capture = trace.Snapshot();
        var events = capture.Events.OrderBy(e => e.Ordinal).ToArray();
        Require(!capture.Truncated && events.Sum(e => e.Count) == candidates &&
            events.Length >= 1 + frontier, "Missing subtree evidence");
        for (int i = 0; i < events.Length; ++i)
        {
            var e = events[i];
            Require(e.Ordinal == i && e.Bytes == depth && e.StartNs <= e.EndNs && e.Kind == "subtree",
                "Invalid trace interval or task identity");
            Require(i == 0 ? e.Offset == -1 && e.Length == 0 :
                i <= frontier ? e.Offset == 0 && e.Length == split :
                e.Offset > 0 && e.Offset < i && e.Length > events[e.Offset].Length && e.Length <= split + 2 && e.Length < depth,
                "Invalid parent lineage");
        }
    }

    private enum Exit { Success, Cancel, Fault }

    // Exactly one fixed prefix. The parent and its donated child must both
    // enter before either can complete. No elapsed duration proves overlap.
    private static TraversalCapture Gate(Exit exit)
    {
        using var cancel = new CancellationTokenSource();
        using var both = new CountdownEvent(2);
        using var trace = TraversalTrace.Begin();
        int drained = 0;
        var first = new IOException("parent");
        void Visit(byte[] b, int row, int n, int split, PrefixState state)
        {
            state.Candidates++;
            if (row == 0)
            {
                state.Enqueue(b, 1, split);
                return;
            }
            try
            {
                if (row == 1)
                {
                    Require(!state.Offer(b, 4), "Admitted a deep microtask");
                    b[1] = 1;
                    Require(state.Offer(b, 2), "No handoff with a free lane");
                    b[1] = 99;
                }
                both.Signal();
                Require(both.Wait(TimeSpan.FromSeconds(10)), "No second lane");
                if (row == 2) Require(b[1] == 1, "Parent overwrote child storage");
                if (exit == Exit.Cancel) { cancel.Cancel(); state.Check(); }
                if (exit == Exit.Fault) throw row == 1 ? first : new IOException("child");
                state.Solutions++;
            }
            finally { Interlocked.Increment(ref drained); }
        }

        try
        {
            var result = PrefixExecution.Run(2, 6, 1, 4, cancel.Token, Visit);
            Require(exit == Exit.Success && result is { Solutions: 2, Candidates: 3, Frontier: 1, MapThreads: 2 },
                "Wrong successful handoff");
        }
        catch (IOException error) when (exit == Exit.Fault && ReferenceEquals(error, first)) { }
        catch (OperationCanceledException error) when (exit == Exit.Cancel && error.CancellationToken == cancel.Token) { }
        Require(drained == 2, "Returned before the other traversal stopped");
        return trace.Snapshot();
    }

    private static void NoDonation(int workers)
    {
        var result = PrefixExecution.Run(2, 4, 1, workers, default, (b, row, _, split, state) =>
        {
            if (row == 0) state.Enqueue(b, 1, split);
            else Require(!state.Offer(b, 2), "Unexpected extra team");
        });
        Require(result.MapThreads == 1, "Expected serial map");
    }

    private static void Exercise()
    {
        using var budget = CpuExecution.Limit(2);
        NoDonation(4);
        Counts(5, 5, 2, 2);
        using (PrefixExecution.Redistribute())
        {
            NoDonation(1);
            using (CpuExecution.Limit(1)) NoDonation(4);
            CollectionExecution.Map(new[] { 1 }, i => { NoDonation(4); return i; }, 2);
            using (PrefixExecution.Redistribute()) Gate(Exit.Cancel);
            Gate(Exit.Fault);
            var trace = Gate(Exit.Success);
            for (int n = 1; n <= 6; ++n)
            for (int depth = 1; depth <= 7; ++depth)
            for (int split = 1; split <= 4; ++split)
                Counts(n, depth, split, 2);
            Console.WriteLine(JsonSerializer.Serialize(new { permutationCases = 168, trace },
                new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        }
        NoDonation(4);
    }

    public static Task Main() => Task.Run(Exercise).WaitAsync(TimeSpan.FromSeconds(30));
}
