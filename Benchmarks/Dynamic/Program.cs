using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Dynamic;

try
{
    if (args.Length % 2 != 0) throw new ArgumentException("Expected --option value pairs");
    var options = args.Chunk(2).ToDictionary(x => x[0], x => x[1]);
    string Take(string key, string fallback) => options.Remove(key, out var value) ? value : fallback;
    int Number(string key, int fallback, int min, int max)
    {
        if (!int.TryParse(Take(key, fallback.ToString()), out int n) || n < min || n > max)
            throw new ArgumentException($"{key} must be in {min}..{max}");
        return n;
    }

    var scenario = Take("--case", "tree");
    var mode = Take("--mode", "plan");
    int workers = Number("--workers", mode == "direct" ? 1 : 2, 1, 2);
    int repeats = Number("--repeats", 3, 1, 30);
    if (mode is not ("direct" or "batch" or "plan" or "fresh") || mode == "direct" && workers != 1)
        throw new ArgumentException("Expected direct (1 worker), batch, plan or fresh");
    void EndOptions()
    {
        if (options.Count != 0) throw new ArgumentException("Unexpected option: " + options.Keys.First());
    }

    var probe = new Pool(workers, probe: true);
    var pool = new Pool(workers, probe: false);
    var counters = new Counters();
    var system = new { runtime = RuntimeInformation.FrameworkDescription, os = Environment.OSVersion.Platform.ToString(),
        arch = RuntimeInformation.ProcessArchitecture.ToString(), cores = Environment.ProcessorCount,
        tiering = Environment.GetEnvironmentVariable("DOTNET_TieredCompilation") };

    (object, object) Measure<T>(Func<T> run, T expected, int inner) where T : struct, IEquatable<T>
    {
        if (!run().Equals(expected)) throw new InvalidDataException("Warm-up disagrees with probe");
        var ns = new double[repeats];
        var bytes = new double[repeats];
        for (int sample = 0; sample < repeats; sample++)
        {
            long before = GC.GetTotalAllocatedBytes(true);
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < inner; i++)
                if (!run().Equals(expected)) throw new InvalidDataException("Changing result");
            ns[sample] = Stopwatch.GetElapsedTime(start).TotalNanoseconds / inner;
            bytes[sample] = (GC.GetTotalAllocatedBytes(true) - before) / (double)inner;
        }
        var ordered = ns.Order().ToArray();
        double median = (ordered[(repeats - 1) / 2] + ordered[repeats / 2]) / 2;
        int peak = mode == "direct" ? 1 : probe.Peak;
        if (peak < 1 || peak > workers) throw new InvalidDataException("Admission error");
        return (new { system, inner, samplesNs = ns, allocatedBytes = bytes, counters },
            new { medianNs = median, meanBytes = bytes.Average(), peak });
    }

    object Pair()
    {
        int rounds = Number("--rounds", 8_000_000, 0, 8_000_000);
        EndOptions();
        if (mode == "fresh") throw new ArgumentException("fresh is a traversal variant");
        Job[] jobs = [new(123456789, rounds, 0, 1), new(987654321, rounds, 0, 2)];
        var values = new Visit[2];
        var slots = new Visit[6];
        var fragment = mode == "plan" ? new Fragment(2, tree: false) : null;
        counters.PlansBuilt = fragment == null ? 0 : 1;
        var timed = new Counters();
        (uint, uint, uint) Run(Pool scheduler, Counters stats)
        {
            uint x, y;
            if (mode == "direct")
            {
                x = Kernel.Mix(jobs[0].Seed, rounds);
                y = Kernel.Mix(jobs[1].Seed, rounds);
            }
            else
            {
                stats.Batches++;
                stats.PeakBatch = 2;
                if (fragment != null) fragment.Execute(jobs, values, slots, scheduler, stats);
                else scheduler.Map(2, i => values[i] = Kernel.Evaluate(jobs[i]));
                x = values[0].Hash;
                y = values[1].Hash;
            }
            return (x, y, unchecked(x + y));
        }
        var result = Run(probe, counters);
        var (evidence, metrics) = Measure(() => Run(pool, timed), result, rounds < 1000 ? 256 : rounds < 100000 ? 32 : 1);
        return new { track = "A", scenario, mode, workers, rounds, reps = repeats, left = result.Item1,
            right = result.Item2, pair = result.Item3, evidence, metrics };
    }

    object Traverse()
    {
        int depth = Number("--depth", 20, 0, 22);
        int width = Number("--width", 32, 1, Fragment.MaxWidth);
        int limit = Number("--limit", 100000, 1, 100000);
        int capacity = Number("--pending", 1024, 1, 4096);
        EndOptions();
        var tree = new Tree(depth, width, limit, capacity);
        Answer Run(Pool scheduler, Counters stats) =>
            mode == "direct" ? tree.Direct() : tree.Run(mode, scheduler, stats);
        var result = Run(probe, counters);
        if (mode is "fresh" or "plan" &&
            (counters.Skipped != result.Nodes || counters.Executed != 5 * result.Nodes + counters.Batches))
            throw new InvalidDataException("Invalid guard counts");
        var (evidence, metrics) = Measure(() => Run(pool, new Counters()), result, 1);
        return new { track = "B", scenario, mode, workers, depth, width, limit, capacity, reps = repeats,
            result.Total, result.Nodes, result.Leaves, result.Fingerprint, result.Iterations, evidence, metrics };
    }

    var report = scenario switch
    {
        "tree" => Traverse(),
        "pair" => Pair(),
        _ => throw new ArgumentException("Expected --case tree or pair")
    };
    Console.WriteLine(JsonSerializer.Serialize(report, JsonSerializerOptions.Web));
    return 0;
}
catch (Exception error) when (error is ArgumentException or InvalidDataException or OverflowException)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
