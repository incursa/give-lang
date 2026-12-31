using System.Diagnostics;
using System.Runtime.InteropServices;
using Monad.Runtime;

namespace Dedup;

// Boundaries follow the ordered decisions, so parallel callbacks that straddle
// a boundary are split by wall-time intersection rather than charged twice.
internal readonly record struct Stamp(long Wall, long Cpu)
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Timespec { public long Seconds, Nanos; }

    [DllImport("libc", EntryPoint = "clock_gettime")]
    private static extern int ReadClock(int clock, out Timespec value);

    public static Stamp Now()
    {
        // CLOCK_PROCESS_CPUTIME_ID on LP64 macOS and Linux.
        if (!Environment.Is64BitProcess || !(OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()))
            throw new PlatformNotSupportedException();
        if (ReadClock(OperatingSystem.IsMacOS() ? 12 : 2, out var time) != 0)
            throw new IOException("Process CPU clock failed.");
        return new(Stopwatch.GetTimestamp(), checked(time.Seconds * 1_000_000_000 + time.Nanos));
    }
}

internal sealed class Stage(int capacity)
{
    private readonly (long Start, long End, int Thread)[] spans = new (long, long, int)[capacity];
    private int count;

    public void Record(long start)
    {
        long end = Stopwatch.GetTimestamp();
        int index = Interlocked.Increment(ref count) - 1;
        spans[index] = (start, end, Environment.CurrentManagedThreadId);
    }

    public BufferOperation Wrap(BufferOperation op) => op with
    {
        Invoke = (input, output) =>
        {
            long start = Stopwatch.GetTimestamp();
            int n = op.Invoke(input, output);
            Record(start);
            return n;
        }
    };

    // The input spans for this calculation are serial, ordered MoveNext calls.
    // Remove the union of timed pure kernels, even if many run in parallel.
    public Stage UncoveredBy(Stage a, Stage b)
    {
        var kernels = a.spans.Concat(b.spans).OrderBy(x => x.Start).ToArray();
        var gaps = new List<(long Start, long End, int Thread)>();
        int i = 0;
        foreach (var (start, end, thread) in spans)
        {
            long cursor = start;
            while (i < kernels.Length && kernels[i].Start < end)
            {
                var k = kernels[i];
                if (k.Start > cursor) gaps.Add((cursor, k.Start, thread));
                cursor = Math.Max(cursor, k.End);
                if (k.End > end) break;
                i++;
            }
            if (cursor < end) gaps.Add((cursor, end, thread));
        }
        var result = new Stage(gaps.Count) { count = gaps.Count };
        gaps.CopyTo(result.spans);
        return result;
    }

    public long Ticks(Stamp from, Stamp to, int? thread = null)
    {
        if (count != spans.Length) throw new InvalidDataException("Unexpected callback count.");
        long ticks = 0;
        foreach (var span in spans)
            if (thread == null || thread == span.Thread)
                ticks += Math.Max(0, Math.Min(span.End, to.Wall) - Math.Max(span.Start, from.Wall));
        return ticks;
    }
}

// Observe wait-handle calls on the invoking thread. Delegate to the platform
// wait unchanged. The runtime's own aggregate WaitTicks remains a separate check.
internal sealed class WaitProbe : SynchronizationContext, IDisposable
{
    private readonly SynchronizationContext? previous = Current;
    private readonly List<(long Start, long End)> waits = [];

    public WaitProbe() => SetWaitNotificationRequired();

    public override int Wait(IntPtr[] handles, bool all, int timeout)
    {
        long start = Stopwatch.GetTimestamp();
        int result = base.Wait(handles, all, timeout);
        waits.Add((start, Stopwatch.GetTimestamp()));
        return result;
    }

    public long Ticks(Stamp a, Stamp b) =>
        waits.Sum(w => Math.Max(0, Math.Min(w.End, b.Wall) - Math.Max(w.Start, a.Wall)));

    public void Dispose() => SetSynchronizationContext(previous);
}

internal sealed class Profile(int[] lengths, int literals, Settings settings)
{
    private readonly WaitProbe waits = new();
    private readonly Stage scan = new(lengths.Length + 1), project = new(lengths.Length),
        decide = new(lengths.Length), deflate = new(literals), commit = new(lengths.Length);
    private readonly int coordinator = Environment.CurrentManagedThreadId;
    private readonly int[] cuts = new int[9];
    private readonly Stamp[] stamps = new Stamp[9];
    private readonly bool[] first = new bool[lengths.Length];
    private readonly Pipeline.Index index = new(65536);
    private int decided, written, nextCut = 1;
    private Stamp lastLiteral, nearEnd;
    private int nearEndChunk;

    private IEnumerable<T> Timed<T>(IEnumerable<T> source)
    {
        using var items = source.GetEnumerator();
        while (true)
        {
            long start = Stopwatch.GetTimestamp();
            bool available = items.MoveNext();
            scan.Record(start);
            if (!available) yield break;
            yield return items.Current;
        }
    }

