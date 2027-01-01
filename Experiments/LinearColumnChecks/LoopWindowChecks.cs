// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class LoopWindowChecks
{
    // Advance is called once for a charge even if the two columns need it.
    // The range starts below zero and ends one past the last update.
    private const string Source = """
        namespace Stockroom;
        private int Advance(int initial, int units) {
            var total = initial;
            for (var j = 0; j < units; j++) { total = total + 1; }
            return total;
        }
        public int Inventory(int end, int which, int fail) {
            var one = Append(int[](), 0);
            var two = Append(int[](), 10);
            for (var i = -7; i < end; i++) {
                var next = Advance(one[0], 1);
                one = ReplaceAt(one, 0, next);
                var extra = if (i == fail) { 1 / (i - fail) } else { next & 1 };
                two = ReplaceAt(two, 0, Advance(two[0], 2) + extra);
            }
            if (which == 0) { return one[0]; }
            if (which == 1) { return two[0] + one[0]; }
            if (which == 2) { return one[0] + two[0]; }
            return Recover(two[0], one[0]);
        }
        public int Capture(int n,int mode,int seed) {
            var price = Advance(seed,3);
            var rows = Append(int[](),0);
            var costs = Append(int[](),7);
            for(var i=0;i<n;i++) {
                var next = Advance(rows[0],1);
                rows = ReplaceAt(rows,0,next);
                costs = ReplaceAt(costs,0,costs[0]+(if(i==0){price}else{next & 1}));
            }
            if(mode==0){return rows[0];}
            return rows[0]+Recover(costs[0],-1);
        }
        """;

    internal static void Run()
    {
        int checks = 0;
        var app = new GivePackage([new SourceText(Source, "Stockroom.gv")]);
        const string name = "Stockroom.Inventory";
        foreach (var model in new[] { app.Model, GiveSpecialization.Apply(app.Model) })
        {
            var one = EntryPackage.Read(new EntryPackage(model.Definitions, [name]).Write());
            var solution = one.Link([name], [])[name];
            var emitted = CompiledColumns.Compile(one);
            var runners = new Dictionary<int, EntryRunner>();
            object Run(string method, int length, int which, int fail, int limit, long iterations,
                Action<IterationEvent>? observer = null)
            {
                int end = length - 7;
                var options = new IterationOptions(iterations, observer);
                try
                {
                    if (method == "emitted")
                        return emitted.Run([end, which, fail], iterations: options, callLimit: limit);
                    if (!runners.TryGetValue(limit, out var runner))
                        runners[limit] = runner = new EntryRunner(solution, (_, _) => throw new Exception(), null, 65536, limit);
                    return method == "checked" ? runner.RunChecked([end, which, fail], default, options) :
                        runner.Run([end, which, fail], default, options);
                }
                catch (EntryCallLimitException) { return "calls"; }
                catch (IterationLimitException) { return "visits"; }
                catch (DivideByZeroException) { return "divided"; }
            }
            foreach (var method in new[] { "checked", "prepared", "emitted" })
            {
                void Match(int n, int which, int fail, int calls, long limit, object expected)
                {
                    object answer = Run(method, n, which, fail, calls, limit);
                    if (!expected.Equals(answer))
                        throw new Exception($"{method}: {n}/{which}/{fail} at {calls} calls, {limit} visits gave {answer}, expected {expected}");
                    checks++;
                }
                foreach (int n in new[] { 0, 24, 4095, 4096, 5149 })
                {
                    int two = 10 + 2 * n + (n + 1) / 2;
                    Match(n, 0, -7, n, 2 * n, n);
                    Match(n, 1, n, 2 * n, 4 * n, n + two);
                    Match(n, 2, n, 2 * n, 4 * n, n + two);
                    Match(n, 3, n, 2 * n, 4 * n, two);
                }

                const int count = 5149;
                foreach (int position in new[] { -7, 0, 1017, count - 8 })
                {
                    Match(count, 0, position, count, 2 * count, count);
                    Match(count, 2, position, 2 * count, 4 * count, "divided");
                    Match(count, 3, position, 2 * count, 4 * count, count);
                }
                Match(count, 0, count, count - 1, 4 * count, "calls");
                Match(count, 1, count, 2 * count - 1, 4 * count, "calls");
                Match(count, 1, count, 2 * count, 4 * count - 1, "visits");
                Match(count, 3, count, 0, count - 1, "visits");
                Match(count, 3, count, 0, count, "calls");

                // A real observer takes the ordinary path, independently
                // confirming the exact cost and the dormant second field.
                long paid = 0;
                var result = Run(method, count, 0, 0, count, 2 * count,
                    e => { if (e.Phase == IterationPhase.Visit) paid++; });
                if (!result.Equals(count) || paid != 2 * count) throw new Exception("Observed calls and visits");
                checks++;
            }
        }
        // The first visit can demand an outer call only when a later
        // projection asks for costs. Rebuilding older windows must neither
        // charge it again nor fold its cost into a window's private ledger.
        const int nRows = 6193;
        const string capture = "Stockroom.Capture";
        var copy = EntryPackage.Read(new EntryPackage(app.Model.Definitions, [capture]).Write());
        var link = copy.Link([capture], [])[capture];
        var cil = CompiledColumns.Compile(copy);
        foreach (int mode in new[] { 0, 1 })
        {
            int limit = nRows + mode;
            long visits = 2L * nRows + 3 * mode;
            var runner = new EntryRunner(link, (_,_) => throw new Exception(), null, 65536, limit);
            foreach (int seed in new[] { 2, int.MaxValue })
            {
                int expected = mode == 0 ? nRows : seed == int.MaxValue ? nRows-1 :
                    nRows + 7 + seed + 3 + nRows / 2;
                var options = new IterationOptions(visits);
                foreach (var actual in new[] { runner.RunChecked([nRows,mode,seed],default,options),
                    runner.Run([nRows,mode,seed],default,options),
                    cil.Run([nRows,mode,seed],iterations: options, callLimit: limit) })
                {
                    if (!actual.Equals(expected))
                        throw new Exception($"Capture {mode}/{seed} produced {actual} instead of {expected}");
                    checks++;
                }
            }
        }
        Console.WriteLine($"PASS {checks} delayed loop field, recovery, sharing and exact quota checks");
    }
}
