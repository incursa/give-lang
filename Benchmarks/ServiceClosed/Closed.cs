using Monad.Runtime;
using Provider = System.Func<int, System.Threading.CancellationToken, System.Threading.Tasks.Task<int>>;

sealed partial class Job
{
    private delegate Task<int> Open(int id, Provider gate, Provider lookup, Provider publish, CancellationToken token);
    private delegate Task<int> Closed(int id, Provider gate, Provider publish, CancellationToken token);
    private readonly Open? open;
    private readonly Closed? bound = null;
    private readonly Provider gate, publish;
    private readonly Provider lookup = RateTask;
    private readonly int[] ids;
    private readonly bool held, skip;
    private TaskCompletionSource<int>? pending;
    private Work work;
    public List<string>? Trace { get; }

    private static int Rate(int id) => unchecked(id * 3 + 1);
    private static Task<int> RateTask(int id, CancellationToken _) => Task.FromResult(Rate(id));

    private static async Task<int> Direct(int id, Provider authorize, Provider send, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(authorize);
        ArgumentNullException.ThrowIfNull(send);
        token.ThrowIfCancellationRequested();
        int allowed = await authorize(id, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (allowed == 0) return -1;
        int amount = unchecked(Library.Div(12000, Rate(id)) + id);
        int receipt = await send(amount, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return receipt;
    }

    private static Task<int> Matched(int id, Provider authorize, Provider send, CancellationToken token) =>
        token.CanBeCanceled || ControlTrace.Current != null
            ? MatchedQuote(id, authorize, RateTask, send, token)
            : Local(id, authorize, send, token);

    private static async Task<int> Local(int id, Provider authorize, Provider send, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(authorize);
        ArgumentNullException.ThrowIfNull(send);
        token.ThrowIfCancellationRequested();
        int allowed = await Isolated(authorize, id, token, null, 2, "Authorize").ConfigureAwait(false);
        int response = -1;
        if (allowed != 0)
        {
            int amount = unchecked(Library.Div(12000, Rate(id)) + id);
            response = await Isolated(send, amount, token, null, 7, "Publish").ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
        return response;
    }

    public Job(string arm, int[] ids, string mode, bool check)
    {
        this.ids = ids;
        held = mode == "held";
        skip = mode == "denied";
        if (!held && !skip && mode != "ready") throw new ArgumentException(mode);
        Trace = check ? [] : null;
        switch (arm)
        {
#if ORIGINAL
            case "seq": open = Quoting.Service.Quote; break;
#else
            case "open": open = Quoting.Service.Quote; break;
            case "bound": bound = Quoting.ServiceBound.Quote; break;
            case "direct": bound = Direct; break;
            case "matched": bound = Matched; break;
            case "dynamic": open = MatchedQuote; break;
#endif
            default: throw new ArgumentException(arm);
        }
        gate = Gate;
        publish = Publish;
    }

    private void Event(char tag, int value)
    {
        Trace?.Add($"{tag}{value}");
        work.Digest = unchecked(((work.Digest ^ tag) * 1099511628211UL ^ (uint)value) * 1099511628211UL);
    }

    private Task<int> Gate(int id, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        work.First++;
        Event('A', id);
        if (held)
        {
            if (pending != null) throw new Exception("duplicate gate");
            pending = new();
            return pending.Task;
        }
        int value = skip ? 0 : 1;
        Event('a', value);
        return Task.FromResult(value);
    }

    private Task<int> Publish(int amount, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        work.Third++;
        Event('C', amount);
        int receipt = unchecked(amount + 7);
        Event('c', receipt);
        return Task.FromResult(receipt);
    }

    public Work Run(long[]? latencies = null)
    {
        // The second work field stays zero. Only dynamic gate and publication are instrumented.
        work = new(0, 0, 0, 0, 0, 14695981039346656037UL);
        for (int i = 0; i < ids.Length; i++)
        {
            int id = ids[i];
            long start = latencies == null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
            var result = open != null ? open(id, gate, lookup, publish, default) : bound!(id, gate, publish, default);
            if (held)
            {
                if (pending == null || pending.Task.IsCompleted || result.IsCompleted ||
                    work.First != i + 1 || work.Third != i || work.Releases != i || work.Replies != i)
                    throw new Exception("bad gate frontier");
                var source = pending;
                pending = null;
                work.Releases++;
                Event('R', 1);
                Event('a', 1);
                source.SetResult(1);
            }
            else if (!result.IsCompleted) throw new Exception("unexpected suspension");
            int answer = result.GetAwaiter().GetResult();
            if (latencies != null) latencies[i] = System.Diagnostics.Stopwatch.GetTimestamp() - start;
            work.Replies++;
            Event('O', answer);
        }
        return work;
    }
}
