using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Monad.Runtime;
using Read = System.Func<int, System.Threading.CancellationToken, System.Threading.Tasks.Task<int>>;

var data = File.ReadAllBytes(args[1]);
int loops = int.Parse(args[3]);
bool give = args[0] switch { "give" => true, "cs" => false, _ => throw new ArgumentException() };
var job = new Job(data, args[2], give, loops == 0);
Console.WriteLine($"{Environment.Version}|{RuntimeFeature.IsDynamicCodeCompiled}|{Environment.ProcessorCount}|{Stopwatch.Frequency}");
long start = Stopwatch.GetTimestamp();
var expected = job.Run();
long elapsed = Stopwatch.GetTimestamp() - start;
Console.WriteLine($"{elapsed}|{expected.Wire()}");
Console.WriteLine(string.Join(',', job.Trace ?? []));
if (loops > 0)
{
    if (expected.Status != "ok") throw new Exception(expected.Status);
    for (int i = 0; i < 12; i++)
    {
        long before = GC.GetTotalAllocatedBytes(precise: true);
        start = Stopwatch.GetTimestamp();
        for (int j = 0; j < loops; j++)
            if (job.Run() != expected) throw new Exception("Observation changed");
        long ticks = Stopwatch.GetTimestamp() - start;
        long allocation = GC.GetTotalAllocatedBytes(precise: true) - before;
        Console.WriteLine($"{ticks}|{allocation}|{loops}");
    }
}
Console.WriteLine(Convert.ToHexStringLower(SHA256.HashData(data)));

record struct Work(string Status, int Started, int First, int Second, int Third, int Released, int Results, ulong Hash)
{
    public string Wire() => $"{Status}|{Started}|{First}|{Second}|{Third}|{Released}|{Results}|{Hash}";
}

sealed class Job
{
    private delegate Task<int> Chain(int id, Read resolve, Read fetch, Read badge, CancellationToken token);
    private delegate Task<int> Pair(int id, Read asset, Read offset, CancellationToken token);
    private readonly Chain chain;
    private readonly Pair pair;
    private readonly Func<byte[], byte[]> normalize;
    private readonly Read first, second, third;
    private readonly bool directory, labels, fresh, holdFirst, holdSecond;
    private readonly string mode;
    private readonly byte[] data;
    private readonly int[] requests;
    private readonly Task<int>[] cache;
    private TaskCompletionSource<int>? pending;
    private int pendingStage, pendingValue;
    private bool pendingFailure;
    public List<string>? Trace { get; }
    private Work work;

    public Job(byte[] input, string name, bool give, bool check)
    {
        data = input;
        Trace = check ? [] : null;
        var parts = name.Split('-', 2);
        directory = parts[0] == "directory";
        labels = parts[0] == "labels";
        mode = parts[1];
        fresh = mode == "fresh";
        holdFirst = mode is "held" or "held-fault" or "left-held-both";
        holdSecond = mode is "right-held" or "right-held-both";
        requests = labels ? [] : MemoryMarshal.Cast<byte, int>(input).ToArray();
        if (!labels && (requests.Length * 4 != input.Length || !BitConverter.IsLittleEndian))
            throw new InvalidDataException();
        chain = give ? Matched.Flows.Directory : ChainReference;
        pair = give ? Matched.Flows.Balance : PairReference;
        normalize = give ? Matched.Flows.Labels : LabelsReference;
        first = (x, ct) => Invoke(1, x, ct);
        second = (x, ct) => Invoke(2, x, ct);
        third = (x, ct) => Invoke(3, x, ct);
        cache = labels ? [] : Enumerable.Range(0, 8192).Select(Task.FromResult).ToArray();
    }

