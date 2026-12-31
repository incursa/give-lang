using System.Diagnostics;
using System.Text.Json;
using Fclones;
using Monad.Runtime;

if (args.Length is < 1 or > 6 || string.IsNullOrEmpty(args[0])
    || args.ElementAtOrDefault(1) is not (null or "1" or "2")
    || args.ElementAtOrDefault(2) is not (null or "ssd" or "other")
    || args.ElementAtOrDefault(3) is not (null or "groups" or "files")
    || args.ElementAtOrDefault(4) is not (null or "cil" or "host")
    || (args.Length == 6 && (!int.TryParse(args[5], out int n) || n is < 1 or > 1000)))
{
    Console.Error.WriteLine("Usage: Fclones DIR [1|2] [ssd|other] [groups|files] [cil|host] [kernelSamples]");
    return 2;
}

string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[0]));
int workers = args.ElementAtOrDefault(1) == "2" ? 2 : 1;
int threshold = args.ElementAtOrDefault(2) == "other" ? 64 * 1024 * 1024 : 65536;
bool groups = args.ElementAtOrDefault(3) != "files";
bool cil = args.ElementAtOrDefault(4) != "host";
int samples = args.Length == 6 ? int.Parse(args[5]) : 0;
var elapsed = new List<double>();
byte[]? report = null;

try
{
    using var budget = CpuExecution.Limit(workers);
    for (int i = 0; i <= samples; i++)
    {
        var start = Stopwatch.GetTimestamp();
        var files = Catalog.Scan(root);
        var partitions = files.GroupBy(f => f.Length)
            // Every candidate incurs an open. Start the largest populations
            // first so the many short files do not become a serial tail.
            .OrderByDescending(g => g.Count()).ThenByDescending(g => g.Key).ToArray();
        var scanned = Stopwatch.GetTimestamp();
        var buckets = Bucket.Discover(partitions, threshold, workers, groups, cil);
        var hashed = Stopwatch.GetTimestamp();
        string[][] matches = buckets.SelectMany(bucket => bucket.Matches)
            .Select(g => g.SelectMany(f => f.Names).Order(StringComparer.Ordinal).ToArray())
            .OrderBy(g => g[0], StringComparer.Ordinal).ToArray();
        var end = Stopwatch.GetTimestamp();
        if (i > 0) elapsed.Add(Stopwatch.GetElapsedTime(start, end).TotalMilliseconds);

        var json = JsonSerializer.SerializeToUtf8Bytes(matches);
        if (report != null && !json.AsSpan().SequenceEqual(report))
            throw new InvalidDataException("Report changed across samples.");
        report = json;
        if (i != samples) continue;
        int stages = buckets.Sum(b => (b.PrefixFiles > 0 ? 1 : 0) + (b.SuffixFiles > 0 ? 1 : 0)
            + (b.FullFiles > 0 ? 1 : 0));
        Console.Error.WriteLine(JsonSerializer.Serialize(new
        {
            workers, threshold, schedule = groups ? "groups" : "files", engine = cil ? "cil" : "host",
            paths = files.Sum(f => f.Names.Count), physical = files.Count, buckets = buckets.Length,
            mapCalls = groups ? 1 : buckets.Sum(b => b.FileMaps),
            mapItems = groups ? buckets.Length : buckets.Sum(b => b.MappedFiles),
            bucketPlanCalls = cil && groups ? 1 : 0,
            digestPlanCalls = cil ? buckets.Sum(b => b.FileMaps) : 0,
            keepPlanCalls = buckets.Sum(b => b.KeepMaps),
            planItems = cil ? (groups ? buckets.Length : 0) + buckets.Sum(b => b.MappedFiles + b.KeepCalls) : 0,
            prefixFiles = buckets.Sum(b => b.PrefixFiles), suffixFiles = buckets.Sum(b => b.SuffixFiles),
            fullFiles = buckets.Sum(b => b.FullFiles), prefixBytes = buckets.Sum(b => b.PrefixBytes),
            suffixBytes = buckets.Sum(b => b.SuffixBytes), fullBytes = buckets.Sum(b => b.FullBytes),
            stages, skippedStages = 3 * buckets.Length - stages,
            cilInvocations = cil ? buckets.Length : 0, cilKeepCalls = cil ? buckets.Sum(b => b.KeepCalls) : 0,
            groups = matches.Length, reportedPaths = matches.Sum(g => g.Length),
            discoveryMs = Stopwatch.GetElapsedTime(start, end).TotalMilliseconds,
            scanMs = Stopwatch.GetElapsedTime(start, scanned).TotalMilliseconds,
            hashAndGroupMs = Stopwatch.GetElapsedTime(scanned, hashed).TotalMilliseconds,
            sortMs = Stopwatch.GetElapsedTime(hashed, end).TotalMilliseconds,
            kernelMs = elapsed
        }));
    }
    Console.OpenStandardOutput().Write(report);
    return 0;
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or AggregateException)
{
    Console.Error.WriteLine(ex.GetBaseException().Message);
    return 1;
}
