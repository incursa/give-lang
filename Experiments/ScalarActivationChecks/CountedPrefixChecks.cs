// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;

internal static partial class BlockLifetimeChecks
{
    private static void CountedPrefixes()
    {
        // The counter progresses by visit ordinal even for a signed range.
        // Only the token uses the source position. Its first value fails.
        var range = new Subject("""
            var token=9;
            var count=5;
            for(var i=-7;i<n;i++){
                token=if(i==-7){1/(i+7)}else{i};
                count+=2;
            }
            return token+count;
            """);
        VerifyVisits(range, -9, 0, 14, observe: true);
        VerifyVisits(range, -6, 1, ScalarFailure.DivisionByZero, observe: true);
        foreach (int rows in new[] { 4095, 4096, 4097 })
            VerifyVisits(range, rows - 7, rows, 3 * rows - 3, observe: true);

        foreach (var (mode, run) in range.Runs)
        {
            if (mode.StartsWith("async", StringComparison.Ordinal)) continue;
            long Allocated(int rows)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                object answer = run(rows - 7, default, new(rows));
                long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                Check(answer.Equals(3 * rows - 3), mode + " signed range position");
                return bytes;
            }
            _ = Allocated(4096);
            long small = Allocated(4096), large = Allocated(32768);
            Console.WriteLine($"{mode} last position and count allocated {small} / {large} bytes");
            Check(large < small + 128 * 1024, mode + " allocated a prefix for a signed counter");
        }

        // Keep the first unsafe update in the demand graph, including
        // when a later token can hide the overflow entirely.
        var decrement = new Subject("""
            var count=-2147479552;
            var token=0;
            for(var i=0;i<n;i++){
                count--;
                token=i;
            }
            return if(n==4098){token}else{count};
            """);
        VerifyVisits(decrement, 4096, 4096, int.MinValue, observe: true);
        VerifyVisits(decrement, 4097, 4097, ScalarFailure.Overflow, observe: true);
        VerifyVisits(decrement, 4098, 4098, 4097, observe: true);
        VerifyVisits(decrement, 4099, 4099, ScalarFailure.Overflow, observe: true);
        Console.WriteLine("PASS signed range, overwritten tokens and counter overflow");
    }
}
