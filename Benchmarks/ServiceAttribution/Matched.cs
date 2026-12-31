using Monad.Runtime;
using Provider = System.Func<int, System.Threading.CancellationToken, System.Threading.Tasks.Task<int>>;

sealed partial class Job
{
    // The comparison deliberately has no frame, resume switch or generic sequence dispatcher.
    private static async Task<int> MatchedQuote(int request, Provider authorize, Provider lookup,
                                                 Provider publish, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(authorize);
        ArgumentNullException.ThrowIfNull(lookup);
        ArgumentNullException.ThrowIfNull(publish);
        token.ThrowIfCancellationRequested();
        var trace = ControlTrace.Current;
        int allowed = await Isolated(authorize, request, token, trace, 2, "Authorize").ConfigureAwait(false);
        int response = -1;
        if (allowed != 0)
        {
            int factor = await Isolated(lookup, request, token, trace, 3, "Lookup").ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            int amount = unchecked(Library.Div(12000, factor) + request);
            response = await Isolated(publish, amount, token, trace, 7, "Publish").ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
        return response;
    }

    private static async ValueTask<int> Isolated(Provider read, int argument, CancellationToken token,
                                                  ControlTrace? trace, int slot, string name)
    {
        token.ThrowIfCancellationRequested();
        trace?.Record("Quote", slot, name, "start");
        try
        {
            var task = read(argument, token) ?? throw new InvalidDataException("A CLR read returned a null task.");
            int result = await task.ConfigureAwait(false);
            trace?.Record("Quote", slot, name, "ok");
            return result;
        }
        catch (OperationCanceledException ex) when (token.IsCancellationRequested && token == ex.CancellationToken)
        {
            trace?.Record("Quote", slot, name, "canceled");
            throw;
        }
        catch (Exception ex)
        {
            trace?.Record("Quote", slot, name, "failed");
            if (ex is OperationCanceledException)
                throw new InvalidDataException("Callback cancellation did not match the invocation.", ex);
            throw;
        }
    }

    private static Triple Select(string arm) => arm switch
    {
        "direct" => Reference,
        "matched" => MatchedQuote,
        "give" => Quoting.Service.Quote,
        _ => throw new ArgumentException(arm)
    };
}
