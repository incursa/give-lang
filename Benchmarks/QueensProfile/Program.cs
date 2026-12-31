using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Monad.Runtime;
using Queens;

if (args is ["--rules"])
{
    int triples = 0, decisions = 0;
    for (int left = 0; left < 12; left++)
        for (int right = 0; right < 12; right++)
            for (int gap = 1; gap < 12; gap++)
            {
                int distance = Math.Abs(left - right);
                int expected = distance == 0 || distance == gap ? 1 : 0;
                if (Delta.Test(left, right, gap) != expected || Rules.Attacks(left, right, gap) != expected ||
                    Control.Attacks(left, right, gap) != (expected != 0))
                    throw new InvalidDataException("Pair predicate mismatch.");
                triples++;
            }
    for (int size = 1; size <= 12; size++)
        for (int depth = 1; depth <= 4; depth++)
            for (int row = 1; row <= size; row++)
                for (int conflict = 0; conflict < 2; conflict++)
                {
                    int expected = (int)Control.Decide(conflict != 0, row, size, depth);
                    if (Delta.Choose(conflict, row, size, depth) != expected ||
                        Rules.Decide(conflict, row, size, depth) != expected)
                        throw new InvalidDataException("Placement mismatch.");
                    decisions++;
                }
    static string Il(Type type, string name) =>
        Convert.ToHexString(type.GetMethod(name)!.GetMethodBody()!.GetILAsByteArray()!);
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        triples, decisions, original = Il(typeof(Control), "Attacks"),
        delta = Il(typeof(Delta), "Test"), cil = Il(typeof(Rules), "Attacks"),
        choose = Il(typeof(Delta), "Choose"), decide = Il(typeof(Rules), "Decide")
    }));
    return 0;
}

if (args.Length != 4 || !int.TryParse(args[0], out int n) || n is < 1 or > 12 ||
    !int.TryParse(args[1], out int workers) || workers is < 1 or > 2 ||
    !int.TryParse(args[2], out var rounds) || rounds is < 1 or > 100 ||
    !int.TryParse(args[3], out int seed))
{
    Console.Error.WriteLine("Usage: QueensProfile N WORKERS ROUNDS SEED");
    return 2;
}

using var budget = CpuExecution.Limit(workers);
var jobs = new List<(string Rule, string Counters, Func<(Counts, Subtree[])> Run)>();
void Register<T>(string rule) where T : struct, IPolicy
{
    jobs.Add((rule, "all", () => Search.Run<T>(n, 3, workers)));
    jobs.Add((rule, "placement", () => NoPairs.Run<T>(n, 3, workers)));
    jobs.Add((rule, "none", () => NoCounters.Run<T>(n, 3, workers)));
}
Register<Control>("original");
Register<Bridge>("bridge");
Register<Delta>("delta");
Register<Generated>("cil");

int[] known = [0, 1, 0, 0, 2, 10, 4, 40, 92, 352, 724, 2680, 14200];
int[] order = Enumerable.Range(0, jobs.Count).ToArray();
var random = new Random(seed);
var samples = new List<object>();
int[]? reference = null;
for (int trial = 0; trial <= rounds; trial++)
{
    if (trial == 0 || trial % 2 == 1) random.Shuffle(order);
    else Array.Reverse(order);
    foreach (var index in order)
    {
        var job = jobs[index];
        long start = Stopwatch.GetTimestamp();
        var (total, parts) = job.Run();
        long ticks = Stopwatch.GetTimestamp() - start;
        int[] byPrefix = parts.Select(x => x.Totals.Solutions).ToArray();
        reference ??= byPrefix;
        if (total.Solutions != known[n] || !reference.AsSpan().SequenceEqual(byPrefix))
            throw new InvalidDataException($"Result mismatch in {job.Rule} / {job.Counters}");
        samples.Add(new
        {
            trial, rule = job.Rule, counters = job.Counters, ticks,
            solutions = total.Solutions, frontier = total.Frontier,
            candidates = total.Candidates, pairs = total.Pairs, rejected = total.Rejected,
            participants = parts.Select(x => x.Thread).Distinct().Count()
        });
    }
}
Console.WriteLine(JsonSerializer.Serialize(new
{
    n, workers, seed, rounds, cutoff = 3, frequency = Stopwatch.Frequency,
    runtime = Environment.Version.ToString(), byPrefix = reference, samples
}));
return 0;

// Hold the original pair test fixed while changing only the placement decision.
readonly struct Bridge : IPolicy
{
    public static bool Attacks(int left, int right, int distance) => Control.Attacks(left, right, distance);
    public static ActionCode Decide(bool conflict, int placed, int size, int cutoff) =>
        (ActionCode)Rules.Decide(conflict ? 1 : 0, placed, size, cutoff);
}

// Use the same integer interface, signed differences and early returns as Queens.msf.
readonly struct Delta : IPolicy
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Test(int left, int right, int distance)
    {
        int delta = left - right;
        if (delta == 0) return 1;
        if (delta - distance == 0) return 1;
        return delta + distance == 0 ? 1 : 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Choose(int conflict, int placed, int size, int cutoff)
    {
        if (conflict != 0) return 0;
        if (size - placed == 0) return 1;
        return cutoff - placed != 0 ? 3 : 2;
    }

    public static bool Attacks(int left, int right, int distance) => Test(left, right, distance) != 0;
    public static ActionCode Decide(bool conflict, int placed, int size, int cutoff) =>
        (ActionCode)Choose(conflict ? 1 : 0, placed, size, cutoff);
}
