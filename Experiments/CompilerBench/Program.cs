// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Monad.Compiler;

namespace CompilerBench;

internal static class Program
{
    private static readonly int[] Sizes = [1, 16, 128];
    private static readonly int[] Seeds = [20261211, 20261212, 20261213];
    private const int Count = 1000;
    private const int Snapshots = 20;

    private static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        if (args is ["--cold", var value] && int.TryParse(value, out int size) && Sizes.Contains(size))
        {
            var cold = Measurement.Run(new Workload(size).Text);
            return cold.Lower.HasValue && cold.Diagnostics.IsEmpty ? 0 : 1;
        }
        if (args is ["--check"])
        {
            foreach (int kib in Sizes)
            {
                var workload = new Workload(kib);
                var changes = workload.Changes(Seeds[0], Snapshots);
                if (workload.Text.Length != kib * 1024 || !changes.SequenceEqual(workload.Changes(Seeds[0], Snapshots)))
                    throw new InvalidOperationException("Unstable workload.");
                RunSeries(workload, changes);
            }
            Console.WriteLine("PASS workload, phase gates, round trips and diagnostics");
            return 0;
        }
        bool retentionOnly = args is ["--retention"];
        if (!retentionOnly && args.Length != 0)
        {
            Console.Error.WriteLine("Usage: CompilerBench [--check | --retention]");
            return 1;
        }
#if DEBUG
        Console.Error.WriteLine("Benchmarks require a Release build.");
        return 1;
#else
        var sdk = Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a => a.Key == "BuildSdk").Value;
        Console.WriteLine($"{RuntimeInformation.OSDescription} {RuntimeInformation.ProcessArchitecture} " +
            $"{RuntimeInformation.FrameworkDescription} SDK {sdk} Release, tiering disabled, stopwatch Hz {Stopwatch.Frequency}");
        if (retentionOnly)
        {
            var large = new Workload(Sizes[^1]);
            foreach (int seed in Seeds)
            {
                var edits = large.Changes(seed, Snapshots);
                foreach (int keep in new[] { 1, 4, 8, Snapshots })
                {
                    var memory = Retained(large, edits, keep);
                    Console.WriteLine($"seed {seed} keep={keep} retained={memory.Live / 1048576d:F2} MiB " +
                        $"allocated={memory.Allocated} bytes residual={memory.Residual:+0;-0;0} bytes");
                }
            }
            Console.WriteLine("PASS 128 KiB snapshot windows and collection checks");
            return 0;
        }
        foreach (int kib in Sizes)
        {
            var workload = new Workload(kib);
            Console.WriteLine($"\n{kib} KiB, {workload.Functions} functions, {workload.Calls} calls, " +
                $"fresh process {Cold(kib):F3} ms");
            var pooled = new List<Measurement>(Count * Seeds.Length);
            foreach (int seed in Seeds)
            {
                var changes = workload.Changes(seed, Count);
                RunSeries(workload, workload.Changes(seed, 50));
                var rows = RunSeries(workload, changes);
                var memory = Retained(workload, workload.Changes(seed, Snapshots));
                Console.WriteLine($"seed {seed}, {Snapshots} syntax trees retain {memory.Live} bytes, " +
                    $"allocated {memory.Allocated} bytes, after release {memory.Residual:+0;-0;0} bytes");
                Report(rows);
                pooled.AddRange(rows);
            }
            Console.WriteLine("pooled");
            Report(pooled);
        }
        Console.WriteLine("PASS 9000 timed edits, round trips and diagnostic replays");
        return 0;
