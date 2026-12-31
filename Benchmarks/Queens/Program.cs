using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Monad.Runtime;
using Queens;

if (args is ["--check"])
{
    int attacks = 0, decisions = 0;
    for (int left = 0; left < 12; left++)
        for (int right = 0; right < 12; right++)
            for (int distance = 1; distance < 12; distance++)
            {
                int delta = Math.Abs(left - right);
                bool expected = delta == 0 || delta == distance;
                if (Rules.Attacks(left, right, distance) != (expected ? 1 : 0)
                    || Control.Attacks(left, right, distance) != expected
                    || Boundary.Attacks(left, right, distance) != expected)
                    throw new InvalidDataException("Pair rule mismatch.");
                attacks++;
            }
    for (int n = 1; n <= 12; n++)
        for (int placed = 1; placed <= n; placed++)
            for (int depth = 1; depth <= 4; depth++)
                foreach (bool conflict in new[] { true, false })
                {
                    var expected = Control.Decide(conflict, placed, n, depth);
                    if (Generated.Decide(conflict, placed, n, depth) != expected
                        || Boundary.Decide(conflict, placed, n, depth) != expected)
                        throw new InvalidDataException("Branch rule mismatch.");
                    decisions++;
                }
    Console.WriteLine(JsonSerializer.Serialize(new { attacks, decisions }));
    return 0;
}

bool traceRequested = args is ["direct", _, _, _, "--trace"] or ["direct", _, _, _, "--dynamic", "--trace"];
if (traceRequested) args = args[..^1];
bool dynamicSearch = args is ["direct", _, _, _, "--dynamic"];
if (dynamicSearch) args = args[..^1];
if (args.Length != 4 || args[0] is not ("host" or "call" or "cil" or "direct")
    || !int.TryParse(args[1], out int size) || size is < 1 or > 12
    || !int.TryParse(args[2], out int cutoff) || cutoff is < 1 or > 4
    || !int.TryParse(args[3], out int workers) || workers is < 1 or > 256)
{
    Console.Error.WriteLine("Usage: Queens direct|cil|host|call SIZE(1..12) CUTOFF(1..4) WORKERS(1..256) [--dynamic] [--trace] (options only for direct)");
    return 2;
}

using var budget = CpuExecution.Limit(workers);
bool cil = args[0] is "cil" or "direct";
using var policy = dynamicSearch ? PrefixExecution.Redistribute() : null;
using var capture = traceRequested ? TraversalTrace.Begin() : null;
long allocated = GC.GetTotalAllocatedBytes(true);
var start = Stopwatch.GetTimestamp();
PrefixReport result = args[0] switch
{
    "direct" => Monad.Generated.PrefixSearch.Run(size, size, cutoff, workers, default),
    "cil" => FromHost<Generated>(),
    "call" => FromHost<Boundary>(),
    _ => FromHost<Control>()
};
long ticks = Stopwatch.GetTimestamp() - start;
allocated = GC.GetTotalAllocatedBytes(true) - allocated;
int[] known = [0, 1, 0, 0, 2, 10, 4, 40, 92, 352, 724, 2680, 14200];
if (result.Solutions != known[size]) throw new InvalidDataException("Incorrect solution count.");
Console.WriteLine(JsonSerializer.Serialize(new
{
    engine = args[0], size, cutoff, workers, ticks, frequency = Stopwatch.Frequency,
    runtime = Environment.Version.ToString(), processors = Environment.ProcessorCount,
    allocatedBytes = allocated, mapThreads = result.MapThreads,
    solutions = result.Solutions, candidates = result.Candidates, pairs = result.Pairs,
    rejected = result.Rejected, frontier = result.Frontier, mapCalls = dynamicSearch ? 0 : 1, dynamicSearch, trace = capture?.Snapshot(),
    cilAttacks = cil ? result.Pairs : 0, cilDecide = cil ? result.Candidates : 0
}));
return 0;

PrefixReport FromHost<T>() where T : struct, IPolicy
{
    var (counts, parts) = Search.Run<T>(size, cutoff, workers);
    return new(counts.Solutions, counts.Candidates, counts.Pairs, counts.Rejected, counts.Frontier,
        parts.Select(x => x.Thread).Distinct().Count());
}

