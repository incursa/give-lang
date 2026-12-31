using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
#if !COMPILED
using Monad.Computation;
using Monad.MapExecution;
#endif

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var samples = File.ReadAllLines(args[0]).Select(line => line.Split(',').Select(long.Parse).ToArray()).ToArray();
if (samples.Length != 2048 || samples.Any(row => row.Length != 6)) throw new InvalidDataException("Expected 2,048 labeled rows.");
int rounds = int.Parse(args[1]);
int trials = int.Parse(args[2]);

#if COMPILED
var input = samples.Select(row => row[..4]).ToArray();
static int Query(long[] row, out long value) => Give.Generated.Numeric.Run(row, out value);
#else
var input = samples.Select(row => new PublishedRecord("Query", new Dictionary<string, object>(StringComparer.Ordinal)
{
    ["start"] = row[0], ["end"] = row[1], ["otherStart"] = row[2], ["otherEnd"] = row[3]
})).ToArray();
var plan = ScalarPlan.Read(File.ReadAllBytes(args[3]));
bool checkedMode = args[4] switch { "checked" => true, "proof" => false, _ => throw new ArgumentException("mode") };
int Query(PublishedRecord row, out long value)
{
    try
    {
        value = (long)(checkedMode ? ScalarRunner.RunChecked(plan, row) : ScalarRunner.Run(plan, row));
        return 0;
    }
    catch (ContractException) { value = 0; return 4; }
}
#endif

for (int i = 0; i < samples.Length; i++)
    if (Query(input[i], out long answer) != samples[i][4] || answer != samples[i][5])
        throw new InvalidDataException($"Mismatch at row {i}.");
Console.WriteLine($"{Environment.Version},{RuntimeFeature.IsDynamicCodeSupported},{Environment.ProcessorCount}");
for (int trial = -3; trial < trials; trial++)
{
    long total = 0;
    int statuses = 0;
    long before = GC.GetAllocatedBytesForCurrentThread();
    long start = Stopwatch.GetTimestamp();
    for (int pass = 0; pass < rounds; pass++)
    foreach (var row in input)
    {
        statuses += Query(row, out long ticks);
        total = unchecked(total + ticks);
    }
    long elapsed = Stopwatch.GetTimestamp() - start;
    long allocation = GC.GetAllocatedBytesForCurrentThread() - before;
    Console.WriteLine($"{trial},{elapsed},{Stopwatch.Frequency},{allocation},{statuses},{unchecked((ulong)total)}");
}
