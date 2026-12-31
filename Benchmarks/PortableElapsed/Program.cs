using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Monad.Computation;
using Monad.MapExecution;

static class Program
{
    static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidDataException(reason);
    }

    sealed class Request(EntryRunner runner, object[] input, bool prepared, int expected)
    {
        public void One()
        {
            int value = (int)(prepared ? runner.Run(input) : runner.RunChecked(input));
            Require(value == expected, "incorrect invocation");
        }
    }

    // Called only during an exclusive measurement. Each sample includes its result checks.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Collect(Request request, int count)
    {
        var batches = new long[12];
        long start = Stopwatch.GetTimestamp();
        request.One();
        long first = Stopwatch.GetTimestamp() - start;
        for (int b = 0; b < batches.Length; b++)
        {
            start = Stopwatch.GetTimestamp();
            for (int i = 0; i < count; i++) request.One();
            batches[b] = Stopwatch.GetTimestamp() - start;
        }

        // Diagnostic only. Preserve zero deltas and avoid subtracting timestamp overhead.
        var deltas = new long[512];
        long prior = Stopwatch.GetTimestamp();
        for (int i = 0; i < deltas.Length; i++)
        {
            long now = Stopwatch.GetTimestamp();
            deltas[i] = now - prior;
            prior = now;
        }
        Console.WriteLine(JsonSerializer.Serialize(new {
            Stopwatch.Frequency, Stopwatch.IsHighResolution, first, warm = batches[..3],
            steady = batches[3..], deltas
        }));
    }

    static void Main(string[] args)
    {
        if (args is not [var phase, var mode, var route, var length, var path])
            throw new ArgumentException("phase mode entry size package");
        int n = int.Parse(length);
        Require(n is 17 or 512 && mode is "prepared" or "checked", "cell");
        bool prepared = mode == "prepared";
        int expected = route switch
        {
            "Growth.Newest" or "Shared.Newest" => (n - 1) * 3,
            "Reuse.Run" => (n / 2) * 101 + 9,
            "Growth.Size" => n,
            _ => throw new ArgumentException(route)
        };
        int count = n == 17 ? 8 : 1;
        Require(Environment.ProcessorCount == 1 && Environment.Version.ToString() == "10.0.16" &&
                RuntimeFeature.IsDynamicCodeCompiled && !Debugger.IsAttached &&
                RuntimeInformation.ProcessArchitecture == Architecture.Arm64 &&
                Environment.GetEnvironmentVariable("DOTNET_TieredCompilation") == "0", "execution policy");
        byte[] bytes = File.ReadAllBytes(path);
        string plan = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var package = EntryPackage.Read(bytes);
        var runner = new EntryRunner(package.Link([route], [])[route],
            (_, _) => throw new InvalidOperationException("host call"), null, 65536, null);
        object[] input = [n];
        var request = new Request(runner, input, prepared, expected);
        if (phase == "check")
        {
            var field = typeof(EntryRunner).GetField("columnLoops", BindingFlags.NonPublic | BindingFlags.Instance)!;
            Console.WriteLine((field.GetValue(runner) as IDictionary)?.Count ?? 0);
            for (int i = 0; i < 1 + 12 * count; i++) request.One();
        }
        else if (phase == "measure") Collect(request, count);
        else throw new ArgumentException(phase);
        Require((int)input[0] == n, "argument drift");
        Console.WriteLine(JsonSerializer.Serialize(new {
            route, n, mode, plan, count, expected, calls = 1 + 12 * count,
            runtime = Environment.Version.ToString(), jit = RuntimeFeature.IsDynamicCodeCompiled,
            processors = Environment.ProcessorCount
        }));
    }
}
