using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MemoryBench;

// An isolated two-writer probe. The main thread only releases and joins
// workers. No assumption about which cores the OS will assign.
internal static class Sharing
{
    public static object? Probe(bool check)
    {
        if (Environment.ProcessorCount < 2) return null;
        int iterations = check ? 4096 : 2_000_000;
        var slots = GC.AllocateArray<int>(96, pinned: true);
        long address = Marshal.UnsafeAddrOfPinnedArrayElement(slots, 0).ToInt64();
        int first = (int)((-address & 127) / sizeof(int));
        int distance = 1;
        using var barrier = new Barrier(3);
        void Write(bool second)
        {
            for (int i = 0; i < (check ? 2 : 16); i++)
            {
                barrier.SignalAndWait();
                int slot = second ? first + distance : first;
                for (int n = 1; n <= iterations; n++) Volatile.Write(ref slots[slot], n);
                barrier.SignalAndWait();
            }
        }
        var a = new Thread(() => Write(false));
        var b = new Thread(() => Write(true));
        a.Start();
        b.Start();
        var adjacent = new List<long>();
        var separated = new List<long>();
        bool valid = true;
        for (int i = 0; i < (check ? 2 : 16); i++)
        {
            distance = i % 4 is 0 or 3 ? 1 : 32;
            Array.Clear(slots);
            long start = Stopwatch.GetTimestamp();
            barrier.SignalAndWait();
            barrier.SignalAndWait();
            long ticks = Stopwatch.GetTimestamp() - start;
            valid &= slots[first] == iterations && slots[first + distance] == iterations;
            if (i >= 2) (distance == 1 ? adjacent : separated).Add(ticks);
        }
        a.Join();
        b.Join();
        if (!valid) throw new InvalidDataException("Counter publication mismatch.");
        return new { workers = 2, iterations, adjacentTicks = adjacent, separatedTicks = separated };
    }
}
