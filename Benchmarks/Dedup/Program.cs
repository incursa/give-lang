using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace Dedup;

internal static class Program
{
    private static int Main(string[] args)
    {
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
        try
        {
#if DEDUP_ROI_ONLY
            // A trimmed benchmark binary must reject other commands before any file I/O.
            if (args.Length == 0 || args[0] != "roi")
                throw new ArgumentException("This build supports only roi.");
            var report = (RoiReport)Run(args, stop.Token);
            Console.WriteLine(JsonSerializer.Serialize(report, RoiJson.Default.RoiReport));
#else
            var result = Run(args, stop.Token);
            Console.WriteLine(result is RoiReport report
                ? JsonSerializer.Serialize(report, RoiJson.Default.RoiReport)
                : JsonSerializer.Serialize(result));
#endif
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e.GetBaseException().Message);
            return stop.IsCancellationRequested ? 130 : 1;
        }
    }

    private static object Run(string[] args, CancellationToken token)
    {
        if (args is ["check"]) return Checks.Run();
        if (args.Length % 2 != 1 || args[0] is not ("encode" or "decode" or "kernel" or "roi"))
            throw new ArgumentException("Expected check, kernel, encode, roi or decode with --name value options.");
        var options = new Dictionary<string, string>();
        for (int i = 1; i < args.Length; i += 2) options.Add(args[i], args[i + 1]);
        string Get(string name, string? fallback = null) => options.Remove("--" + name, out var v)
            ? v : fallback ?? throw new ArgumentException($"Missing --{name}");
        void End()
        {
            if (options.Count != 0) throw new ArgumentException($"Unknown option {options.Keys.First()}");
        }

        string input = Get("input");
        if (args[0] == "decode")
        {
            string destination = Get("output");
            End();
            using var result = new StagedFile(destination);
            Stats stats;
            using (var ddp = File.OpenRead(input))
            using (var raw = result.Create())
                stats = Codec.Decode(ddp, raw, token);
            string sha = Sha256(result.Path);
            token.ThrowIfCancellationRequested();
            result.Publish();
            return new { mode = "host", output_bytes = stats.Bytes, output_sha256 = sha,
                chunks = stats.Chunks, unique = stats.Unique, decisions_sha256 = stats.Hash };
        }

        string mode = Get("mode", "cil"), cuts = Get("cuts", "serial");
        if (mode is not ("cs" or "cil") || cuts is not ("serial" or "pthreads"))
            throw new ArgumentException("Expected --mode cs|cil and --cuts serial|pthreads.");
        int workers = int.Parse(Get("workers", args[0] == "kernel" ? "1" :
            Math.Clamp(Environment.ProcessorCount, 1, 256).ToString())), window = int.Parse(Get("window", "64"));
        string schedule = args[0] is "encode" or "roi" ? Get("schedule", "window") : "window";
        if (args[0] != "roi" && schedule is "partitioned" or "indexed")
            throw new ArgumentException("Partitioned scan requires a preloaded ROI invocation.");
        var settings = new Settings(mode == "cil", cuts == "pthreads", workers, window, schedule);
        settings.Validate();
        if (args[0] == "kernel")
        {
            int warmup = int.Parse(Get("warmup", "2")), repeat = int.Parse(Get("repeat", "5"));
            End();
            if (warmup is < 0 or > 10000 || repeat is < 1 or > 10000)
                throw new ArgumentException("Invalid warmup/repeat count.");
            byte[] bytes = File.ReadAllBytes(input);
            var ticks = new long[repeat];
            Stats? stats = null;
            for (int i = -warmup; i < repeat; i++)
            {
                var (actual, elapsed) = Pipeline.Kernel(bytes, settings, token);
                stats ??= actual;
                if (actual != stats || actual.Bytes != bytes.Length)
                    throw new InvalidOperationException("Kernel result changed.");
                if (i >= 0) ticks[i] = elapsed;
            }
            return new { track = "A", mode, cuts, workers, window, warmup, repeat, ticks,
                frequency = Stopwatch.Frequency, input_bytes = bytes.Length,
                input_sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)),
                chunks = stats!.Chunks, unique = stats.Unique, duplicates = stats.Chunks - stats.Unique,
                decisions_sha256 = stats.Hash, compressions = 0 };
        }

        string output = Get("output");
        if (args[0] == "roi")
        {
            End();
            return Roi.Run(input, output, settings, token);
        }
        string? trace = options.ContainsKey("--trace") ? Get("trace") : null;
        End();
        if (trace != null && Path.GetFullPath(trace) == Path.GetFullPath(output))
            throw new ArgumentException("Trace must have a distinct path.");
        using var archive = new StagedFile(output);
        using var sidecar = trace == null ? null : new StagedFile(trace);
        using var process = Process.GetCurrentProcess();
        var cpu = process.TotalProcessorTime;
        int gen0 = GC.CollectionCount(0), gen1 = GC.CollectionCount(1), gen2 = GC.CollectionCount(2);
        long before = GC.GetTotalAllocatedBytes(true);
        long start = Stopwatch.GetTimestamp();
        Result encoded;
        using (var source = File.OpenRead(input))
        using (var sink = archive.Create())
        using (var log = sidecar?.Create())
            encoded = Pipeline.Encode(source, sink, settings, token, log);
        long elapsedTicks = Stopwatch.GetTimestamp() - start;
        long allocated = GC.GetTotalAllocatedBytes(true) - before;
        process.Refresh();
        var cpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds;
        long workingSet = process.WorkingSet64;
        gen0 = GC.CollectionCount(0) - gen0;
        gen1 = GC.CollectionCount(1) - gen1;
        gen2 = GC.CollectionCount(2) - gen2;
        Verify(archive.Path, input, encoded.Stats, token);
        string outputHash = Sha256(archive.Path), inputHash = Sha256(input);
        long outputBytes = new FileInfo(archive.Path).Length;
        token.ThrowIfCancellationRequested();
        sidecar?.Publish();
        archive.Publish();
        return new { track = "B", mode, cuts, workers, window, schedule, zlib = Codec.Version,
            input_sha256 = inputHash, output_sha256 = outputHash, input_bytes = encoded.Stats.Bytes,
            output_bytes = outputBytes, decisions_sha256 = encoded.Stats.Hash,
            chunks = encoded.Stats.Chunks, unique = encoded.Stats.Unique,
            duplicates = encoded.Stats.Chunks - encoded.Stats.Unique, compressions = encoded.Compressions,
            peak_in_flight = encoded.PeakInFlight, peak_raw_bytes = encoded.PeakBytes,
            batches = encoded.Batches, verified = true,
            scheduler = settings.Cil ? "cil-stream" : "cs-control",
            peak_reserved_bytes = encoded.Execution.PeakReservedBytes, byte_limit = Settings.ByteLimit,
            queued = encoded.Execution.Queued, peak_workers = encoded.Execution.PeakWorkers,
            metrics = new { encode_ticks = elapsedTicks, frequency = Stopwatch.Frequency, allocated_bytes = allocated,
                inline_kernels = encoded.Execution.InlineKernels, dispatched_kernels = encoded.Execution.DispatchedKernels,
                wait_ticks = encoded.Execution.WaitTicks,
                hash_ticks = encoded.Execution.ProjectTicks, claim_ticks = encoded.Execution.DecideTicks, prepare_ticks = encoded.Execution.TransformTicks,
                write_ticks = encoded.Execution.CommitTicks, cpu_ms = cpuMs, working_set_after = workingSet,
                gen0, gen1, gen2, skipped_deflate = encoded.Stats.Chunks - encoded.Compressions } };
    }

    internal static string Sha256(string path)
    {
        using var input = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(input));
    }

    private static void Verify(string path, string input, Stats expected, CancellationToken token)
    {
        using var encoded = File.OpenRead(path);
        using var source = File.OpenRead(input);
        using var decoded = new FileStream(path + ".verify", FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.None, 65536, FileOptions.DeleteOnClose);
        if (Codec.Decode(encoded, decoded, token) != expected || source.Length != decoded.Length)
            throw new InvalidDataException("Reconstructed decisions or length differ.");
        decoded.Position = 0;
        byte[] a = new byte[65536], b = new byte[65536];
        int n;
        while ((n = source.Read(a)) > 0)
        {
            token.ThrowIfCancellationRequested();
            decoded.ReadExactly(b.AsSpan(0, n));
            if (!a.AsSpan(0, n).SequenceEqual(b.AsSpan(0, n)))
                throw new InvalidDataException("Lossless verification failed.");
        }
    }
}

// Only expose a complete file. Never truncate a destination or an input.
internal sealed class StagedFile : IDisposable
{
    private readonly string destination;
    private bool pending;
    public string Path { get; }

    public StagedFile(string destination)
    {
        this.destination = destination;
        if (File.Exists(destination) || Directory.Exists(destination))
            throw new IOException("Destination exists.");
        Path = destination + "." + Guid.NewGuid().ToString("N") + ".part";
    }

    public FileStream Create()
    {
        var stream = new FileStream(Path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536);
        pending = true;
        return stream;
    }

    public void Publish()
    {
        File.Move(Path, destination);
        pending = false;
    }

    public void Dispose()
    {
        if (pending) File.Delete(Path);
    }
}
