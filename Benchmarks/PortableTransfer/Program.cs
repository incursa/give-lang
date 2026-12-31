using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

static class Program
{
    const string Fold = "Reuse.Run";
    static readonly string[] Routes = ["Growth.Newest", Fold, "Growth.Size", "Shared.Newest"];

    static void Require(bool ok, string why)
    {
        if (!ok) throw new InvalidDataException(why);
    }

    static int Oracle(string route, int n) => route switch
    {
        "Growth.Newest" or "Shared.Newest" => n == 0 ? -1 : 3 * (n - 1),
        "Growth.Size" => n,
        Fold => n < 2 ? 100 : 101 * (n / 2) + 9,
        _ => throw new ArgumentException(route)
    };

    static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
    static void Emit(object row) => Console.WriteLine(JsonSerializer.Serialize(row));
    static SourceText FileSource(string name) =>
        new(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, name + ".gv")), name + ".gv");

    static byte[] Compile(string route)
    {
        SourceText[] files = route == Fold ? [FileSource("Reuse")] :
            [FileSource("Series"), FileSource(route.Split('.')[0])];
        return new GivePackage([..files], entries: [route]).Model.Write();
    }

    static EntryRunner Bind(EntryPackage package, string route, int? calls = null) =>
        new(package.Link([route], [])[route], (_, _) => throw new Exception("host call"), null, 65536, calls);

    static void Refuse<T>(Action call) where T : Exception
    {
        try { call(); }
        catch (T) { return; }
        throw new Exception("missing " + typeof(T).Name);
    }

    static void Check(string build, string route, string folder)
    {
        byte[] wire = Compile(route);
        var package = EntryPackage.Read(wire);
        Require(wire.SequenceEqual(package.Write()) && package.UsesRetainedFolds == (route == Fold), route);
        using (var stream = File.Open(Path.Combine(folder, route + ".json"), FileMode.CreateNew))
            stream.Write(wire);
        var runner = Bind(package, route);
        var field = typeof(EntryRunner).GetField("columnLoops", BindingFlags.NonPublic | BindingFlags.Instance)!;
        int eligible = (field.GetValue(runner) as IDictionary)?.Count ?? 0;
        Emit(new { route, plan = Hash(wire), bytes = wire.Length, eligible });
        Require(eligible == (route == "Growth.Size" || (route == "Growth.Newest" && build == "phase29") ? 1 : 0),
                "unexpected column transfer " + route);
        foreach (int n in new[] { 0, 1, 2, 17, 512, 17, 0 })
        {
            object[] input = [n];
            int answer = Oracle(route, n);
            void Verify(object value) => Require((int)value == answer && (int)input[0] == n, route);
            Verify(runner.Run(input));
            var budget = new CheckedWork(100000, 4096, 10000000);
            var meter = new CheckedWorkMeter(budget);
            Verify(runner.RunChecked(input, default, null, meter));
            var events = new List<IterationEvent>();
            var observed = new CheckedWorkMeter(budget);
            Verify(runner.RunChecked(input, default, new(observe: events.Add), observed));
            Require(observed.Used == meter.Used && observed.DataPeak == meter.DataPeak &&
                    observed.OutputUsed == meter.OutputUsed, "observer accounting");
            int visits = events.Count(e => e.Phase == IterationPhase.Visit);
            Require(visits == (route == Fold ? 0 : n), "cursor visits " + route);
            var log = new ApplicationLog();
            Verify(runner.RunObserved(input, log));
            var exact = meter.Used with { DataBytes = meter.DataPeak };
            Verify(runner.RunChecked(input, default, null, new(exact, meter.OutputUsed)));
            var failures = new List<object>();
            void Short(CheckedWork cap, long output = long.MaxValue)
            {
                var limited = new CheckedWorkMeter(cap, output);
                try { runner.RunChecked(input, default, null, limited); }
                catch (CheckedWorkLimitException e)
                {
                    failures.Add(new { e.Resource, e.Limit, limited.Used, limited.DataPeak, limited.OutputUsed });
                    return;
                }
                throw new Exception("quota bypass");
            }
            Short(exact with { Slots = exact.Slots - 1 });
            if (exact.Iterations > 0) Short(exact with { Iterations = exact.Iterations - 1 });
            if (exact.DataBytes > 0) Short(exact with { DataBytes = exact.DataBytes - 1 });
            Require(meter.OutputUsed == sizeof(int) && meter.Used.Iterations == n, "logical work");
            Short(exact, meter.OutputUsed - 1);
            if (route == Fold)
            {
                var sufficient = Bind(package, route, n);
                Verify(sufficient.Run(input));
                Verify(sufficient.RunChecked(input));
                if (n > 0)
                {
                    var limited = Bind(package, route, n - 1);
                    Refuse<EntryCallLimitException>(() => limited.Run(input));
                    Refuse<EntryCallLimitException>(() => limited.RunChecked(input));
                }
            }
            else if (n > 0)
            {
                Refuse<IterationLimitException>(() => runner.Run(input, default, new(n - 1)));
                Refuse<IterationLimitException>(() => runner.RunChecked(input, default, new(n - 1)));
            }
            Emit(new { route, n, answer, visits, meter.Used, meter.DataPeak, meter.OutputUsed, failures,
                cursor = Hash(JsonSerializer.SerializeToUtf8Bytes(events)), log.Truncated, count = log.Events.Count,
                recorded = Hash(JsonSerializer.SerializeToUtf8Bytes(log.Events)) });
        }
    }

    static void Alloc(string route, byte[] wire, int n, bool prepared)
    {
        object[] input = [n];
        int expected = Oracle(route, n);
        int count = n == 17 ? 8 : 1;
        long start = GC.GetAllocatedBytesForCurrentThread();
        var package = EntryPackage.Read(wire);
        long read = GC.GetAllocatedBytesForCurrentThread();
        var runner = Bind(package, route);
        long bind = GC.GetAllocatedBytesForCurrentThread();
        int One() => (int)(prepared ? runner.Run(input) : runner.RunChecked(input));
        Require(One() == expected, "first");
        long first = GC.GetAllocatedBytesForCurrentThread();
        long[] samples = new long[12];
        for (int i = 0; i < samples.Length; i++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int j = 0; j < count; j++) Require(One() == expected, "answer");
            samples[i] = GC.GetAllocatedBytesForCurrentThread() - before;
        }
        Emit(new { route, n, prepared, count, read = read - start, bind = bind - read,
                   first = first - bind, samples });
    }

    public static void Main(string[] args)
    {
        Require(Environment.Version.ToString() == "10.0.16" && Environment.ProcessorCount == 1 &&
                RuntimeFeature.IsDynamicCodeCompiled && !System.Diagnostics.Debugger.IsAttached, "deployment");
        if (args is ["check", "stage27" or "phase29", var outDir])
            foreach (string route in Routes) Check(args[1], route, outDir);
        else if (args is ["alloc", var directory])
            foreach (string route in Routes)
            {
                var wire = File.ReadAllBytes(Path.Combine(directory, route + ".json"));
                foreach (int n in new[] { 17, 512 })
                    foreach (bool prepared in new[] { true, false }) Alloc(route, wire, n, prepared);
            }
        else throw new ArgumentException("check BUILD OUT or alloc PLANS");
    }
}
