using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dedup;
using Monad.Runtime;

static void Require(bool ok, string message)
{
    if (!ok) throw new InvalidDataException(message);
}

var dir = args.Single();
string FileAt(string file) => Path.Combine(dir, file);
string plan = File.ReadAllText(FileAt("plan.json")).ReplaceLineEndings("\n").TrimEnd('\n');
string digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(plan)));
using var document = JsonDocument.Parse(plan);
using var inspect = JsonDocument.Parse(File.ReadAllBytes(FileAt("inspect.json")));
using var api = JsonDocument.Parse(File.ReadAllBytes(FileAt("lib/api.json")));
var root = inspect.RootElement;
Require(root.GetProperty("schema").GetString() == "monad.inspect.v1" &&
    root.GetProperty("planSha256").GetString() == digest &&
    JsonElement.DeepEquals(document.RootElement, root.GetProperty("document")), "Plan and inspect disagree.");
static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
Require(api.RootElement.GetProperty("assemblySha256").GetString() == Hash(typeof(Rules).Assembly.Location) &&
    api.RootElement.GetProperty("runtimeSha256").GetString() == Hash(typeof(StreamTrace).Assembly.Location),
    "Loaded DLLs do not match the build.");
const string export = "Encode";
static JsonElement Roles(JsonElement root) => root.GetProperty("exports").EnumerateArray()
    .Single(entry => entry.GetProperty("name").GetString() == export).GetProperty("stream");
var roles = Roles(root);
Require(JsonElement.DeepEquals(roles, Roles(api.RootElement)), "Stream bindings disagree.");
int Slot(string stage) => stage == "input" ? 1 : roles.GetProperty(stage).GetInt32();
StreamTrace Capture(int limit) =>
    StreamTrace.Begin(digest, export, Slot("project"), Slot("decide"), Slot("transform"), Slot("commit"), limit);

// Synthetic inputs. Repeated lengths identify identical blocks in this fixture.
int[] lengths = [4096, 8192, 4096, 2048, 8192, 16384];
byte[][] blocks = lengths.Select(n => Enumerable.Repeat((byte)(n / 1024), n).ToArray()).ToArray();
var options = new StreamOptions(3, 3, 49152, 16384, 256 * 1024, 0) { Rolling = true };
var projection = new BufferOperation(20, 0, 1, SHA1.HashData);
var transform = new BufferOperation(128, 1, 1, (input, output) =>
{
    using var packed = new MemoryStream();
    using (var z = new ZLibStream(packed, CompressionLevel.Fastest, true)) z.Write(input);
    var bytes = packed.GetBuffer().AsSpan(0, (int)packed.Length);
    bytes.CopyTo(output);
    return bytes.Length;
});

StreamReport Run(bool owned, bool fail = false, CancellationTokenSource? stop = null)
{
    var seen = new HashSet<string>();
    int index = 0;
    int Decide(ReadOnlySpan<byte> key) => seen.Add(Convert.ToHexString(key)) ? 0 : 1;
    int Commit(int tag, ReadOnlySpan<byte> payload)
    {
        if (fail && index == 1) throw new IOException("synthetic failure");
        if (index == 1 && stop != null)
        {
            stop.Cancel();
            stop.Token.ThrowIfCancellationRequested();
        }
        byte[] original = blocks[index];
        if (tag == 0)
            Require(payload.SequenceEqual(SHA1.HashData(original)), "Wrong reference.");
        else
        {
            using var z = new ZLibStream(new MemoryStream(payload.ToArray()), CompressionMode.Decompress);
            using var decoded = new MemoryStream();
            z.CopyTo(decoded);
            Require(decoded.ToArray().AsSpan().SequenceEqual(original), "Wrong compressed bytes.");
        }
        return ++index;
    }
    var token = stop?.Token ?? default;
    var report = owned
        ? Rules.EncodeOwned(blocks.Select(b => StreamInput.Copy(b)), options, projection, Decide, transform, Commit, token)
        : Rules.EncodeStream(blocks, options, projection, Decide, transform, Commit, token);
    Require(report is { Count: 6, Transformed: 4, LastReceipt: 6 }, "Wrong output count.");
    return report;
}

