using System.Text.Json;

namespace StreamChecks;

internal static partial class Program
{
    public static async Task Main()
    {
        Bounds();
        Admission();
        ReuseAfterCommit();
        foreach (bool projection in new[] { false, true })
        foreach (bool negative in new[] { false, true })
            Length(projection, negative);
        foreach (Stage at in Enum.GetValues<Stage>())
        foreach (bool fault in new[] { false, true })
            Stop(at, fault);
        foreach (bool cancel in new[] { false, true })
        {
            DecisionBoundary(rolling: false, decisionsOnly: false, cancel);
            DecisionBoundary(rolling: true, decisionsOnly: false, cancel);
            DecisionBoundary(rolling: false, decisionsOnly: true, cancel);
        }

        var windows = new List<object>();
        foreach (bool invert in new[] { false, true })
        foreach (var (workers, budget, grain) in new[] { (1, 2, 0), (2, 1, 0), (2, 2, 100), (2, 2, 0) })
        {
            var r = Ordered(invert, workers, budget, grain);
            windows.Add(new { invert, workers, budget, grain, r.Count, r.Transformed, r.Windows,
                r.PeakItems, r.PeakRawBytes, r.PeakReservedBytes, r.Queued, r.PeakWorkers });
        }

        var gates = new List<object>();
        foreach (bool project in new[] { true, false })
        foreach (bool holdHelper in new[] { false, true })
        foreach (var exit in new[] { Exit.Fault, Exit.Cancel, Exit.Success })
        {
            var result = await Drain(project, exit, holdHelper);
            gates.Add(new { phase = project ? "project" : "transform", holdHelper, exit = exit.ToString(),
                drained = 2, result?.PeakWorkers, result?.Queued });
        }
        Console.WriteLine(JsonSerializer.Serialize(new { ok = true, stops = 12, invalidLengths = 4, windows, gates },
            new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }
}
