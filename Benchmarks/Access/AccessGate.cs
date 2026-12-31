namespace Access;

internal enum Claim { Shared, Exclusive }
internal enum Admission { OnDemand, Prefetch, Eager }

// One provider-owned identity, reused across aliases. Only queue bookkeeping
// holds a monitor. Readers at the head form a batch, never crossing a writer.
internal sealed class AccessGate
{
    private sealed class Request(Claim claim)
    {
        public readonly Claim Claim = claim;
        public readonly TaskCompletionSource Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public volatile bool Active;
    }

    private readonly Lock sync = new();
    private readonly LinkedList<Request> queue = [];
    private readonly AsyncLocal<Request?> current = new();
    private int readers;
    private bool writer;
    public int Grants { get; private set; }
    public int Queued { get; private set; }
    public int PeakReaders { get; private set; }

    public async Task<T> Run<T>(Claim claim, Func<CancellationToken, Task<T>> body, CancellationToken token = default)
    {
        if (claim is not (Claim.Exclusive or Claim.Shared)) throw new ArgumentOutOfRangeException(nameof(claim));
        token.ThrowIfCancellationRequested();
        if (current.Value is { Active: true }) throw new InvalidOperationException("Recursive provider claim.");
        var request = new Request(claim);
        LinkedListNode<Request> node;
        lock (sync)
        {
            node = queue.AddLast(request);
            Admit();
            if (!request.Active) Queued++;
        }
        try
        {
            await request.Ready.Task.WaitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            current.Value = request;
            return await body(token).ConfigureAwait(false);
        }
        finally
        {
            current.Value = null;
            lock (sync)
            {
                // Cancellation can race a grant. Release the reservation even
                // if WaitAsync threw before the body could start.
                if (node.List != null) queue.Remove(node);
                else
                {
                    request.Active = false;
                    if (claim == Claim.Shared) readers--;
                    else writer = false;
                }
                Admit();
            }
        }
    }

    private void Admit()
    {
        while (!writer && queue.First is { Value: var next })
        {
            if (next.Claim == Claim.Exclusive)
            {
                if (readers != 0) break;
                writer = true;
            }
            else PeakReaders = Math.Max(PeakReaders, ++readers);
            queue.RemoveFirst();
            Grants++;
            next.Active = true;
            next.Ready.SetResult();
        }
    }
}

// Matching a delegate signature checks shape. Separate provider attestations
// describe what callers may omit, abandon or execute as a single update.
[Flags]
internal enum Promise { None = 0, Settles = 1, Omissible = 2, CancelSafe = 4, WholeUpdate = 8 }

internal sealed class Operation<T>(AccessGate owner, Claim claim, Promise promises,
    Func<int, CancellationToken, Task<T>> body)
{
    public Func<int, CancellationToken, Task<T>> Bind(AccessGate expected, Claim required, Promise needs)
    {
        if (owner != expected || claim != required || !promises.HasFlag(needs | Promise.Settles) ||
            (needs.HasFlag(Promise.WholeUpdate) && claim != Claim.Exclusive))
            throw new ArgumentException("Provider identity, access or behavioral promise mismatch.");
        return (arg, ct) => owner.Run(claim, token => body(arg, token), ct);
    }
}