foreach (int bad in new[] { 0, 65537 })
{
    try { using var invalid = Capture(bad); throw new InvalidDataException("Invalid limit accepted."); }
    catch (ArgumentOutOfRangeException) { }
}
Run(true); // Trace disabled.
StreamTraceSnapshot complete, partial;
using (var trace = Capture(128))
{
    Run(true);
    complete = trace.Snapshot();
}
using (var outer = Capture(58))
{
    using (var trace = Capture(7))
    {
        Run(false);
        partial = trace.Snapshot();
    }
    Require(outer.Snapshot().Events.Length == 0, "Nested trace escaped its scope.");
    Run(false);
    var exact = outer.Snapshot();
    Require(!exact.Truncated && exact.Events.Length == 58, "Exact limit marked as truncated.");
    exact.Events[0] = exact.Events[^1];
    Require(outer.Snapshot().Events[0].Sequence == 1, "Snapshot mutation reached recorder.");
}
Require(!complete.Truncated && complete.Events.Length == 58, "Missing transitions.");
Require(partial.Truncated && partial.Events.Length == 7, "Trace did not enforce its limit.");
foreach (var (e, i) in complete.Events.Select((e, i) => (e, i)))
{
    Require(e.Sequence == i + 1 && e.Ordinal >= 0 && e.Ordinal < blocks.Length && e.Slot == Slot(e.Stage) &&
        e.Thread > 0 && e.Nanoseconds >= (i == 0 ? 0 : complete.Events[i - 1].Nanoseconds), "Invalid event.");
}
for (int i = 0; i < blocks.Length; i++)
{
    var row = complete.Events.Where(e => e.Ordinal == i).ToArray();
    string transformPhases = i is 2 or 4 ? "transform.skip" : "transform.start transform.ok";
    Require(string.Join(' ', row.Select(e => e.Stage + "." + e.Phase)) ==
        $"input.admit project.start project.ok decide.start decide.ok {transformPhases} commit.start commit.ok input.release",
        "Wrong item lifetime.");
    Require(row[1].Bytes == blocks[i].Length && row[2].Bytes == 20 && row[3].Bytes == 20 &&
        row[^3].Bytes == (i is 2 or 4 ? 20 : row[6].Bytes), "Wrong callback sizes.");
    Require(row[0].ReservedBytes == row[^1].ReservedBytes && row[0].ReservedBytes >= blocks[i].Length &&
        row[0].Bytes == blocks[i].Length && row[^1].Bytes == blocks[i].Length, "Invalid reservation.");
}
// The two ordered resources are independent. Each must still preserve ordinal order.
foreach (string stage in new[] { "decide", "commit" })
    Require(complete.Events.Where(e => e.Stage == stage && e.Phase == "start").Select(e => e.Ordinal)
        .SequenceEqual(Enumerable.Range(0, blocks.Length).Select(i => (long)i)), "Out-of-order provider.");

StreamTraceSnapshot CheckStop(bool cancel)
{
    using var trace = Capture(128);
    using var stop = new CancellationTokenSource();
    try
    {
        Run(true, fail: !cancel, stop: cancel ? stop : null);
        throw new InvalidDataException("Expected interrupted execution.");
    }
    catch (IOException error) when (!cancel && error.Message == "synthetic failure") { }
    catch (OperationCanceledException error) when (cancel && error.CancellationToken == stop.Token) { }
    var snapshot = trace.Snapshot();
    var ends = snapshot.Events.Where(e => e.Phase is "failed" or "canceled").ToArray();
    Require(!snapshot.Truncated && ends is [{ Stage: "commit", Ordinal: 1 }] &&
        ends[0].Phase == (cancel ? "canceled" : "failed"), "Missing stop transition.");
    Require(snapshot.Events.All(e => e.Stage != "commit" || e.Ordinal <= 1), "Commit after stop.");
    foreach (var item in snapshot.Events.GroupBy(e => e.Ordinal))
        Require(item.First().Phase == "admit" && item.Last().Phase == "release" &&
            item.Count(e => e.Phase == "release") == 1, "Incomplete drain.");
    return snapshot;
}
var failed = CheckStop(false);
var canceled = CheckStop(true);
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
File.WriteAllText(FileAt("trace.json"), JsonSerializer.Serialize(complete, json));
File.WriteAllText(FileAt("truncated.json"), JsonSerializer.Serialize(partial, json));
File.WriteAllText(FileAt("failed.json"), JsonSerializer.Serialize(failed, json));
File.WriteAllText(FileAt("canceled.json"), JsonSerializer.Serialize(canceled, json));
Console.WriteLine(JsonSerializer.Serialize(new { ok = true, planSha256 = digest, events = complete.Events.Length,
    skips = complete.Events.Count(e => e.Phase == "skip"), truncatedAt = partial.Events.Length }));