enum ActionCode { Reject, Count, Queue, Continue }

interface IPolicy
{
    static abstract bool Attacks(int left, int right, int distance);
    static abstract ActionCode Decide(bool conflict, int placed, int size, int cutoff);
}

readonly struct Generated : IPolicy
{
    public static bool Attacks(int left, int right, int distance) => Rules.Attacks(left, right, distance) != 0;
    public static ActionCode Decide(bool conflict, int placed, int size, int cutoff) =>
        (ActionCode)Rules.Decide(conflict ? 1 : 0, placed, size, cutoff);
}

readonly struct Control : IPolicy
{
    public static bool Attacks(int left, int right, int distance) =>
        right == left || right == left - distance || right == left + distance;
    public static ActionCode Decide(bool conflict, int placed, int size, int cutoff) =>
        conflict ? ActionCode.Reject : placed == size ? ActionCode.Count :
        placed == cutoff ? ActionCode.Queue : ActionCode.Continue;
}

// Keep the C# policy behind the same integer signatures as the two CIL exports.
readonly struct Boundary : IPolicy
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Test(int left, int right, int distance) =>
        Control.Attacks(left, right, distance) ? 1 : 0;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Choose(int conflict, int placed, int size, int cutoff) =>
        (int)Control.Decide(conflict != 0, placed, size, cutoff);

    public static bool Attacks(int left, int right, int distance) => Test(left, right, distance) != 0;
    public static ActionCode Decide(bool conflict, int placed, int size, int cutoff) =>
        (ActionCode)Choose(conflict ? 1 : 0, placed, size, cutoff);
}

struct Counts
{
    public long Pairs, Candidates, Rejected;
    public int Solutions, Frontier;
}

readonly record struct Subtree(Counts Totals, int Thread);

static class Search
{
    public static (Counts, Subtree[]) Run<T>(int size, int cutoff, int workers) where T : struct, IPolicy
    {
        List<byte[]> frontier = [];
        Counts total = default;
        Visit<T>(new byte[size], 0, cutoff, frontier, ref total);
        total.Frontier = frontier.Count;
        var results = CollectionExecution.Map(frontier, board =>
        {
            Counts local = default;
            Visit<T>(board, cutoff, cutoff, null, ref local);
            return new Subtree(local, Environment.CurrentManagedThreadId);
        }, workers);
        foreach (var (part, _) in results)
        {
            total.Solutions += part.Solutions;
            total.Candidates += part.Candidates;
            total.Pairs += part.Pairs;
            total.Rejected += part.Rejected;
        }
        return (total, results);
    }

    static void Visit<T>(byte[] board, int row, int cutoff, List<byte[]>? frontier, ref Counts counts)
        where T : struct, IPolicy
    {
        for (int col = 0; col < board.Length; col++)
        {
            board[row] = (byte)col;
            counts.Candidates++;
            bool conflict = Conflict<T>(board, row, ref counts);
            switch (T.Decide(conflict, row + 1, board.Length, cutoff))
            {
                case ActionCode.Reject:
                    counts.Rejected++;
                    break;
                case ActionCode.Count:
                    counts.Solutions++;
                    break;
                case ActionCode.Queue:
                    if (frontier is null || row + 1 != cutoff) throw new InvalidDataException("Invalid frontier.");
                    frontier.Add((byte[])board.Clone());
                    break;
                case ActionCode.Continue:
                    Visit<T>(board, row + 1, cutoff, frontier, ref counts);
                    break;
                default:
                    throw new InvalidDataException("Unknown branch.");
            }
        }
    }

    // Match BOTS ok(): rescan the entire prefix in pair order on each attempt.
    static bool Conflict<T>(byte[] board, int last, ref Counts counts) where T : struct, IPolicy
    {
        for (int i = 0; i < last; i++)
            for (int j = i + 1; j <= last; j++)
            {
                counts.Pairs++;
                if (T.Attacks(board[i], board[j], j - i)) return true;
            }
        return false;
    }
}
