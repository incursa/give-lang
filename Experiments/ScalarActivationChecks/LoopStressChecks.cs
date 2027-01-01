// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.MapExecution;

internal static partial class BlockLifetimeChecks
{
    internal static void Stress()
    {
        int start = checks;
        NestedStops();
        PendingReads().GetAwaiter().GetResult();
        PendingQuota().GetAwaiter().GetResult();
        DeferredEdges();
        DynamicWindows();
        Console.WriteLine($"PASS {checks - start} nested settlement and lifetime checks");
    }

    // Each stop test needs the inner count before the enclosing visit
    // can finish. The price remains pending until after the last row.
    private static void NestedStops()
    {
        var subject = new Subject("""
            var price=0;
            var units=0;
            for(var row=0;row<n;row++){
                for(var bin=0;bin<2;bin++){
                    for(var item=0;item<3;item++){
                        price+=row+bin+item;
                        units++;
                    }
                    if(units<0){break;}
                }
                if(units<0){break;}
            }
            return Recover(price,0)+units;
            """);
        const int rows = 17;
        const int visits = 9 * rows;
        const int expected = 3 * rows * (rows - 1) + 15 * rows;
        foreach (var (mode, run) in subject.Runs)
        {
            foreach (int cut in new[] { 0, 1, 2, 3, 4, 5, 6, 8, 9, 10, 11, visits - 1 })
            {
                StopAt(cut, true);
                StopAt(cut, false);
            }
            // A host observer can throw an otherwise recoverable error.
            // A recovery expression must not turn that error into a value.
            foreach (var phase in new[] { IterationPhase.Visit, IterationPhase.Close })
            {
                var events = new List<IterationEvent>();
                var failure = new DivideByZeroException("host observation");
                bool raised = false, caught = false;
                try
                {
                    run(rows, default, new(visits, e =>
                    {
                        events.Add(e);
                        if (!raised && e.Phase == phase && e.ExactCount == 3)
                        {
                            raised = true;
                            throw failure;
                        }
                    }));
                }
                catch (DivideByZeroException error) { caught = ReferenceEquals(error, failure); }
                Check(raised && caught, $"{mode} recovered observer {phase}");
                CheckRelease(events, $"{mode} observer {phase}");
            }
            Check(run(rows, default, new(visits)).Equals(expected), mode + " fresh run after stops");

            void StopAt(int cut, bool cancel)
            {
                using var stop = new CancellationTokenSource();
                var trace = new List<IterationEvent>();
                int seen = 0;
                var options = new IterationOptions(cancel ? visits : cut, e =>
                {
                    trace.Add(e);
                    if (e.Phase == IterationPhase.Visit && ++seen == cut && cancel) stop.Cancel();
                });
                if (cancel && cut == 0) stop.Cancel();
                bool stopped = false;
                try { run(rows, stop.Token, options); }
                catch (OperationCanceledException error) when (cancel)
                {
                    stopped = error.CancellationToken == stop.Token;
                }
                catch (IterationLimitException error) when (!cancel)
                {
                    stopped = error.Limit == cut;
                }
                string label = $"{mode} {(cancel ? "cancel" : "limit")} at {cut}";
                Check(stopped && seen == cut && (cancel && cut == 0 ? trace.Count == 0 : trace.Count > 0), label);
                CheckRelease(trace, label);
            }
        }
    }

    private static void DeferredEdges()
    {
        // A suffix of empty iterations forwards the overwritten field.
        // Its first row has a failing bound. It is demanded only when
        // there is no later price and the caller asks for the count.
        var replace = new Subject("""
            var price=7;
            var count=0;
            for(var row=0;row<n;row++){
                for(var item=0;item<5/row;item++){
                    price=10*row+item;
                    count++;
                }
            }
            return if(n==1){count}else{price};
            """);
        VerifyVisits(replace, 0, 0, 7, observe: true);
        VerifyVisits(replace, 1, 1, ScalarFailure.DivisionByZero, observe: true);
        foreach (int n in new[] { 2, 4, 5, 6, 1023, 1024, 4099 })
        {
            int row = Math.Min(5, n - 1), items = 5 / row;
            VerifyVisits(replace, n, n + items, 10 * row + items - 1, observe: true);
        }

        // Vary both the signed range and the inner length. The stop
        // needs count immediately, while sum can cross several windows.
        var stop = new Subject("""
            var sum=0;
            var count=0;
            for(var i=-3;i<n;i++){
                for(var j=0;j<1+(i&3);j++){
                    sum+=(i+j)&7;
                    count++;
                    if(j==1){break;}
                }
                if(count>=n){break;}
            }
            return sum+count;
            """);
        foreach (int n in new[] { -4, -2, 1, 3, 15, 255, 256, 257, 1025, 2053 })
        {
            int sum = 0, count = 0, visits = 0;
            for (int i = -3; i < n; i++)
            {
                visits++;
                for (int j = 0; j < 1 + (i & 3); j++)
                {
                    sum += (i + j) & 7;
                    count++;
                    if (j == 1) break;
                }
                if (count >= n) break;
            }
            VerifyVisits(stop, n, visits + count, sum + count, observe: true);
        }

        // Even with a literal bound the first edge changes fields.
        var rotate = new Subject("""
            var left=0;
            var right=1;
            for(var i=0;i<n;i++){
                for(var j=0;j<3;j++){
                    var old=left;
                    left=right+1;
                    right=old+2;
                }
            }
            return 2*left+right;
            """);
        foreach (int n in new[] { 1024, 1025, 2051 })
        {
            int left = 0, right = 1;
            for (int i = 0; i < 3 * n; i++) (left, right) = (right + 1, left + 2);
            VerifyVisits(rotate, n, 4 * n, 2 * left + right);
        }
    }

    private static void CheckRelease(List<IterationEvent> events, string label)
    {
        var scopes = new Stack<(string Step, long Visits)>();
        foreach (var e in events)
        {
            if (e.Phase == IterationPhase.Open)
            {
                scopes.Push((e.Step, 0));
                continue;
            }
            if (!scopes.TryPop(out var scope) || scope.Step != e.Step)
                throw new Exception($"{label} expected {scope.Step}, got {e.Step} {e.Phase}");
            long visits = scope.Visits;
            if (e.Phase == IterationPhase.Visit) scopes.Push((e.Step, ++visits));
            if (e.ExactVisits != visits) throw new Exception($"{label} wrong visit count for {e.Step}");
        }
        Check(scopes.Count == 0, label + " unfinished loop");
    }
}
