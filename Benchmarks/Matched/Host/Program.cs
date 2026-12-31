using System.Diagnostics;
using System.Runtime.CompilerServices;
#if !COMPILED
using Monad.Computation;
using Monad.MapExecution;
#endif

int passes = int.Parse(args[1]), trials = int.Parse(args[2]);
var labels = File.ReadAllLines(args[0]).Select(line => line.Split(',').Select(long.Parse).ToArray()).ToArray();
if (labels.Length != (passes == 0 ? 1 : 2048) || labels.Any(r => r.Length != 6))
    throw new InvalidDataException("Invalid fixture dimensions");
#if COMPILED
var rows = labels.Select(row => row[..4]).ToArray();
static int Run(long[] row, out long result) => Give.Generated.Numeric.Run(row, out result);
#else
var plan = ScalarPlan.Read(File.ReadAllBytes(args[3]));
bool check = args[4] switch { "checked" => true, "proof" => false, _ => throw new ArgumentException() };
var rows = labels.Select(row => new PublishedRecord("Query", plan.InputLayout!.Fields.ToDictionary(
    field => field.Name, field => (object)row[field.Offset]))).ToArray();
int Run(PublishedRecord row, out long result)
{
    try
    {
        result = (long)(check ? ScalarRunner.RunChecked(plan, row) : ScalarRunner.Run(plan, row));
        return 0;
    }
    catch (Exception e) when (ScalarRunner.Classify(e) is { } kind)
    {
        result = 0;
        return kind switch {
            ScalarFailure.Overflow => 1, ScalarFailure.DivisionByZero => 2,
            ScalarFailure.Bounds => 3, ScalarFailure.Contract => 4, _ => 5
        };
    }
}
#endif
for (int i = 0; i < rows.Length; i++)
{
    int status = Run(rows[i], out long result);
    if (status != labels[i][4] || result != labels[i][5])
        throw new InvalidDataException($"Mismatch {i}: {status},{result} vs {labels[i][4]},{labels[i][5]}");
    if (passes == 0) Console.WriteLine($"{status},{result}");
}
if (passes == 0) return;
Console.WriteLine($"{Environment.Version},{RuntimeFeature.IsDynamicCodeSupported},{Environment.ProcessorCount}");
#if !COMPILED
Console.WriteLine($"checks,{plan.Proof.Checks.Length},{plan.Proof.Checks.Count(f => f.Proven)}");
#endif
if (trials == 0) return;
for (int trial = -3; trial < trials; trial++)
{
    long sum = 0;
    int statuses = 0, failures = 0;
    long allocated = GC.GetAllocatedBytesForCurrentThread();
    long start = Stopwatch.GetTimestamp();
    for (int pass = 0; pass < passes; pass++)
    foreach (var row in rows)
    {
        int status = Run(row, out long value);
        statuses += status;
        failures += status == 0 ? 0 : 1;
        sum = unchecked(sum + value);
    }
    long duration = Stopwatch.GetTimestamp() - start;
    long bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
    Console.WriteLine($"{trial},{duration},{Stopwatch.Frequency},{bytes},{statuses},{failures},{unchecked((ulong)sum)}");
}
