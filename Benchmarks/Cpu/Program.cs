using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Monad.Runtime;

try
{
    var work = Workload.Parse(args);
    using var process = Process.GetCurrentProcess();
    using var policy = CpuExecution.Limit(work.Workers);

    // Let the first demand calibrate inline, then exercise the selected path and counters.
    uint checksum = work.Run(Workload.Mix);
    work.Check(checksum);
    for (int i = 0; i < 3; i++) Measurements.Take(work, checksum, process);

    var samples = Measurements.Collect(work, checksum, process);
    double medianWallMs = Measurements.Median(samples.Select(x => x.WallMs));
    object? trace = null;
    if (work.Trace)
    {
        // Warm recording separately. Keep buffer creation and snapshot copying out of the samples.
        using (CpuExecution.Trace()) Measurements.Take(work, checksum, process);
        using var recording = CpuExecution.Trace();
        var traced = Measurements.Collect(work, checksum, process);
        double traceWall = Measurements.Median(traced.Select(x => x.WallMs));
        trace = new
        {
            samples = traced,
            events = recording.Snapshot(),
            medianWallMs = traceWall,
            medianCpuMs = Measurements.Median(traced.Select(x => x.CpuMs)),
            wallDeltaMs = traceWall - medianWallMs
        };
    }
    var report = new
    {
        schema = "monadsharp.cpu-a.v1",
        work.Variant, work.Rounds, work.Repeat, work.Workers,
        left = Workload.Left,
        right = Workload.Right,
        checksum,
        medianWallMs,
        medianCpuMs = Measurements.Median(samples.Select(x => x.CpuMs)),
        samples,
        probe = Probe.Observe(work, checksum),
        trace,
        runtime = RuntimeInformation.FrameworkDescription,
        architecture = RuntimeInformation.ProcessArchitecture.ToString(),
        processors = Environment.ProcessorCount
    };
    Console.WriteLine(JsonSerializer.Serialize(report, JsonSerializerOptions.Web));
    return 0;
}
catch (ArgumentException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}
