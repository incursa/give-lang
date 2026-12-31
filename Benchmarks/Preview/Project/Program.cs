using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

if (args is not ([_, "--cold"] or [_, "--check"] or [_, "--measure"]))
    throw new ArgumentException("Expected generated source directory and --cold, --check or --measure.");
static void Require(bool test, string message)
{
    if (!test) throw new InvalidDataException(message);
}

var start = Stopwatch.GetTimestamp();
var sources = Directory.GetFiles(args[0], "*.gv").Order(StringComparer.Ordinal)
    .Select(path => new SourceText(File.ReadAllText(path, new UTF8Encoding(false, true)), Path.GetFileName(path)))
    .ToImmutableArray();
var loaded = Stopwatch.GetTimestamp();
var original = new GivePackage(sources);
var verified = Stopwatch.GetTimestamp();
var wire = original.Model.Write();
var written = Stopwatch.GetTimestamp();
var digest = Convert.ToHexStringLower(SHA256.HashData(wire));
var entries = original.Model.Exports;
int lines = sources.Sum(s => s.Text.Count(c => c == '\n'));
int slots = original.Model.Definitions.Sum(d => d.Plan.Steps.Length);
int maximum = original.Model.Definitions.Max(d => d.Plan.Steps.Length);
Require(sources.Length == 50 && lines == 100000 && entries.Length == 100 &&
    original.Model.Definitions.Length == 800 && maximum <= 256 && slots > 70000, "Wrong project shape.");
var cold = new
{
    runtime = Environment.Version.ToString(), files = sources.Length, lines, entries = entries.Length,
    definitions = original.Model.Definitions.Length, slots, maximum, bytes = wire.Length, digest,
    readMs = Stopwatch.GetElapsedTime(start, loaded).TotalMilliseconds,
    throughModelMs = Stopwatch.GetElapsedTime(start, verified).TotalMilliseconds,
    serializeMs = Stopwatch.GetElapsedTime(verified, written).TotalMilliseconds,
    allocated = GC.GetTotalAllocatedBytes(precise: true)
};
if (args[1] == "--cold")
{
    Console.WriteLine(JsonSerializer.Serialize(cold));
    return;
}

const string originalFee = "return sheets * 3;";
const string changedFee = "return sheets * 4;";
int index = sources.Select((s, i) => (s, i)).Single(pair => pair.s.Path == "Tariff00.gv").i;
var tariff = sources[index];
ImmutableArray<SourceText> Change(string expression) =>
    sources.SetItem(index, new(tariff.Text.Replace(originalFee, expression, StringComparison.Ordinal), tariff.Path));
var changed = Change(changedFee);
Require(changed[index].Text != tariff.Text, "Edit missed the private helper.");
var clients = entries.Where(name => name.StartsWith("Shops.Zone00.", StringComparison.Ordinal)).ToHashSet();
Require(clients.Count == 4, "Unrecognized clients.");

static void VerifyResults(EntryPackage model, int unitPrice)
{
    var linked = model.Link(model.Exports, []);
    var runtimes = linked.ToDictionary(pair => pair.Key, pair => new EntryRunner(pair.Value,
        (_, _) => throw new Exception("No providers are permitted.")));
    // Do not use Give's pricing steps as the result oracle. Sum the rates
    // for reached thresholds only, independently of the generated band split.
    int Quote(string name, int count)
    {
        string[] parts = name.Split('.');
        int zone = int.Parse(parts[1].AsSpan(4));
        int freight = parts[2] switch
        {
            "Pickup" => 0, "Local" => 1, "Mail" => 2, "Express" => 3, _ => throw new Exception()
        };
        int fees = 0;
        for (int i = 1; i <= Math.Min(480, count / 20); i++) fees += 1 + (2 * (zone + i)) % 5;
        return count * (zone == 0 ? unitPrice : 3) + fees + freight * (count < 500 ? 150 : 200);
    }

    Parallel.For(0, 400, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
    {
        string name = model.Exports[i % 100];
        int count = i switch
        {
            0 => 1, 1 => 19, 2 => 20, 3 => 499, 4 => 500, 5 => 10000, _ => 1 + (i * 937) % 10000
        };
        int expected = Quote(name, count);
        var runner = runtimes[name];
        Require(runner.Run([count]) is int proof && proof == expected &&
            runner.RunChecked([count]) is int reference && reference == expected, $"Wrong tariff at {name}({count}).");
    });
    // Reuse one runner across concurrent successes and rejected requests.
    var shared = runtimes["Shops.Zone00.Mail"];
    Parallel.For(0, 128, new ParallelOptions { MaxDegreeOfParallelism = 8 }, index =>
    {
        if (index % 2 == 0)
        {
            try { shared.Run([index == 0 ? 0 : 10001]); }
            catch (ContractException) { return; }
            throw new InvalidDataException("Out-of-domain request succeeded.");
        }
        Require(shared.Run([index]) is int actual && actual == Quote("Shops.Zone00.Mail", index),
            "Fault escaped its invocation.");
    });
}

var restored = EntryPackage.Read(wire);
Require(restored.Write().AsSpan().SequenceEqual(wire), "Unstable package.");
VerifyResults(restored, 3);
var updated = new GivePackage(changed, original);
VerifyResults(updated.Model, 4);
var sharedBodies = original.Model.Definitions.Zip(updated.Model.Definitions)
    .Count(pair => pair.First.Name == pair.Second.Name && ReferenceEquals(pair.First.Plan, pair.Second.Plan));
Require(sharedBodies == 799, "Only the private helper should receive a new plan.");
Require(updated.Model.Write().AsSpan().SequenceEqual(new GivePackage(changed).Model.Write()),
    "Edited package differs from clean build.");
try
{
    _ = new GivePackage(Change("return missing(sheets);"), updated);
    throw new Exception("Invalid edit published a package.");
}
catch (InvalidDataException error) when (error.Message.Contains("missing", StringComparison.Ordinal)) { }

var prior = original;
int trials = args[1] == "--measure" ? 100 : 2;
var samples = new List<object>();
for (int i = -4; i < trials; i++)
{
    var input = i % 2 == 0 ? changed : sources;
    long before = GC.GetAllocatedBytesForCurrentThread();
    long editStart = Stopwatch.GetTimestamp();
    var snapshot = new GivePackage(input, prior);
    double ms = Stopwatch.GetElapsedTime(editStart).TotalMilliseconds;
    long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
    Require(snapshot.Rebound is ["Tariffs.Zone00"], "A client was rebound after a body edit.");
    int refreshed = 0;
    foreach (string name in entries)
    {
        bool different = !ReferenceEquals(snapshot.Model.Analyze(name), prior.Model.Analyze(name));
        Require(different == clients.Contains(name), $"Incorrect invalidation at {name}.");
        if (different) refreshed++;
    }
    if (i >= 0) samples.Add(new { ms, allocated, refreshed, unrelatedRebinds = 0 });
    prior = snapshot;
}
Require(prior.Model.Write().AsSpan().SequenceEqual(wire), "Restored source changed the artifact.");
Console.WriteLine(JsonSerializer.Serialize(new
{
    cold, trials, sharedBodies, refreshed = clients.Count, unrelatedRebinds = 0,
    checkedAndGuidedPairs = 800, sharedRunnerCalls = 256, failures = 128, samples
}));