    private static async Task<int> ChainReference(int id, Read resolve, Read fetch, Read badge, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(resolve);
        ArgumentNullException.ThrowIfNull(fetch);
        ArgumentNullException.ThrowIfNull(badge);
        token.ThrowIfCancellationRequested();
        int shard = await resolve(id, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        int entry = await fetch(shard, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        int result = await badge(entry, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return result;
    }

    private static async Task<int> PairReference(int id, Read asset, Read offset, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(asset);
        ArgumentNullException.ThrowIfNull(offset);
        token.ThrowIfCancellationRequested();
        Task<int> left = asset(id, token);
        Task<int> right = offset(id, token);
        if (!left.IsCompletedSuccessfully || !right.IsCompletedSuccessfully)
        {
            var all = Task.WhenAll((Task)left, right);
            try { await all.ConfigureAwait(false); }
            catch
            {
                if (left.IsFaulted && right.IsFaulted)
                    throw new AggregateException(left.Exception!.InnerException!, right.Exception!.InnerException!);
                throw;
            }
        }
        token.ThrowIfCancellationRequested();
        return unchecked(left.Result + right.Result);
    }

    private static byte[] LabelsReference(byte[] input)
    {
        var text = Library.DecodeUtf8(Library.Validate(input));
        var clean = Library.TrimLines(Library.SplitLines(text));
        var sorted = Library.Sort(Library.Distinct(Library.NonEmpty(clean)));
        return Library.Validate(Library.Utf8(Library.JoinLines(sorted)));
    }

    private void Event(char tag, int value)
    {
        Trace?.Add($"{tag}{value}");
        work.Hash = unchecked((work.Hash ^ tag) * 1099511628211UL);
        work.Hash = unchecked((work.Hash ^ (uint)value) * 1099511628211UL);
    }

    private static string Reason(int stage) => stage switch { 1 => "first", 2 => "second", _ => "third" };

    private Task<int> Invoke(int stage, int x, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int value;
        switch (stage)
        {
            case 1: work.First++; value = x + 17; break;
            case 2: work.Second++; value = 3 * x + 11; break;
            default: work.Third++; value = x + 101; break;
        }
        Event((char)('A' + stage - 1), x);
        bool fail = work.Started == 3 && (mode is "both" or "left-held-both" or "right-held-both"
            || mode == Reason(stage) || mode == "held-fault" && stage == 1);
        if (stage == 1 && holdFirst || stage == 2 && holdSecond)
        {
            if (pending != null) throw new Exception("Unexpected overlapping request");
            pending = new();
            pendingStage = stage;
            pendingValue = value;
            pendingFailure = fail;
            return pending.Task;
        }
        if (fail)
        {
            Event('!', stage);
            return Task.FromException<int>(new InvalidDataException(Reason(stage)));
        }
        Event((char)('a' + stage - 1), value);
        return fresh ? Task.FromResult(value) : cache[value];
    }

    private void Release(Task<int> call)
    {
        int expectedSecond = directory ? work.Started - 1 : work.Started;
        if (pending == null || call.IsCompleted || work.First != work.Started || work.Second != expectedSecond ||
            work.Third != (directory ? work.Started - 1 : 0))
            throw new Exception("Invalid admission frontier");
        var source = pending;
        pending = null;
        work.Released++;
        Event('R', pendingStage);
        if (pendingFailure)
        {
            Event('!', pendingStage);
            source.SetException(new InvalidDataException(Reason(pendingStage)));
        }
        else
        {
            Event((char)('a' + pendingStage - 1), pendingValue);
            source.SetResult(pendingValue);
        }
    }

    private void Execute()
    {
        if (labels)
        {
            work.Started = data.Length;
            var output = normalize(data);
            if (ReferenceEquals(data, output)) throw new Exception("No output snapshot");
            work.Results = output.Length;
            Trace?.Add(Convert.ToBase64String(output));
            foreach (byte b in output) work.Hash = unchecked((work.Hash ^ b) * 1099511628211UL);
            return;
        }
        var token = new CancellationToken(mode == "cancel");
        foreach (int id in requests)
        {
            work.Started++;
            var call = directory ? chain(id, first, second, third, token) : pair(id, first, second, token);
            if (holdFirst || holdSecond) Release(call);
            int reply = call.GetAwaiter().GetResult();
            work.Results++;
            Event('O', reply);
        }
    }

    public Work Run()
    {
        work = new("ok", 0, 0, 0, 0, 0, 0, 14695981039346656037UL);
        try { Execute(); }
        catch (InvalidDataException ex) { work.Status = ex.Message; }
        catch (OperationCanceledException ex) when (mode == "cancel" && ex.CancellationToken.IsCancellationRequested)
        { work.Status = "cancelled"; }
        catch (AggregateException ex) when (ex.InnerExceptions.All(x => x is InvalidDataException))
        { work.Status = string.Join('+', ex.InnerExceptions.Select(x => x.Message)); }
        return work;
    }
}
