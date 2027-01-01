// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.MapExecution;

internal static partial class BlockLifetimeChecks
{
    private static void DeferredFieldReplay()
    {
        // Only the first output needs the inner traversal. A request for
        // another total can return to an evicted window much later.
        var subject = new Subject("""
            var cost=0;
            var starts=0;
            var limits=0;
            var marks=0;
            for(var i=0;i<n;i++){
                var weight=0;
                var count=0;
                for(var k=0;k<32;k++){
                    weight+=(i+k)&7;
                    count++;
                }
                cost+=weight+count;
                starts+=i&1;
                limits+=i&3;
                marks+=i&7;
            }
            return if(n==511){cost}else{cost+starts+limits+marks};
            """);
        const int rows = 512, perRow = 4 * 28 + 32;
        const int total = rows * perRow + rows / 8 * (4 + 12 + 28);
        VerifyVisits(subject, rows, 33 * rows, total, observe: true);
        foreach (var (mode, run) in subject.Runs)
        {
            if (mode.StartsWith("async", StringComparison.Ordinal)) continue;
            long Allocated(int n, int expected)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                object value = run(n, default, new());
                long used = GC.GetAllocatedBytesForCurrentThread() - before;
                Check(value.Equals(expected), mode + " late projection value");
                return used;
            }
            _ = Allocated(rows, total);
            long single = Allocated(511, 511 * perRow);
            long all = Allocated(rows, total);
            Console.WriteLine($"{mode} one / four fields: {single} / {all} bytes");
            Check(all < 2 * single, mode + " repeated the first traversal for unrelated fields");
        }

        // A stopped window can be shorter than its tentative range. If
        // reconstruction goes one row too far it forces division by zero.
        var stopped = new Subject("""
            var cost=0;
            var count=0;
            for(var i=0;i<n+512;i++){
                cost+=1/(n-i);
                count++;
                if(i==n-1){break;}
            }
            return cost+count;
            """);
        foreach (int n in new[] { 1280, 1281, 1379 })
        {
            VerifyVisits(stopped, n, n, n + 1, observe: true);
            foreach (var (mode, run) in stopped.Runs)
                Check(run(n, default, new()).Equals(n + 1), mode + " forgot the last visited row");
        }
        Console.WriteLine("PASS independent field replay and stopped ranges");
    }
}
