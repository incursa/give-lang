// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.MapExecution;

internal static partial class BlockLifetimeChecks
{
    private static void NestedLoops()
    {
        // The caller reads both fields after the last row. Each inner loop
        // must capture its own row and charge its visits only once.
        static Subject Sums(int width) => new($$"""
            var sum=0;
            var hits=0;
            for(var row=0;row<n;row++){
                for(var bit=0;bit<{{width}};bit++){
                    sum+=(row+bit)&7;
                    hits+=bit+1;
                }
            }
            return sum+hits;
            """);
        var sums = Sums(3);
        static int Sum(int n, int width = 3)
        {
            int result = 0;
            for (int row = 0; row < n; row++)
                for (int bit = 0; bit < width; bit++)
                    result += ((row + bit) & 7) + bit + 1;
            return result;
        }

        // A later value can replace an entire inner loop. Even the selected
        // loop has a failing intermediate that no later visit asks for.
        var last = new Subject("""
            var price=7;
            var units=0;
            for(var row=0;row<n;row++){
                for(var item=0;item<3;item++){
                    price=if(item==0){1/item}else{row+item};
                    units++;
                }
            }
            return if(n==1){units}else{price};
            """);
        foreach (int n in new[] { -2, 0, 1, 3, 17 })
        {
            VerifyVisits(sums, n, 4 * Math.Max(n, 0), Sum(n), observe: true);
            VerifyVisits(last, n, n <= 0 ? 0 : n + 3, n switch { <= 0 => 7, 1 => 3, _ => n + 1 }, observe: true);
        }

        foreach (int n in new[] { 1023, 1024, 2049 })
        {
            VerifyVisits(sums, n, 4 * n, Sum(n));
            VerifyVisits(last, n, n + 3, n + 1);
        }

        // The price fails on the first row, after the outer loop has
        // stopped. Recover asks for the other field of the same visits.
        var recovered = new Subject("""
            var price=0;
            var units=0;
            for(var row=-7;row<n;row++){
                for(var item=0;item<3;item++){
                    price+=1/(row+7);
                    units+=item+1;
                    if(item==1){break;}
                }
                if(row==n-2){break;}
            }
            return Recover(price,units);
            """);
        VerifyVisits(recovered, 1327, 3999, 3999, observe: true);

        // An empty inner traversal forwards its seed. Its capture can fail
        // and no inner visit is owed, even across multiple full windows.
        var empty = new Subject("""
            var sum=7;
            var hits=0;
            var rate=12/(n-n);
            for(var row=0;row<n;row++){
                for(var item=2;item<1;item++){
                    sum+=rate;
                    hits++;
                }
            }
            return sum+hits;
            """);
        VerifyVisits(empty, 1327, 1327, 7);

        // A failing projection still belongs to its original visit. The
        // last row cannot mask a failure in a demanded chain of additions.
        var faulted = new Subject("""
            var price=0;
            var units=0;
            for(var row=0;row<n;row++){
                for(var item=0;item<3;item++){
                    price+=1/(row-2);
                    units++;
                }
            }
            return price+units;
            """);
        VerifyVisits(faulted, 1327, 4 * 1327, ScalarFailure.DivisionByZero, observe: true);

        // The leading dependency passes through two signed ranges. Each
        // outer visit owes four inner visits and eight innermost visits.
        var ranges = new Subject("""
            var sum=0;
            var hits=0;
            for(var row=0;row<n;row++){
                for(var item=-2;item<2;item++){
                    for(var k=1;k<3;k++){
                        sum+=(row+item+k)&7;
                        hits+=k;
                    }
                }
            }
            return sum+hits;
            """);
        int total = 0;
        for (int i = 0; i < 1327; i++)
            for (int j = -2; j < 2; j++)
                for (int k = 1; k < 3; k++) total += ((i + j + k) & 7) + k;
        VerifyVisits(ranges, 1327, 13 * 1327, total);

        // Neither a changing bound nor a rotation justifies following
        // the same field through every inner visit.
        var rotated = new Subject("""
            var left=0;
            var right=1;
            for(var row=0;row<n;row++){
                for(var item=0;item<(row&3);item++){
                    var saved=left;
                    left=right+1;
                    right=saved+2;
                }
            }
            return 2*left+right;
            """);
        int left = 0, right = 1, inner = 0;
        for (int i = 0; i < 1327; i++)
            for (int j = 0; j < (i & 3); j++)
            {
                (left, right) = (right + 1, left + 2);
                inner++;
            }
        VerifyVisits(rotated, 1327, 1327 + inner, 2 * left + right, observe: true);

        // Both counts end in a full window. Asking for only the final
        // price must not allocate a chain of suspended rows for the prefix.
        foreach (var (mode, run) in last.Runs)
        {
            if (mode.StartsWith("async", StringComparison.Ordinal)) continue;
            long Allocated(int n)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                object answer = run(n, default, new(n + 3));
                long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                Check(answer.Equals(n + 1), mode + " final price");
                return bytes;
            }
            _ = Allocated(4096);
            long shortRun = Allocated(4096), longRun = Allocated(32768);
            Check(longRun <= shortRun + 256 * 1024,
                $"{mode} allocated {shortRun} then {longRun} bytes for one late nested update");
            Console.WriteLine($"{mode} final price allocated {shortRun} / {longRun} bytes for 4096 / 32768 rows");
        }

