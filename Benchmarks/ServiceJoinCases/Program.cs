using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Provider = System.Func<int, System.Threading.CancellationToken, System.Threading.Tasks.Task<int>>;

// Cold admission only. No measurement or warm-up path.
Console.WriteLine($"{Environment.Version}|{RuntimeFeature.IsDynamicCodeCompiled}|{Environment.ProcessorCount}");
if (args is ["controls"]) Job.Check();
else if (args is [var arm, var mode, var file])
{
    var data = File.ReadAllBytes(file);
    if (data.Length != 8192 || !BitConverter.IsLittleEndian) throw new InvalidDataException("input");
    new Job(arm, mode).Verify(MemoryMarshal.Cast<byte, int>(data));
    Console.WriteLine(Convert.ToHexStringLower(SHA256.HashData(data)));
}
else throw new ArgumentException("controls or ARM MODE INPUT");

sealed partial class Job
{
    private delegate Task<int> Double(int id, Provider a, Provider b, CancellationToken ct);
    private enum Kind { Cached, Fresh, Held }
    private readonly Double pair;
    private readonly Kind asset, offset;
    private readonly Task<int>[] cache = Enumerable.Range(0, 8192).Select(Task.FromResult).ToArray();
    private readonly List<string> trace = [];
    private readonly TaskCompletionSource<int>?[] pending = new TaskCompletionSource<int>?[2];
    private int calls, account, releases, fresh, cached;
    private ulong digest = 14695981039346656037UL;

    public Job(string arm, string mode)
    {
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
    }

    private void Event(char tag, int value)
    {
        trace.Add($"{tag}{value}");
        digest = unchecked(((digest ^ tag) * 1099511628211UL ^ (uint)value) * 1099511628211UL);
    }

    private int Answer(int side) => side == 0 ? account + 17 : 3 * account + 11;

    private Task<int> Issue(int side, Kind kind, int id, CancellationToken token)
    {
        if (token != default || id != account || calls++ != side)
            throw new InvalidDataException("provider admission");
        Event(side == 0 ? 'A' : 'B', id);
        if (kind == Kind.Held)
        {
            if (pending[side] != null) throw new InvalidDataException("previous request still held");
            pending[side] = new();
            return pending[side]!.Task;
        }
        int answer = Answer(side);
        var task = kind == Kind.Cached ? cache[answer] : Task.FromResult(answer);
        if (!task.IsCompletedSuccessfully || task.Result != answer || answer < 9 ||
            ReferenceEquals(task, cache[answer]) != (kind == Kind.Cached) ||
            (kind == Kind.Fresh && ReferenceEquals(task, Task.FromResult(answer))))
            throw new InvalidDataException("completed provider task");
        if (kind == Kind.Cached) cached++; else fresh++;
        Event(side == 0 ? 'a' : 'b', answer);
        return task;
    }

    private void Settle(Task<int> result, int side, Kind kind)
    {
        var source = pending[side];
        if ((source != null) != (kind == Kind.Held)) throw new InvalidDataException("pending set");
        if (source == null) return;
        if (result.IsCompleted || source.Task.IsCompleted) throw new InvalidDataException("early completion");
        releases++;
        Event('R', side + 1);
        Event(side == 0 ? 'a' : 'b', Answer(side));
        pending[side] = null;
        source.SetResult(Answer(side));
    }

    public void Verify(ReadOnlySpan<int> ids)
    {
        Provider first = (id, ct) => Issue(0, asset, id, ct);
        Provider second = (id, ct) => Issue(1, offset, id, ct);
        foreach (int id in ids)
        {
            calls = 0;
            account = id;
            var task = pair(id, first, second, default);
            if (calls != 2 || task.IsCompleted != (asset != Kind.Held && offset != Kind.Held))
                throw new InvalidDataException("incorrect frontier");
            Settle(task, 0, asset);
            Settle(task, 1, offset);
            Event('O', task.GetAwaiter().GetResult());
        }
        Console.WriteLine($"{ids.Length}|{ids.Length}|0|{releases}|{ids.Length}|{digest}");
        Console.WriteLine(string.Join(',', trace));
        Console.WriteLine($"{cached}|{fresh}|{releases}");
    }
}