    private int Remember(ReadOnlySpan<byte> digest)
    {
        long start = Stopwatch.GetTimestamp();
        int prior = index.Remember(digest);
        decide.Record(start);
        first[decided++] = prior == 0;
        if (prior == 0)
        {
            if (index.Count == (literals * 98 + 99) / 100)
            {
                nearEnd = Stamp.Now();
                nearEndChunk = decided;
            }
            if (index.Count == literals)
                lastLiteral = nearEndChunk == decided ? nearEnd : Stamp.Now();
        }
        while (nextCut < 8 && decided == cuts[nextCut]) stamps[nextCut++] = Stamp.Now();
        return prior;
    }

    public StreamReport Run(Stream input, string path)
    {
        long end = 0;
        foreach (int n in lengths)
        {
            end += n;
            for (int j = 1; j <= 8; j++)
                if (end * 8 <= input.Length * j) cuts[j]++;
        }
        if (end != input.Length || cuts[8] != lengths.Length) throw new InvalidDataException("Bad lengths.");
        var options = settings.Options();
        var sha = project.Wrap(Buffers.ShaOne);
        var pack = deflate.Wrap(Buffers.Deflate);
        StreamReport report;
        using var scope = waits;
        SynchronizationContext.SetSynchronizationContext(scope);
        stamps[0] = Stamp.Now();
        while (nextCut < 8 && cuts[nextCut] == 0) stamps[nextCut++] = stamps[0];
        using (var sink = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536))
        {
            int Append(int tag, ReadOnlySpan<byte> payload)
            {
                if (tag != (first[written++] ? 1 : 0)) throw new InvalidDataException("Wrong emitted tag.");
                long start = Stopwatch.GetTimestamp();
                Codec.Write(sink, tag, payload);
                commit.Record(start);
                return payload.Length;
            }

            Codec.Start(sink);
            report = settings.Schedule is "window" or "rolling"
                ? Rules.EncodeStream(Timed(Rabin.Read(input, settings.TwoLevel, default)),
                    options, sha, Remember, pack, Append, default)
                : Rules.EncodeOwned(Timed(Rabin.ReadOwned(input, settings.TwoLevel, default)),
                    options, sha, Remember, pack, Append, default);
        }
        stamps[8] = Stamp.Now();
        if (written != lengths.Length || index.Count != literals || nextCut != 8 ||
            report.Count != lengths.Length || report.Transformed != literals)
            throw new InvalidDataException("Incorrect stage count.");
        return report;
    }

    private static double Ms(long ticks) => 1000.0 * ticks / Stopwatch.Frequency;

    private object Segment(int lo, int hi, Stage uncovered)
    {
        Stamp a = stamps[lo], b = stamps[hi];
        long elapsed = b.Wall - a.Wall;
        long s = scan.Ticks(a, b), p = project.Ticks(a, b), d = decide.Ticks(a, b),
            z = deflate.Ticks(a, b), c = commit.Ticks(a, b);
        long caller = s + d + c + project.Ticks(a, b, coordinator) + deflate.Ticks(a, b, coordinator);
        return new
        {
            through_chunk = cuts[hi], through_byte = lengths.Take(cuts[hi]).Sum(),
            literals = first[cuts[lo]..cuts[hi]].Count(x => x),
            wall_ms = Ms(elapsed), cpu_ms = (b.Cpu - a.Cpu) / 1e6,
            cpu_cores = elapsed == 0 ? (double?)null : (b.Cpu - a.Cpu) / 1e6 / Ms(elapsed),
            callback_lanes = elapsed == 0 ? (double?)null : (double)(s + p + d + z + c) / elapsed,
            scan_ms = Ms(s), scan_unoverlapped_ms = Ms(uncovered.Ticks(a, b)),
            project_ms = Ms(p), decide_ms = Ms(d), deflate_ms = Ms(z), commit_ms = Ms(c),
            observed_wait_ms = Ms(waits.Ticks(a, b)), coordinator_other_ms = Ms(elapsed - caller)
        };
    }

    public object Summary(StreamReport report)
    {
        int last = Array.LastIndexOf(first, true) + 1;
        var uncovered = scan.UncoveredBy(project, deflate);
        return new
        {
            last_literal_chunk = last, last_literal_end = lengths.Take(last).Sum(),
            last_literal_ms = last == 0 ? (double?)null : Ms(lastLiteral.Wall - stamps[0].Wall),
            literal_98_chunk = nearEndChunk,
            literal_98_ms = last == 0 ? (double?)null : Ms(nearEnd.Wall - stamps[0].Wall),
            wait_ms = settings.Schedule == "window" ? (double?)null : Ms(report.WaitTicks),
            peak_workers = report.PeakWorkers,
            all = Segment(0, 8, uncovered), head = Segment(0, 2, uncovered), tail = Segment(2, 8, uncovered),
            eighths = Enumerable.Range(0, 8).Select(i => Segment(i, i + 1, uncovered)).ToArray()
        };
    }
}