        const int rows = 8192;
        VerifyLiveWindows(sums, rows, 3, Sum(rows));
        // A bitset word carries 64 inner visits. Four windows should
        // still have a small live set when each row contains more work.
        VerifyLiveWindows(Sums(64), 1024, 64, Sum(1024, 64));
        VerifyCanceledReplay(sums, rows, Sum(rows));
    }

    private static void VerifyLiveWindows(Subject subject, int rows, int width, int expected)
    {
        var loop = subject.Loop;
        var step = subject.Plan.Functions[Monad.Computation.Iteration.StepName(loop.Name)!];
        var plan = LoopCheckpoints.Analyze(loop, step, subject.Plan.Functions);
        int chunks = (rows + plan.Width - 1) / plan.Width;
        var budget = new IterationOptions((1L + width) * rows);
        var scalar = new IterationSession(default, budget);
        Measure("scalar", scalar, () => ScalarRunner.RunWithProof(subject.Plan, rows, null, scalar));
        foreach (bool reference in new[] { true, false })
        {
            var entry = new EntryRunner.ComponentExecution(reference, default, budget, null);
            Measure(reference ? "checked" : "prepared", entry.Session, () => entry.Invoke(subject.Runner, [rows]));
        }

        void Measure(string name, IterationSession session, Func<object> run)
        {
            // Hold weak handles only. Sample while requests for earlier rows
            // are suspended and again as the second field revisits the rows.
            var windows = new List<WeakReference>();
            int peak = 0;
            long baseline = GC.GetTotalMemory(true), growth = 0;
            session.Windows.Opened = handle =>
            {
                windows.Add(handle);
                if (windows.Count is not (4 or 8 or 32 or 64)) return;
                growth = Math.Max(growth, GC.GetTotalMemory(true) - baseline);
                peak = Math.Max(peak, windows.Count(w => w.IsAlive));
            };
            Check(run().Equals(expected), name + " reconstructed nested sum");
            // The first projection can go directly to the preceding sum.
            // Even if every later request has to rebuild on both the way
            // down and the way up, neither traversal should start again.
            Check(windows.Count >= chunks && windows.Count <= 3 * chunks &&
                peak is > 0 and <= RecentVisits.Limit && growth < 8 * 1024 * 1024,
                $"{name} {rows} x {width} kept {peak} of {windows.Count} nested windows alive, {growth} bytes growth");
            Console.WriteLine($"{name} {rows} x {width}: {windows.Count} windows opened, {peak} live at most in samples, {growth} bytes growth");
        }
    }

    private static void VerifyCanceledReplay(Subject subject, int rows, int expected)
    {
        foreach (string mode in new[] { "scalar", "checked", "prepared" })
        {
            using var stop = new CancellationTokenSource();
            var budget = new IterationOptions(4L * rows);
            int opened = 0;
            object Run(CancellationToken token)
            {
                var entry = new EntryRunner.ComponentExecution(mode == "checked", token, budget, null);
                if (token.CanBeCanceled)
                    entry.Session.Windows.Opened = _ =>
                    {
                        // The second field must reopen a discarded window.
                        if (++opened == rows / LoopCheckpoints.StepWidth + 1) stop.Cancel();
                    };
                return mode == "scalar" ? ScalarRunner.RunWithProof(subject.Plan, rows, null, entry.Session)
                    : entry.Invoke(subject.Runner, [rows]);
            }
            bool canceled = false;
            try { Run(stop.Token); }
            catch (OperationCanceledException ex) { canceled = ex.CancellationToken == stop.Token; }
            Check(canceled && Run(default).Equals(expected), mode + " cancellation during nested replay and fresh run");
        }
    }

    private static void VerifyVisits(Subject subject, int n, int visits, object answer, bool observe = false)
    {
        foreach (var (mode, run) in subject.Runs)
        {
            int seen = 0;
            var options = new IterationOptions(visits, observe ? e =>
            {
                if (e.Phase == IterationPhase.Visit) seen++;
            } : null);
            object actual = Outcome(() => (int)run(n, default, options));
            Check(actual.Equals(answer), $"{mode} nested result at {n}, expected {answer}, got {actual}");
            if (observe)
            {
                Check(seen == visits, $"{mode} nested visits {seen} at {n}");
                Check(Outcome(() => (int)run(n, default, new(visits))).Equals(answer), $"{mode} unobserved result at {n}");
            }
            if (visits == 0) continue;
            bool limited = false;
            try { run(n, default, new(visits - 1)); }
            catch (IterationLimitException error) { limited = error.Limit == visits - 1; }
            Check(limited, $"{mode} missed nested visit limit at {n}");
        }
    }
}
