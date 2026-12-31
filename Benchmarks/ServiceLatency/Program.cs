using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Provider = System.Func<int, System.Threading.CancellationToken, System.Threading.Tasks.Task<int>>;

var data = File.ReadAllBytes(args[2]);
if (data.Length != 8192 || !BitConverter.IsLittleEndian) throw new InvalidDataException("input");
bool check = args[0] switch { "check" => true, "measure" => false, _ => throw new ArgumentException() };
var job = new Job(args[1] switch { "give" => true, "cs" => false, _ => throw new ArgumentException() },
                  MemoryMarshal.Cast<byte, int>(data).ToArray(), args[3], check);
Console.WriteLine($"{Environment.Version}|{RuntimeFeature.IsDynamicCodeCompiled}|{Environment.ProcessorCount}");
if (check)
{
    Console.WriteLine(job.Run().Wire());
    Console.WriteLine(string.Join(',', job.Trace!));
}
else job.Measure();
Console.WriteLine(Convert.ToHexStringLower(SHA256.HashData(data)));

record struct Work(int First, int Second, int Third, int Releases, int Replies, ulong Digest)
{
    public readonly string Wire() => $"{First}|{Second}|{Third}|{Releases}|{Replies}|{Digest}";
}

sealed partial class Job
{
    private delegate Task<int> Triple(int id, Provider a, Provider b, Provider c, CancellationToken ct);
    private delegate Task<int> Double(int id, Provider a, Provider b, CancellationToken ct);
    private readonly Triple triple;
    private readonly Double pair;
    private readonly Provider first, second, third;
    private readonly int[] ids;
    private readonly bool quote, independent, held, skip;
    private readonly Task<int>[] cache;
    private TaskCompletionSource<int>? pending;
    private int answer;
    private Work work;
    public List<string>? Trace { get; }

    public Job(bool give, int[] ids, string mode, bool check)
    {
        this.ids = ids;
        quote = mode.StartsWith("quote-", StringComparison.Ordinal);
        independent = mode.StartsWith("balance-", StringComparison.Ordinal);
        held = mode.EndsWith("-held", StringComparison.Ordinal);
        skip = mode == "quote-skip";
        Trace = check ? [] : null;
        if (quote) triple = give ? Quoting.Service.Quote : Reference;
        else triple = give ? Matched.Flows.Directory : ChainReference;
        pair = give ? Matched.Flows.Balance : PairReference;
        cache = quote ? [] : Enumerable.Range(0, 8192).Select(Task.FromResult).ToArray();
        first = (x, ct) => Issue(1, x, ct);
        second = (x, ct) => Issue(2, x, ct);
        third = (x, ct) => Issue(3, x, ct);
    }

    private void Event(char tag, int value)
    {
        Trace?.Add($"{tag}{value}");
        work.Digest = unchecked(((work.Digest ^ tag) * 1099511628211UL ^ (uint)value) * 1099511628211UL);
    }

    private Task<int> Issue(int stage, int arg, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        int value;
        switch (stage)
        {
            case 1: work.First++; value = quote ? (skip ? 0 : 1) : arg + 17; break;
            case 2: work.Second++; value = quote ? 10 + arg % 19 : 3 * arg + 11; break;
            default: work.Third++; value = quote ? arg + 7 : arg + 101; break;
        }
        Event((char)('A' + stage - 1), arg);
        if (held && stage == (quote ? 2 : 1))
        {
            if (pending != null) throw new Exception("duplicate suspension");
            answer = value;
            pending = new();
            return pending.Task;
        }
        Event((char)('a' + stage - 1), value);
        return quote ? Task.FromResult(value) : cache[value];
    }

    private void Release(Task<int> call)
    {
        int prior = work.Replies;
        if (call.IsCompleted || pending == null || pending.Task.IsCompleted || work.Releases != prior ||
            work.First != prior + 1 || work.Second != prior + (quote || independent ? 1 : 0) ||
            work.Third != (independent ? 0 : prior)) throw new Exception("bad frontier");
        var source = pending;
        pending = null;
        work.Releases++;
        Event('R', quote ? 2 : 1);
        Event(quote ? 'b' : 'a', answer);
        source.SetResult(answer);
    }

    public Work Run(long[]? latencies = null)
    {
        work = new(0, 0, 0, 0, 0, 14695981039346656037UL);
        for (int i = 0; i < ids.Length; i++)
        {
            int id = ids[i];
            long start = latencies == null ? 0 : Stopwatch.GetTimestamp();
            var task = independent ? pair(id, first, second, default) : triple(id, first, second, third, default);
            if (held) Release(task);
            else if (!task.IsCompleted) throw new Exception("unexpected suspension");
            int result = task.GetAwaiter().GetResult();
            if (latencies != null) latencies[i] = Stopwatch.GetTimestamp() - start;
            work.Replies++;
            Event('O', result);
        }
        return work;
    }

    // Darwin arm64 getrusage(RUSAGE_SELF) starts with two timeval fields.
    // The reported accounting unit is a microsecond. Reserve space for all remaining counters.
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Usage
    {
        [FieldOffset(0)] public long UserSec;
        [FieldOffset(8)] public int UserUs;
        [FieldOffset(16)] public long SysSec;
        [FieldOffset(24)] public int SysUs;
        public readonly long User => checked(UserSec * 1_000_000 + UserUs);
        public readonly long System => checked(SysSec * 1_000_000 + SysUs);
    }

    [DllImport("libSystem.B.dylib", EntryPoint = "getrusage")]
    private static extern int GetUsage(int who, out Usage usage);

    public void Measure()
    {
        if (!OperatingSystem.IsMacOS() || RuntimeInformation.ProcessArchitecture != Architecture.Arm64)
            throw new PlatformNotSupportedException();
        long[] latency = new long[ids.Length], empty = new long[ids.Length];
        var samples = new (long Elapsed, long User, long System, long Bytes)[16];
        long start = Stopwatch.GetTimestamp();
        var expected = Run();
        long firstTicks = Stopwatch.GetTimestamp() - start;
        for (int i = 0; i < 4; i++) if (Run() != expected) throw new Exception("warmup");
        for (int i = 0; i < samples.Length; i++)
        {
            long baseline = GC.GetTotalAllocatedBytes(true);
            if (GetUsage(0, out var before) != 0) throw new Exception("CPU counter");
            start = Stopwatch.GetTimestamp();
            for (int k = 0; k < 4; k++) if (Run() != expected) throw new Exception("batch");
            long elapsed = Stopwatch.GetTimestamp() - start;
            if (GetUsage(0, out var after) != 0) throw new Exception("CPU counter");
            samples[i] = (elapsed, after.User - before.User, after.System - before.System,
                          GC.GetTotalAllocatedBytes(true) - baseline);
        }
        if (Run(latency) != expected) throw new Exception("latency");
        for (int i = 0; i < empty.Length; i++)
        {
            start = Stopwatch.GetTimestamp();
            empty[i] = Stopwatch.GetTimestamp() - start;
        }
        Console.WriteLine(expected.Wire());
        Console.WriteLine($"{Stopwatch.Frequency}|1000000|{firstTicks}");
        foreach (var s in samples) Console.WriteLine($"{s.Elapsed}|{s.User}|{s.System}|{s.Bytes}");
        Console.WriteLine(string.Join(',', latency));
        Console.WriteLine(string.Join(',', empty));
    }
}
