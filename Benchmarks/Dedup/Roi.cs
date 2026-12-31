using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using Monad.Runtime;

namespace Dedup;

/// <summary>
/// PARSEC -p encoder region. Preload and allocate the private index before
/// timing. Include output creation, header, actual stream execution (including
/// worker setup and drain), flush and close. Leave archive verification to
/// the invoking harness. A fresh CLI process includes first-use/JIT costs.
/// </summary>
internal static class Roi
{
    // POSIX LP64 struct timespec and clock IDs from each platform's time.h.
    [StructLayout(LayoutKind.Sequential)]
    private struct Timespec
    {
        public long Seconds;
        public long Nanoseconds;
    }

    [DllImport("libc", EntryPoint = "clock_gettime", SetLastError = true)]
    private static extern int ClockGetTime(int id, out Timespec time);

    private static long ReadNs(int clock)
    {
        if (ClockGetTime(clock, out var time) != 0)
            throw new IOException($"clock_gettime failed with errno {Marshal.GetLastPInvokeError()}.");
        return checked(time.Seconds * 1_000_000_000L + time.Nanoseconds);
    }

    public static RoiReport Run(string input, string output, Settings settings, CancellationToken token)
    {
        if (!Environment.Is64BitProcess || !(OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()))
            throw new PlatformNotSupportedException("ROI clocks require LP64 macOS or Linux.");

        // CLOCK_MONOTONIC and CLOCK_PROCESS_CPUTIME_ID, in native hook order.
        var (wall, cpu) = OperatingSystem.IsMacOS() ? (6, 12) : (1, 2);
        using var archive = new StagedFile(output);
        var raw = File.ReadAllBytes(input);
        using var source = new MemoryStream(raw, 0, raw.Length, writable: false, publiclyVisible: true);
        var index = new Pipeline.Index(65536);
        var options = settings.Options(); // No decision trace, receipt observer or verification hash.
        token.ThrowIfCancellationRequested();

        long startWall = ReadNs(wall);
        long startCpu = ReadNs(cpu);
        StreamReport report;
        using (var sink = archive.Create())
            report = Pipeline.Execute(source, sink, settings, options, index, token);
        long cpuNs = ReadNs(cpu) - startCpu;
        long wallNs = ReadNs(wall) - startWall;

        if (wallNs <= 0 || cpuNs < 0)
            throw new InvalidOperationException("Invalid ROI clock interval.");
        if (source.Position != source.Length || report.Transformed != index.Count)
            throw new InvalidOperationException("Incomplete encoding.");
        long bytes = new FileInfo(archive.Path).Length;
        token.ThrowIfCancellationRequested();
        archive.Publish();
        return new RoiReport(
            Track: "roi", WallNs: wallNs, CpuNs: cpuNs,
            Mode: settings.Cil ? "cil" : "cs", Cuts: settings.TwoLevel ? "pthreads" : "serial",
            Schedule: settings.Schedule, Workers: settings.Workers, Window: settings.Window,
            InputBytes: source.Length, OutputBytes: bytes, Chunks: report.Count,
            Unique: index.Count, Duplicates: report.Count - index.Count, Compressions: report.Transformed,
            PeakWorkers: report.PeakWorkers, PeakInFlight: report.PeakItems,
            PeakReservedBytes: report.PeakReservedBytes, Queued: report.Queued,
            InlineKernels: report.InlineKernels, DispatchedKernels: report.DispatchedKernels);
    }
}

// Keep identical wire names and avoid reflection in the ROI-only Native AOT build.
internal sealed record RoiReport(string Track, long WallNs, long CpuNs, string Mode, string Cuts,
    string Schedule, int Workers, int Window, long InputBytes, long OutputBytes, long Chunks,
    int Unique, long Duplicates, long Compressions, int PeakWorkers, int PeakInFlight,
    long PeakReservedBytes, long Queued, long InlineKernels, long DispatchedKernels);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    GenerationMode = JsonSourceGenerationMode.Serialization)]
[JsonSerializable(typeof(RoiReport))]
internal partial class RoiJson : JsonSerializerContext;
