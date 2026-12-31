using Monad.Runtime;
using Provider = System.Func<int, System.Threading.CancellationToken, System.Threading.Tasks.Task<int>>;

sealed partial class Job
{
    private static Double Select(string arm) => arm switch
    {
        "give" => Matched.Flows.Balance,
        "direct" => PairReference,
        "matched" => BalanceReference,
        _ => throw new ArgumentException(arm)
    };

    // Straight-line domain code. The five async scopes match result, binary,
    // operand collection, admission and provider invocation respectively.
    private static async Task<int> BalanceReference(int account, Provider asset, Provider offset, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(asset);
        ArgumentNullException.ThrowIfNull(offset);
        ct.ThrowIfCancellationRequested();
        int value = await Sum(account, asset, offset, ControlTrace.Current, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return value;
    }

    private static async Task<int> Sum(int account, Provider asset, Provider offset,
                                        ControlTrace? trace, CancellationToken ct)
    {
        var (a, b) = await Inputs(account, asset, offset, trace, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return unchecked(a + b);
    }

    private static async ValueTask<(int, int)> Inputs(int id, Provider asset, Provider offset,
                                                       ControlTrace? trace, CancellationToken ct)
    {
        Task<int> left = Start(asset, id, 2, "Asset", trace, ct);
        Task<int> right = Start(offset, id, 3, "Offset", trace, ct);
        if (!left.IsCompletedSuccessfully || !right.IsCompletedSuccessfully)
        {
            try { await Task.WhenAll((Task)left, right).ConfigureAwait(false); }
            catch
            {
                if (left.IsFaulted && right.IsFaulted)
                    throw new AggregateException(left.Exception!.InnerException!, right.Exception!.InnerException!);
                throw;
            }
        }
        return (left.Result, right.Result);
    }

    private static async Task<int> Start(Provider reader, int id, int slot, string name,
                                         ControlTrace? trace, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return await Invoke(reader, id, slot, name, trace, ct).ConfigureAwait(false);
    }

    private static async Task<int> Invoke(Provider reader, int id, int slot, string name,
                                          ControlTrace? trace, CancellationToken ct)
    {
        trace?.Record("Balance", slot, name, "start");
        try
        {
            var task = reader(id, ct) ?? throw new InvalidDataException("A CLR read returned a null task.");
            var value = await task.ConfigureAwait(false);
            trace?.Record("Balance", slot, name, "ok");
            return value;
        }
        catch (OperationCanceledException e) when (ct.IsCancellationRequested && e.CancellationToken == ct)
        {
            trace?.Record("Balance", slot, name, "canceled");
            throw;
        }
        catch (Exception e)
        {
            trace?.Record("Balance", slot, name, "failed");
            if (e is OperationCanceledException)
                throw new InvalidDataException("Callback cancellation did not match the invocation.", e);
            throw;
        }
    }
}
