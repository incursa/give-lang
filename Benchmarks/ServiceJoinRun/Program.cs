using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Provider = System.Func<int, System.Threading.CancellationToken, System.Threading.Tasks.Task<int>>;

Console.WriteLine($"{Environment.Version}|{RuntimeFeature.IsDynamicCodeCompiled}|{Environment.ProcessorCount}");
if (args is ["controls"]) { Job.Check(); return; }
if (args is not [var phase, var arm, var mode, var file]) throw new ArgumentException();
var data = File.ReadAllBytes(file);
if (data.Length != 8192 || !BitConverter.IsLittleEndian) throw new InvalidDataException("input");
var job = new Job(arm, mode, MemoryMarshal.Cast<byte, int>(data).ToArray(), phase == "check");
switch (phase)
{
    case "check": job.Verify(); break;
    case "untraced": Console.WriteLine(job.Run().Wire()); break;
    case "measure": job.Measure(); break;
    default: throw new ArgumentException(phase);
}
Console.WriteLine(Convert.ToHexStringLower(SHA256.HashData(data)));

sealed partial class Job
{
    private delegate Task<int> Double(int id, Provider a, Provider b, CancellationToken ct);
    private enum Kind { Cached, Fresh, Held }
    private readonly Double pair;
    private readonly Provider first, second;
    private readonly int[] ids;
    private readonly Kind asset, offset;
    private readonly Task<int>[] cache = Enumerable.Range(0, 8192).Select(Task.FromResult).ToArray();
    private readonly List<string>? trace;
    private TaskCompletionSource<int>? left, right;
    private int account, fresh, cached;
    private Work work;

    public Job(string arm, string mode, int[] ids, bool check)
    {
        this.ids = ids;
        trace = check ? [] : null;
        pair = Select(arm);
        (asset, offset) = mode switch
        {
            "cached" => (Kind.Cached, Kind.Cached),
            "fresh" => (Kind.Fresh, Kind.Fresh),
            "asset-held" => (Kind.Held, Kind.Cached),
            "asset-held-fresh" => (Kind.Held, Kind.Fresh),
            "offset-held" => (Kind.Cached, Kind.Held),
            "both-held" => (Kind.Held, Kind.Held),
            _ => throw new ArgumentException(mode)
        };
        first = (id, ct) => Issue(true, asset, id, ct, ref left);
        second = (id, ct) => Issue(false, offset, id, ct, ref right);
    }

    private void Event(char tag, int value)
    {
        trace?.Add($"{tag}{value}");
        work.Digest = unchecked(((work.Digest ^ tag) * 1099511628211UL ^ (uint)value) * 1099511628211UL);
    }

    private static int Answer(bool a, int id) => a ? id + 17 : 3 * id + 11;

    private Task<int> Issue(bool a, Kind kind, int id, CancellationToken ct, ref TaskCompletionSource<int>? pending)
    {
        ct.ThrowIfCancellationRequested();
        if (trace != null && (ct != default || id != account || work.First != work.Replies + (a ? 0 : 1)
                              || work.Second != work.Replies))
            throw new InvalidDataException("admission");
        if (a) work.First++; else work.Second++;
        Event(a ? 'A' : 'B', id);
        if (kind == Kind.Held)
        {
            if (pending != null) throw new InvalidDataException("previous request held");
            pending = new();
            return pending.Task;
        }
        int answer = Answer(a, id);
        Event(a ? 'a' : 'b', answer);
        var task = kind == Kind.Cached ? cache[answer] : Task.FromResult(answer);
        if (trace != null)
        {
            if (!task.IsCompletedSuccessfully || task.Result != answer || answer < 9 ||
                ReferenceEquals(task, cache[answer]) != (kind == Kind.Cached) ||
                (kind == Kind.Fresh && ReferenceEquals(task, Task.FromResult(answer))))
                throw new InvalidDataException("task identity");
            if (kind == Kind.Cached) cached++; else fresh++;
        }
        return task;
    }

    private void Release(Task<int> result, bool a, ref TaskCompletionSource<int>? pending)
    {
        var source = pending;
        if (result.IsCompleted || source == null || source.Task.IsCompleted ||
            work.First != work.Replies + 1 || work.Second != work.Replies + 1)
            throw new InvalidDataException("release frontier");
        int answer = Answer(a, account);
        pending = null;
        work.Releases++;
        Event('R', a ? 1 : 2);
        Event(a ? 'a' : 'b', answer);
        source.SetResult(answer);
    }

    public Work Run(long[]? latencies = null, long[]? pending = null)
    {
        work = new(0, 0, 0, 0, 0, 14695981039346656037UL);
        for (int i = 0; i < ids.Length; i++)
        {
            account = ids[i];
            long start = latencies == null ? 0 : Stopwatch.GetTimestamp();
            var task = pair(account, first, second, default);
            if (pending != null) start = Stopwatch.GetTimestamp();
            if (asset == Kind.Held) Release(task, true, ref left);
            if (offset == Kind.Held) Release(task, false, ref right);
            if (asset != Kind.Held && offset != Kind.Held && !task.IsCompleted)
                throw new InvalidDataException("unexpected suspension");
            int result = task.GetAwaiter().GetResult();
            if (latencies != null) latencies[i] = Stopwatch.GetTimestamp() - start;
            if (pending != null) pending[i] = Stopwatch.GetTimestamp() - start;
            work.Replies++;
            Event('O', result);
        }
        return work;
    }

    public void Verify()
    {
        Console.WriteLine(Run().Wire());
        Console.WriteLine(string.Join(',', trace!));
        Console.WriteLine($"{cached}|{fresh}|{work.Releases}");
    }

    private void PendingDiagnostic(Work expected)
    {
        if (asset != Kind.Held && offset != Kind.Held) { Console.WriteLine("none"); return; }
        long[] pending = new long[ids.Length];
        if (Run(pending: pending) != expected) throw new InvalidDataException("pending work");
        Console.WriteLine(string.Join(',', pending));
    }
}