#endif
    }

    private static Measurement[] RunSeries(Workload workload, Change[] edits)
    {
        var rows = new Measurement[edits.Length];
        for (int i = 0; i < edits.Length; i++)
            rows[i] = Measurement.Run(edits[i].Apply(workload.Text));
        for (int i = 0; i < edits.Length; i++)
        {
            string text = edits[i].Apply(workload.Text);
            if (text == workload.Text) throw new InvalidOperationException($"No change at edit {i}.");
            rows[i].Validate(text, edits[i].Kind);
        }
        if (rows.Count(r => r.Bind.HasValue) != edits.Length * 3 / 5 ||
            rows.Count(r => r.Lower.HasValue) != edits.Length * 2 / 5)
            throw new InvalidOperationException("Incorrect phase counts.");
        return rows;
    }

    private static double Cold(int kib)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        start.ArgumentList.Add("--cold");
        start.ArgumentList.Add(kib.ToString());
        var timer = Stopwatch.StartNew();
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start cold probe.");
        process.WaitForExit();
        timer.Stop();
        if (process.ExitCode != 0) throw new InvalidOperationException("Cold compile failed.");
        return timer.Elapsed.TotalMilliseconds;
    }

    private static (long Live, long Allocated, long Residual) Retained(Workload workload, Change[] changes, int? keep = null)
    {
        long before = LiveHeap();
        var probes = keep.HasValue ? new WeakReference<SyntaxTree>[changes.Length] : null;
        var (live, allocated) = HoldSnapshots(workload, changes, keep ?? changes.Length, probes);
        long released = LiveHeap();
        if (probes != null && probes.Any(p => p.TryGetTarget(out _)))
            throw new InvalidOperationException("A released tree is still reachable.");
        long retained = live - released;
        // The syntax parser is synchronous. Reject a noisy heap measurement instead
        // of claiming it retained more bytes than the entire construction allocated.
        if (retained <= 0 || retained > allocated)
            throw new InvalidOperationException($"Invalid retention estimate: {retained} of {allocated} allocated.");
        return (retained, allocated, released - before);
    }

    private static long LiveHeap()
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        var info = GC.GetGCMemoryInfo(GCKind.FullBlocking);
        return info.HeapSizeBytes - info.FragmentedBytes;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (long Live, long Allocated) HoldSnapshots(Workload workload, Change[] changes,
        int keep, WeakReference<SyntaxTree>[]? probes)
    {
        long start = GC.GetAllocatedBytesForCurrentThread();
        var trees = new SyntaxTree[keep];
        for (int i = 0; i < changes.Length; i++)
        {
            int slot = i % keep;
            trees[slot] = SyntaxTree.ParseText(changes[i].Apply(workload.Text));
            if (probes != null) probes[i] = new(trees[slot]);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        long live = LiveHeap();
        if (probes != null)
        {
            for (int i = 0; i < probes.Length; i++)
            {
                bool expected = i >= probes.Length - keep;
                if (probes[i].TryGetTarget(out _) != expected)
                    throw new InvalidOperationException($"Unexpected liveness for edit {i} with window {keep}.");
            }
        }
        GC.KeepAlive(trees);
        return (live, allocated);
    }

    private static void Report(IReadOnlyList<Measurement> rows)
    {
        Console.WriteLine("phase           n   median_ms      p95_ms     median_B        p95_B");
        Print("index", rows.Select(r => r.Index));
        Print("lex", rows.Select(r => r.Lex));
        Print("parse", rows.Select(r => r.Parse));
        Print("lex+parse", rows.Select(r => r.Syntax));
        Print("bind", rows.Where(r => r.Bind.HasValue).Select(r => r.Bind!.Value));
        var valid = rows.Where(r => r.Lower.HasValue).ToArray();
        Print("lower", valid.Select(r => r.Lower!.Value));
        Print("analysis-ok", valid.Select(r => r.Analysis));
        Print("total-ok", valid.Select(r => r.Analysis + r.Lower!.Value));
        double total = valid.Sum(r => r.Analysis.Ticks);
        Console.WriteLine($"valid analysis tick shares: lex+parse {valid.Sum(r => r.Syntax.Ticks) / total:P2}, " +
            $"bind {valid.Sum(r => r.Bind!.Value.Ticks) / total:P2}");
    }

    private static void Print(string label, IEnumerable<Cost> samples)
    {
        var data = samples.ToArray();
        var ms = data.Select(s => s.Milliseconds).Order().ToArray();
        var bytes = data.Select(s => s.Bytes).Order().ToArray();
        int n = data.Length;
        int p95 = (95 * n + 99) / 100 - 1;
        Console.WriteLine($"{label,-12}{n,5} {(ms[(n-1)/2] + ms[n/2]) / 2,11:F6} {ms[p95],11:F6} " +
            $"{(bytes[(n-1)/2] + bytes[n/2]) / 2.0,12:F1} {bytes[p95],12}");
    }
}
