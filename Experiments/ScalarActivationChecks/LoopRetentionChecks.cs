// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.MapExecution;

internal static partial class BlockLifetimeChecks
{
    private static void DynamicWindows()
    {
        // Adjacent rows have different widths. Neither bound is a
        // literal and evaluating the bound ahead of demand is unsafe.
        var subject = new Subject("""
            var total=0;
            var count=0;
            for(var row=0;row<n;row++){
                for(var bit=0;bit<n/16+(row&1);bit++){
                    total+=(row+bit)&7;
                    count+=bit+1;
                }
            }
            return total+count;
            """);
        // The stop decision is cheap. The traversal is first demanded
        // when a consumer asks for fields after the break.
        var delayed = new Subject("""
            var total=0;
            var count=0;
            for(var row=0;row<n+1;row++){
                for(var bit=0;bit<n/16+(row&1);bit++){
                    total+=(row+bit)&7;
                    count+=bit+1;
                }
                if(row+1==n){break;}
            }
            return total+count;
            """);
        // A literal batch count says nothing about the amount of work
        // in the leaf loop. Each row here visits every bit of one word.
        var nested = new Subject("""
            var total=0;
            var count=0;
            for(var row=0;row<n;row++){
                for(var batch=0;batch<2;batch++){
                    for(var bit=0;bit<n/32;bit++){
                        var index=batch*32+bit;
                        total+=(row+index)&7;
                        count+=index+1;
                    }
                }
            }
            return total+count;
            """);
        const int rows = 1024;
        int visits = rows, expected = 0;
        for (int row = 0; row < rows; row++)
            for (int bit = 0; bit < rows / 16 + (row & 1); bit++)
            {
                visits++;
                expected += ((row + bit) & 7) + bit + 1;
            }

        foreach (string mode in new[] { "scalar", "checked", "prepared" })
        {
            Probe(nested, "two batches", 67 * rows, (8 * 28 + 64 * 65 / 2) * rows);
            Probe(subject, "complete", visits, expected);
            Probe(delayed, "after break", visits, expected);
            Probe(subject, "limited", visits - 1, "limited");
            Probe(subject, "canceled", visits, "canceled");
            Probe(subject, "fresh", visits, expected);

            void Probe(Subject program, string outcome, int quota, object result)
            {
                using var stop = new CancellationTokenSource();
                var options = new IterationOptions(quota);
                var entry = mode == "scalar" ? null :
                    new EntryRunner.ComponentExecution(mode == "checked", stop.Token, options, null);
                var session = entry?.Session ?? new IterationSession(stop.Token, options);
                var windows = new List<WeakReference>();
                long growth = 0, baseline = GC.GetTotalMemory(true);
                int peak = 0;
                session.Windows.Opened = handle =>
                {
                    windows.Add(handle);
                    if (outcome == "canceled" && windows.Count == 4) stop.Cancel();
                    // A cheap stop can finish all rows before the
                    // first inner field is requested. Sample both passes.
                    if (windows.Count is not (4 or 8 or 16 or 24 or 32 or 64 or
                        rows + 4 or rows + 32 or 2 * rows + 4)) return;
                    growth = Math.Max(growth, GC.GetTotalMemory(true) - baseline);
                    peak = Math.Max(peak, windows.Count(w => w.IsAlive));
                };

                string label = $"{mode} variable widths, {outcome}";
                object answer;
                try
                {
                    answer = entry == null ? ScalarRunner.RunWithProof(program.Plan, rows, null, session)
                        : entry.Invoke(program.Runner, [rows]);
                }
                catch (IterationLimitException error) when (error.Limit == quota) { answer = "limited"; }
                catch (OperationCanceledException error) when (error.CancellationToken == stop.Token) { answer = "canceled"; }
                Check(answer.Equals(result), label + " result");
                Check(windows.Count >= 4 && peak is > 0 and <= RecentVisits.Limit, label + " active windows");
                if (outcome is "complete" or "two batches" or "after break")
                    Console.WriteLine($"{label}: {windows.Count} opened, {peak} live in samples, {growth} bytes growth");
                Check(growth < 8 * 1024 * 1024, $"{label} retained {growth} bytes");

                // Keep the session and its cache alive. No settled or
                // interrupted visit graph should survive the invocation.
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
                Check(windows.All(w => !w.IsAlive), label + " kept a window after return");
                GC.KeepAlive(session);
            }
        }
    }
}
