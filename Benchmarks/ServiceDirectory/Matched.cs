using Monad.Runtime;
using Provider = System.Func<int, System.Threading.CancellationToken, System.Threading.Tasks.Task<int>>;

sealed partial class Job
{
    private static Triple Select(string arm) => arm switch
    {
        "give" => Matched.Flows.Directory,
        "matched" => DirectoryReference,
        "direct" => ChainReference,
        _ => throw new ArgumentException(arm)
    };

    private static async Task<int> DirectoryReference(int account, Provider resolve, Provider fetch, Provider badge,
                                                      CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(resolve);
        ArgumentNullException.ThrowIfNull(fetch);
        ArgumentNullException.ThrowIfNull(badge);
        token.ThrowIfCancellationRequested();
        var trace = ControlTrace.Current;
        int shard = await Isolated(resolve, account, token, trace, 2, "Resolve").ConfigureAwait(false);
        int entry = await Isolated(fetch, shard, token, trace, 3, "Fetch").ConfigureAwait(false);
        int answer = await Isolated(badge, entry, token, trace, 4, "Badge").ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return answer;
    }
}
