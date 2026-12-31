using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Monad.Runtime;
using Provider = System.Func<int, System.Threading.CancellationToken, System.Threading.Tasks.Task<int>>;

var data = File.ReadAllBytes(args[1]);
var requests = MemoryMarshal.Cast<byte, int>(data).ToArray();
if (data.Length != requests.Length * 4 || !BitConverter.IsLittleEndian) throw new InvalidDataException();
bool check = int.Parse(args[3]) == 0;
var job = new Job(args[0] switch { "give" => true, "cs" => false, _ => throw new ArgumentException() },
                  requests, args[2], check);
Console.WriteLine($"{Environment.Version}|{RuntimeFeature.IsDynamicCodeCompiled}|{Environment.ProcessorCount}|{Stopwatch.Frequency}");
long start = Stopwatch.GetTimestamp();
var expected = job.Query();
long elapsed = Stopwatch.GetTimestamp() - start;
Console.WriteLine($"{elapsed}|{expected.Wire()}");
Console.WriteLine(string.Join(',', job.Trace ?? []));
if (!check)
{
    if (expected.Status != "ok" || args[3] != "1") throw new InvalidDataException(expected.Status);
    for (int i = 0; i < 12; i++)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        start = Stopwatch.GetTimestamp();
        var observed = job.Query();
        long ticks = Stopwatch.GetTimestamp() - start;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        if (observed != expected) throw new InvalidDataException("Changed trace or output");
        Console.WriteLine($"{ticks}|{allocated}|1");
    }
}
Console.WriteLine(Convert.ToHexStringLower(SHA256.HashData(data)));

record struct Work(string Status, int Requests, int Gates, int Reads, int Publishes, int Committed, int Replies,
                   ulong Digest)
{
    public string Wire() => $"{Status}|{Requests}|{Gates}|{Reads}|{Publishes}|{Committed}|{Replies}|{Digest}";
}

sealed class Job
{
    private delegate Task<int> Endpoint(int request, Provider authorize, Provider lookup, Provider publish,
                                        CancellationToken token);
    private readonly Endpoint quote;
    private readonly Provider gate, read, write;
    private readonly int[] requests;
    private readonly string mode;
    public List<string>? Trace { get; }
    private Work work;
    private TaskCompletionSource<int>? pending;

    public Job(bool give, int[] input, string mode, bool check)
    {
        quote = give ? Quoting.Service.Quote : Reference;
        (gate, read, write) = (Authorize, Lookup, Publish);
        requests = input;
        this.mode = mode;
        Trace = check ? [] : null;
    }

    private static async Task<int> Reference(int id, Provider gate, Provider lookup, Provider publish,
                                              CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(lookup);
        ArgumentNullException.ThrowIfNull(publish);
        token.ThrowIfCancellationRequested();
        int allowed = await gate(id, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (allowed == 0) return -1;
        int factor = await lookup(id, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        int amount = unchecked(Library.Div(12000, factor) + id);
        int receipt = await publish(amount, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return receipt;
    }

    private void Event(char marker, int value)
    {
        Trace?.Add($"{marker}{value}");
        work.Digest = unchecked((work.Digest ^ marker) * 1099511628211UL);
        work.Digest = unchecked((work.Digest ^ (uint)value) * 1099511628211UL);
    }

    private Task<int> Authorize(int id, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        work.Gates++;
        Event('G', id);
        if (id == 3 && mode == "gate") return Task.FromException<int>(new InvalidDataException("gate"));
        bool allowed = mode switch
        {
            "rare" => id % 16 == 0,
            "dense" => id % 16 != 0,
            "denied" => id != 3,
            _ => true
        };
        int result = allowed ? 1 : 0;
        Event('g', result);
        return Task.FromResult(result);
    }

    private Task<int> Lookup(int id, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        work.Reads++;
        Event('R', id);
        if (id == 3 && mode is "denied" or "read")
            return Task.FromException<int>(new InvalidDataException("read"));
        if (id == 3 && mode == "suspended")
        {
            pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            return pending.Task;
        }
        int factor = id == 3 && mode == "zero" ? 0 : 10 + id % 19;
        Event('r', factor);
        return Task.FromResult(factor);
    }

    private Task<int> Publish(int amount, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        work.Publishes++;
        Event('P', amount);
        if (work.Requests == 3 && mode == "publish")
            return Task.FromException<int>(new InvalidDataException("publish"));
        work.Committed++;
        int receipt = amount + 7;
        Event('p', receipt);
        return Task.FromResult(receipt);
    }

    public Work Query()
    {
        work = new("ok", 0, 0, 0, 0, 0, 0, 14695981039346656037UL);
        var token = new CancellationToken(mode == "cancel");
        try
        {
            foreach (int id in requests)
            {
                work.Requests++;
                var call = quote(id, gate, read, write, token);
                if (id == 3 && mode == "suspended")
                {
                    if (call.IsCompleted || work.Publishes != 2 || pending == null)
                        throw new Exception("Unexpected progress while awaiting read");
                    Event('r', 13);
                    pending.SetResult(13);
                }
                else if (!call.IsCompleted) throw new Exception("Unexpected asynchronous scheduling");
                int result = call.GetAwaiter().GetResult();
                work.Replies++;
                Event('O', result);
            }
        }
        catch (InvalidDataException ex) { work.Status = ex.Message; }
        catch (OperationCanceledException ex) when (token.IsCancellationRequested && ex.CancellationToken == token)
        {
            work.Status = "cancelled";
        }
        return work;
    }
}
