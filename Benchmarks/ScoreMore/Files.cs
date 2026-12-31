using System.Text.Json;
using Fclones;
using Monad.Runtime;

if (args is not [var engine, var path, var limit] || !int.TryParse(limit, out int threshold)
    || threshold is not (65536 or 67108864)) return 2;
Deployment.Check(engine);
using var budget = CpuExecution.Limit(1);
var files = Catalog.Scan(Path.GetFullPath(path));
var partitions = files.GroupBy(f => f.Length)
    .OrderByDescending(g => g.Count()).ThenByDescending(g => g.Key).ToArray();
var buckets = Bucket.Discover(partitions, threshold, 1, groups: true, cil: true);
var matches = buckets.SelectMany(bucket => bucket.Matches)
    .Select(g => g.SelectMany(f => f.Names).Order(StringComparer.Ordinal).ToArray())
    .OrderBy(g => g[0], StringComparer.Ordinal).ToArray();
using var output = new Utf8JsonWriter(Console.OpenStandardOutput());
output.WriteStartObject();
output.WriteNumber("selected_files", files.Count);
output.WriteNumber("prefix_hashes", buckets.Sum(b => b.PrefixFiles));
output.WriteNumber("suffix_hashes", buckets.Sum(b => b.SuffixFiles));
output.WriteNumber("full_hashes", buckets.Sum(b => b.FullFiles));
output.WriteNumber("full_hash_bytes", buckets.Sum(b => b.FullBytes));
output.WriteNumber("logical_hash_bytes", buckets.Sum(b => b.PrefixBytes + b.SuffixBytes + b.FullBytes));
output.WriteStartArray("groups");
foreach (var group in matches)
{
    output.WriteStartArray();
    foreach (string name in group) output.WriteStringValue(name);
    output.WriteEndArray();
}
output.WriteEndArray();
output.WriteEndObject();
return 0;
