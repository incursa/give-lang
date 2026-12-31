using Monad.Runtime;
using StreamPilot;

if (args is ["--test"])
{
    Checks.Run();
    return 0;
}
if (args.Length != 0)
{
    Console.Error.WriteLine("Run with no arguments for the demo, or --test for checks.");
    return 1;
}

// Two packets per window put the first escalation across a window boundary.
var options = new StreamOptions(2, 2, 1024, 64, 4096, 1);
var report = LatencyHost.Run(Samples.Demo(), options, Samples.Display);
Console.WriteLine($"packets={report.Count} details={report.Transformed} summaries={report.Count - report.Transformed} windows={report.Windows}");
return 0;
