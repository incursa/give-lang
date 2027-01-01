// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// An observer forces the ordinary work stack. Compare it with the bounded
// history, including every nested iteration and call charged to the user.
internal static class ConditionalWindowChecks
{
    private const string Program = """
        namespace Shop;

        private int Increase(int price, int amount) {
            var answer = price;
            for (var j=0;j<amount;j++) { answer++; }
            return answer;
        }

        public int Parts(int n, int target, int fail, int mode) {
            var stock = Append(int[](), 0);
            var price = Append(int[](), 10);
            for (var i=-3;i<n;i++) {
                if (i < 0) { continue; }
                var fresh = Increase(stock[0],1);
                stock = ReplaceAt(stock,0,fresh);
                var cost = if (i == fail) { 1/(i-fail) } else { fresh & 1 };
                price = ReplaceAt(price,0,Increase(price[0],2)+cost);
                if (stock[0] >= target) { break; }
            }
            if (mode == 0) { return stock[0]; }
            if (mode == 1) { return price[0]+stock[0]; }
            if (mode == 2) { return stock[0]+price[0]; }
            return Recover(price[0], -1);
        }

        public int Track(int n, int target, int fault, int mode) {
            var first = 1;
            var second = 2;
            var previous = 0;
            for (var i=0;i<n;i++) {
                previous = first;
                first = second;
                second = previous + 2;
                if (i == fault && 1 / (i - fault) != 0) { break; }
                if (i >= target) { break; }
            }
            if (mode == 1) { return first; }
            return second;
        }

        public int StopAtStart(int start, int end) {
            var old = start;
            var width = 0;
            for (var j=start;j<end;j++) {
                old = j;
                width = end-j;
                if (j == start) { break; }
            }
            return old;
        }
        """;

    public static void Run()
    {
        var package = new GivePackage([new SourceText(Program, "Shop.gv")]);
        int count = 0;
        foreach (var model in new[] { package.Model, GiveSpecialization.Apply(package.Model) })
        foreach (string name in new[] { "Shop.Parts", "Shop.Track", "Shop.StopAtStart" })
        {
            var one = EntryPackage.Read(new EntryPackage(model.Definitions, [name]).Write());
            var link = one.Link([name], [])[name];
            var emitted = CompiledColumns.Compile(one);
            var runners = new Dictionary<int, EntryRunner>();
            object Call(int[] input, int engine, int calls, IterationOptions bounds)
            {
                try
                {
                    if (engine == 2) return emitted.Run(input, iterations: bounds, callLimit: calls);
                    if (!runners.TryGetValue(calls, out var reader))
                        runners[calls] = reader = new EntryRunner(link, (_, _) => throw new Exception(), null, 65536, calls);
                    object[] args = [.. input.Cast<object>()];
                    return engine == 0 ? reader.RunChecked(args, default, bounds) : reader.Run(args, default, bounds);
                }
                catch (EntryCallLimitException) { return "calls"; }
                catch (IterationLimitException) { return "visits"; }
                catch (DivideByZeroException) { return "division"; }
            }

            void Check(int[] input, object expected, int calls, int visits, bool limits=false)
            {
                long observed = 0;
                void Compare(int engine, object actual, object want)
                {
                    if (!want.Equals(actual))
                        throw new Exception($"{name} {string.Join(",", input)} engine {engine} got {actual}, expected {want}");
                    count++;
                }
                Compare(-1, Call(input,0,calls,new(visits, e =>
                {
                    if (e.Phase == IterationPhase.Visit) observed++;
                })),expected);
                Compare(-1, observed, (long)visits);
                for (int engine=0;engine<3;engine++)
                {
                    Compare(engine, Call(input,engine,calls,new(visits)),expected);
                    if (!limits) continue;
                    if (visits > 0) Compare(engine, Call(input,engine,calls,new(visits-1)), "visits");
                    if (calls > 0) Compare(engine, Call(input,engine,calls-1,new(visits)), "calls");
                }
            }

            switch (name)
            {
                case "Shop.Parts":
                    foreach (int n in new[] { 0, 1020, 1021, 1541, 2091 })
                    foreach (int target in new[] { 1, 253, 1022, 1792, 4096 })
                    {
                        int used = Math.Min(n,target);
                        int second = 10 + used * 2 + (used+1)/2;
                        Check([n,target,0,0],used,used,used*2+3);
                        Check([n,target,used,1],used+second,used*2,used*4+3,n==2091);
                        Check([n,target,used,2],used+second,used*2,used*4+3);
                    }
                    // Both failures lie behind a projection. Reading the
                    // second field later reuses all previous Increase calls.
                    foreach (int i in new[] { 0, 252, 253, 1020, 1520, 1998 })
                    {
                        Check([4000,1999,i,0],1999,1999,4001,true);
                        // Each strict update requests its new item as well
                        // as the old column. Once the old price fails, later
                        // Increase calls fail on their seed before any visit.
                        int called = 2 * 1999;
                        int visited = 4001 + 2 * (i + 1);
                        Check([4000,1999,i,1],"division",called,visited,true);
                        Check([4000,1999,i,3],-1,called,visited,true);
                    }
                    break;
                case "Shop.Track":
                    foreach (int end in new[] { 0, 1, 255, 256, 1023, 1795, 2000 })
                    {
                        int steps = Math.Min(2000, end+1);
                        Check([2000,end,steps,1],steps+1,0,steps,true);
                        Check([2000,end,steps,2],steps+2,0,steps);
                        Check([2000,end,steps-1,1],"division",0,steps,true);
                    }
                    break;
                default:
                    Check([int.MinValue,int.MaxValue],int.MinValue,0,1,true);
                    Check([int.MaxValue-2001,int.MaxValue],int.MaxValue-2001,0,1,true);
                    break;
            }
        }
        Console.WriteLine($"PASS {count} conditional loop, early exit, dormant failure and quota checks");
    }
}
