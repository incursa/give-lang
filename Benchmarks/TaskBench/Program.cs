using System.Collections.Immutable;
using Stopwatch = System.Diagnostics.Stopwatch;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Monad.Computation;
using Monad.PlanRunner;
#if SCHEDULER
using Monad.Scheduler;
#endif

// Trusted inputs from run.py only. A process owns one graph, reused without overlap.
if (args.Length != 7) throw new ArgumentException("mode type width steps iterations samples batch");
var (mode, type) = (args[0], args[1]);
int width = int.Parse(args[2]), steps = int.Parse(args[3]), iterations = int.Parse(args[4]);
int samples = int.Parse(args[5]), batch = int.Parse(args[6]);
if (width is < 1 or > 255 || steps is < 1 or > 255 || iterations < 0 || samples < 1 || batch < 1)
    throw new ArgumentOutOfRangeException(nameof(args));
var graph = Native.tb_create(type, width, steps, iterations, out int n);
try
{
    if (n is < 1 or > 255)
    {
        Console.Error.WriteLine("Expected 1..255 points plus one completion slot.");
        Environment.ExitCode = 2;
        return;
    }
    var activities = ImmutableArray.CreateBuilder<Activity>(n + 1);
    var sink = Enumerable.Repeat(true, n + 1).ToArray();
    var buffer = new int[n];
    for (int id = 1; id <= n; id++)
    {
        int count = Native.tb_describe(graph, id, out int t, out int x, buffer, buffer.Length);
        var inputs = buffer[..count];
        foreach (int dep in inputs) sink[dep] = false;
        activities.Add(new(id, Form.Apply, $"p{t}_{x}", "int", [.. inputs], [], []));
    }
    activities.Add(new(n + 1, Form.Constant, "complete", "int", [], [],
        [.. Enumerable.Range(1, n).Where(id => sink[id])], Literal: 0));
    var plan = Plan.Create(activities.MoveToImmutable(), n + 1);

    if (mode is "check" or "measure")
    {
        string json = PlanDocument.Write([new($"{type}_{width}_{steps}", plan)]);
        plan = PlanDocument.Read(Encoding.UTF8.GetBytes(json)).Single().Plan;
        if (mode == "check") Console.WriteLine(json);
    }
    else if (mode != "once") throw new ArgumentException("Unknown mode");

    int[]? audit = null;
    void Execute(int id)
    {
        if (audit is not null && Interlocked.Increment(ref audit[id]) != 1)
            throw new InvalidDataException("Duplicate point");
        Native.tb_point(graph, id);
    }
    void Verify()
    {
        if (Native.tb_valid(graph) == 0) throw new InvalidDataException("Bad point outputs");
    }
#if SCHEDULER
    var cpu = new CpuPlan(plan);
    long Point(Activity a, ReadOnlySpan<long> inputs, CancellationToken token)
    {
        if (audit != null && !inputs.SequenceEqual(a.Inputs.Select(i => (long)i).ToArray()))
            throw new InvalidDataException("Wrong scheduler handles");
        Execute(a.Id);
        return a.Id;
    }
    var counters = new Dictionary<string, object>();
    void Schedule(int workers)
    {
        var r = cpu.Run(Point, workers: workers);
        if (!r.Success || r.Value != 0 || r.Skipped != 0 || r.Peak > workers ||
            r.Completed != n + 1 || r.Started != n + 1 || r.Blocked != 0)
            throw new InvalidDataException("Scheduler failure");
        if (audit != null)
            counters[$"cpu{workers}"] = new { r.Started, r.Completed, r.Skipped, r.Blocked, r.Peak, r.Queued };
    }
    if (mode == "once")
    {
        Schedule(2);
        Verify();
        Console.WriteLine(n);
        return;
    }
#endif

    // Restricted control: all points demanded and pure, no guards or ordered edges.
    var points = plan.Steps.Take(n).Select(s => s.Activity).ToArray();
    var depths = new int[n + 1];
    foreach (var a in points)
        depths[a.Id] = 1 + a.Inputs.Select(i => depths[i]).DefaultIfEmpty().Max();
    var levels = points.GroupBy(a => depths[a.Id]).OrderBy(g => g.Key)
        .Select(g => g.Select(a => a.Id).ToArray()).ToArray();
    var options = new ParallelOptions { MaxDegreeOfParallelism = 2 };
    void Levels()
    {
        foreach (var level in levels)
            if (level.Length == 1) Execute(level[0]);
            else Parallel.For(0, level.Length, options, i => Execute(level[i]));
    }
#if !SCHEDULER
    if (mode == "once")
    {
        Levels();
        Verify();
        Console.WriteLine(n);
        return;
    }

#endif
    var bindings = points.ToDictionary(a => a.Name, a => new Binding(
        a.Inputs.Select(_ => "int").ToArray(), "int", Effect.Pure, null, (inputs, _) =>
        {
            if (audit is not null && !inputs.Cast<int>().SequenceEqual(a.Inputs))
                throw new InvalidDataException("Wrong producer handles");
            Execute(a.Id);
            return Task.FromResult<object>(a.Id);
        }));
    var runs = new Dictionary<string, Action>
    {
        ["nativeSerial"] = () => Native.tb_serial(graph),
        ["planSerial"] = () => { foreach (var a in points) Execute(a.Id); },
        ["planLevels2"] = Levels,
        ["interpreterSync"] = () =>
        {
            if ((int)Interpreter.Run(plan, [], bindings).GetAwaiter().GetResult() != 0)
                throw new InvalidDataException("Wrong completion");
        }
    };
#if SCHEDULER
    runs["cpu1"] = () => Schedule(1);
    runs["cpu2"] = () => Schedule(2);
#endif
    foreach (var (key, run) in runs)
    {
        Native.tb_reset(graph);
        audit = new int[n + 1];
        run();
        Verify();
        if (key != "nativeSerial" && audit.Skip(1).Any(count => count != 1))
            throw new InvalidDataException($"Skipped point in {key}");
        audit = null;
    }
    if (mode == "check") return;

    // Rotate order. Output scans, JIT warm-up and audit counters stay outside samples.
    var times = runs.Keys.ToDictionary(k => k, _ => new long[samples]);
    var keys = runs.Keys.ToArray();
    foreach (var run in runs.Values) for (int i = 0; i < 3; i++) run();
    for (int s = 0; s < samples; s++)
    {
        for (int i = 0; i < keys.Length; i++)
        {
            string key = keys[(i + s) % keys.Length];
            var run = runs[key];
            Native.tb_reset(graph);
            long start = Stopwatch.GetTimestamp();
            for (int j = 0; j < batch; j++) run();
            times[key][s] = Stopwatch.GetTimestamp() - start;
            Verify();
        }
    }
    Console.WriteLine(JsonSerializer.Serialize(new {
        runtime = Environment.Version.ToString(), frequency = Stopwatch.Frequency, batch, ticks = times,
#if SCHEDULER
        schedulerAudit = counters,
#endif
        tasks = n, edges = points.Sum(a => a.Inputs.Length), depth = levels.Length,
        levelWidths = levels.Select(l => l.Length)
    }));
}
finally
{
    Native.tb_destroy(graph);
}

static class Native
{
    const string Lib = "tbbridge";
    [DllImport(Lib)] internal static extern nint tb_create(string type, int width, int steps, int iterations, out int count);
    [DllImport(Lib)] internal static extern void tb_destroy(nint g);
    [DllImport(Lib)] internal static extern int tb_describe(nint g, int id, out int t, out int x, [Out] int[] inputs, int capacity);
    [DllImport(Lib)] internal static extern void tb_point(nint g, int id);
    [DllImport(Lib)] internal static extern void tb_serial(nint g);
    [DllImport(Lib)] internal static extern void tb_reset(nint g);
    [DllImport(Lib)] internal static extern int tb_valid(nint g);
}
