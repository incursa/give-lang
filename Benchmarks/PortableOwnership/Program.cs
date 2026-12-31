using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

partial class Program
{
    const string Marks = "Marks.Latest", Direct = "Direct.Run", Guarded = "Reuse.Run",
        CharId = "Boundary.EchoChar", BitId = "Boundary.EchoBit", IntId = "Boundary.EchoInt";
    static readonly string[] Routes = [Marks, Direct, Guarded, CharId, BitId, IntId];
    const int Train = 0x1f686, Letter = 0x10437;
    static bool Identity(string route) => route is CharId or BitId or IntId;

    static void Require(bool valid, string reason)
    {
        if (!valid) throw new InvalidDataException(reason);
    }

    static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
    static void Emit(object row) => Console.WriteLine(JsonSerializer.Serialize(row));
    static SourceText Source(string name) =>
        new(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, name + ".gv")), name + ".gv");

    static EntryPackage Compile(string route, string folder)
    {
        string name = route.Split('.')[0];
        SourceText[] files = name == "Marks" ? [Source("Series"), Source(name)] : [Source(name)];
        byte[] wire = new GivePackage([..files], entries: [route]).Model.Write();
        var package = EntryPackage.Read(wire);
        Require(wire.SequenceEqual(package.Write()), "wire drift");
        using var stream = File.Open(Path.Combine(folder, route + ".json"), FileMode.CreateNew);
        stream.Write(wire);
        return package;
    }

    static EntryRunner Bind(EntryPackage package, string route, int? calls = null) =>
        new(package.Link([route], [])[route], (_, _) => throw new Exception("host"), null, 65536, calls);

    static int Answer(string route, int n) => route switch
    {
        Marks => n == 0 ? 33 : n % 2 == 1 ? Train : Letter,
        Direct => DirectAnswer(n),
        Guarded => n < 2 ? 100 : n / 2 * 101 + 9,
        CharId or BitId or IntId => n,
        _ => throw new ArgumentException(route)
    };

    static int DirectAnswer(int n)
    {
        int a = 2, b = 7;
        for (int i = 1; i <= n; i++) (a, b) = (b, a + i);
        return 1009 * a + b;
    }

    static object Argument(string route, int n) => route switch
    {
        CharId => new Rune(n),
        BitId => new Bit(n),
        _ => n
    };

    static int Number(string route, object result) => route switch
    {
        Marks or CharId => ((Rune)result).Value,
        BitId => ((Bit)result).Value,
        _ => (int)result
    };

    static void Refuse<T>(Action call) where T : Exception
    {
        try { call(); }
        catch (T) { return; }
        throw new Exception("missing " + typeof(T).Name);
    }

    // Diagnostic only. Read actual per-instruction eligibility after the first prepared call.
    static (int columns, int folds) Eligibility(EntryRunner runner)
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var fields = typeof(EntryRunner);
        int columns = (fields.GetField("columnLoops", flags)!.GetValue(runner) as IDictionary)?.Count ?? 0;
        object lazy = fields.GetField("prepared", flags)!.GetValue(runner)!;
        object body = lazy.GetType().GetProperty("Value")!.GetValue(lazy)!;
        var code = (Array)body.GetType().GetProperty("Code")!.GetValue(body)!;
        int folds = 0;
        foreach (object? op in code)
        {
            if (op == null) continue;
            if (op.GetType().GetField("Kind")!.GetValue(op)!.ToString() == "Fold" &&
                (bool)op.GetType().GetField("Reuse")!.GetValue(op)!) folds++;
        }
        return (columns, folds);
    }

    static void Check(string route, string folder, bool candidate)
    {
        var package = Compile(route, folder);
        var runner = Bind(package, route);
        int[] values = route switch
        {
            CharId => [0, 65, Train, Letter, 0x10ffff, Train],
            BitId => [0, 1, 0, 1],
            IntId => [0, 17, -1, int.MaxValue, 17],
            _ => [0, 1, 2, 17, 512, 17, 0]
        };
        foreach (int n in values)
        {
            int expected = Answer(route, n);
            object original = Argument(route, n);
            object[] input = [original];
            void Verify(object value) => Require(Number(route, value) == expected &&
                ReferenceEquals(original, input[0]) && Number(Identity(route) ? route : IntId, original) == n, route);
            object fast = runner.Run(input);
            Verify(fast);
            var (columns, folds) = Eligibility(runner);
            Require(columns == (candidate && route == Marks ? 1 : 0), "column path " + route);
            Require(folds == (candidate && route == Direct ? 1 : 0), "carrier path " + route);
            var budget = new CheckedWork(100000, 4096, 10000000);
            var meter = new CheckedWorkMeter(budget);
            object slow = runner.RunChecked(input, default, null, meter);
            Verify(slow);
            var events = new List<IterationEvent>();
            var observed = new CheckedWorkMeter(budget);
            Verify(runner.RunChecked(input, default, new(observe: events.Add), observed));
            Require(observed.Used == meter.Used && observed.DataPeak == meter.DataPeak &&
                    observed.OutputUsed == meter.OutputUsed, "observer changed debit");
            int visits = events.Count(e => e.Phase == IterationPhase.Visit);
            Require(visits == (route == Marks ? n : 0), "cursor visits");
            var log = new ApplicationLog();
            object recorded = runner.RunObserved(input, log);
            Verify(recorded);
            bool? aliases = null;
            if (Identity(route))
            {
                object[] boxes = [original, fast, slow, recorded, runner.Run(input), runner.RunChecked(input)];
                foreach (var box in boxes) Verify(box);
                int distinct = boxes.Distinct(ReferenceEqualityComparer.Instance).Count();
                aliases = !candidate && route != IntId;
                Require(distinct == (aliases.Value ? 1 : boxes.Length), "boundary identity " + route);
            }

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
            Require(meter.OutputUsed == (route == BitId ? 1 : 4) &&
                    exact.Iterations == (Identity(route) ? 0 : n), "logical work");
            Short(exact with { Slots = exact.Slots - 1 });
            if (exact.Iterations > 0) Short(exact with { Iterations = exact.Iterations - 1 });
            if (exact.DataBytes > 0) Short(exact with { DataBytes = exact.DataBytes - 1 });
            Short(exact, meter.OutputUsed - 1);
            if (route is Direct or Guarded)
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
            if (route == Marks && n > 0)
            {
                Refuse<IterationLimitException>(() => runner.Run(input, default, new(n - 1)));
                Refuse<IterationLimitException>(() => runner.RunChecked(input, default, new(n - 1)));
            }
            Emit(new { route, n, expected, columns, folds, aliases, visits, meter.Used, meter.DataPeak,
                meter.OutputUsed, failures, cursor = Hash(JsonSerializer.SerializeToUtf8Bytes(events)),
                log.Truncated, count = log.Events.Count,
                recorded = Hash(JsonSerializer.SerializeToUtf8Bytes(log.Events)) });
        }
        if (Identity(route))
        {
            object wrong = route == CharId ? (object)'A' : true;
            Refuse<InvalidDataException>(() => runner.Run([wrong]));
            Refuse<InvalidDataException>(() => runner.RunChecked([wrong]));
        }
    }

    static void Cold(string folder, bool candidate)
    {
        foreach (string route in Routes) Check(route, folder, candidate);
        const string pick = "Marks.Pick", trap = "Trap.Run";
        var chars = Bind(Compile(pick, folder), pick);
        foreach (int n in new[] { 0, 1, 2, 17, 512 })
        foreach (int i in new[] { -1, 0, 1, n / 2, n - 1, n }.Distinct())
        {
            int expected = i < 0 || i >= n ? 33 : i % 2 == 0 ? Train : Letter;
            Require(((Rune)chars.Run([n, i])).Value == expected &&
                    ((Rune)chars.RunChecked([n, i])).Value == expected, "supplementary pick");
            Emit(new { route = pick, n, i, expected });
        }
        var fail = Bind(Compile(trap, folder), trap);
        Require((int)fail.Run([3]) == 3 && (int)fail.RunChecked([3]) == 3, "pre-fault");
        Require(Eligibility(fail).folds == (candidate ? 1 : 0), "fault carrier");
        Refuse<DivideByZeroException>(() => fail.Run([4]));
        Refuse<DivideByZeroException>(() => fail.RunChecked([4]));
        Require((int)fail.Run([3]) == 3, "post-fault state");
        Emit(new { route = trap, fault = "DivideByZeroException", visit = 4 });
    }

    static void Main(string[] args)
    {
        Require(Environment.Version.ToString() == "10.0.16" && Environment.ProcessorCount == 1 &&
                RuntimeFeature.IsDynamicCodeCompiled && !System.Diagnostics.Debugger.IsAttached &&
                Environment.GetEnvironmentVariable("DOTNET_TieredCompilation") == "0", "deployment");
        if (args is ["check", "stage35b" or "runtime31A", var outDir])
            Cold(outDir, args[1] == "runtime31A");
        else if (args is ["exercise" or "allocation", "stage35b" or "runtime31A", var folder])
        {
            bool collect = args[0] == "allocation";
            Require(!collect || Environment.GetEnvironmentVariable("GIVE_OWNERSHIP_APPROVED") is { Length: 64 },
                    "need reviewed admission pin");
            Exercise(folder, args[1] == "runtime31A", collect);
        }
        else throw new ArgumentException("mode BUILD FOLDER");
    }
}
