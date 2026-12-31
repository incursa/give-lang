using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Dedup;

if (args.Length != 6) throw new ArgumentException("Expected input, cuts, schedule, workers, repeats and directory.");
var (input, cuts, schedule) = (args[0], args[1], args[2]);
int workers = int.Parse(args[3]), repeats = int.Parse(args[4]);
if (repeats is < 1 or > 50 || cuts is not ("serial" or "pthreads")) throw new ArgumentException("Invalid parameters.");
var settings = new Settings(true, cuts == "pthreads", workers, 64, schedule);
settings.Validate();
byte[] raw = File.ReadAllBytes(input);
using var control = new MemoryStream();
using var trace = new MemoryStream();
var expected = Pipeline.Encode(new MemoryStream(raw), control,
    new Settings(false, settings.TwoLevel, 1, 64), default, trace).Stats;
byte[] archive = control.ToArray();
using var restored = new MemoryStream();
if (Codec.Decode(new MemoryStream(archive), restored, default) != expected ||
    !raw.AsSpan().SequenceEqual(restored.ToArray())) throw new InvalidDataException("Control round trip failed.");
var lengths = new int[expected.Chunks];
for (int i = 0; i < lengths.Length; i++)
    lengths[i] = checked((int)BinaryPrimitives.ReadUInt64LittleEndian(trace.GetBuffer().AsSpan(29 * i)));

object Sample(bool measured)
{
    using var source = new MemoryStream(raw, writable: false);
    string path = Path.Combine(args[5], Path.GetRandomFileName());
    object summary;
    if (measured)
    {
        var profile = new Profile(lengths, checked((int)expected.Unique), settings);
        var report = profile.Run(source, path);
        summary = profile.Summary(report);
    }
    else
    {
        var index = new Pipeline.Index(65536);
        var options = settings.Options();
        var start = Stamp.Now();
        using (var sink = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536))
            Pipeline.Execute(source, sink, settings, options, index, default);
        var end = Stamp.Now();
        summary = new { wall_ms = (end.Wall - start.Wall) * 1000.0 / Stopwatch.Frequency,
            cpu_ms = (end.Cpu - start.Cpu) / 1e6 };
    }
    if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(archive)) throw new InvalidDataException("Archive mismatch.");
    File.Delete(path);
    return summary;
}

Sample(false);
Sample(true);
var samples = new List<object>();
for (int i = 0; i < repeats; i++)
{
    var first = Sample(i % 2 == 0);
    var second = Sample(i % 2 != 0);
    samples.Add(new { measured = i % 2 == 0 ? first : second, plain = i % 2 == 0 ? second : first });
}
Console.WriteLine(JsonSerializer.Serialize(new
{
    runtime = Environment.Version.ToString(), zlib = Codec.Version, window = settings.Window,
    cuts, schedule, workers, chunks = expected.Chunks, unique = expected.Unique, decisions_sha256 = expected.Hash,
    input_sha256 = Convert.ToHexStringLower(SHA256.HashData(raw)),
    output_sha256 = Convert.ToHexStringLower(SHA256.HashData(archive)), verified = true, samples
}));
