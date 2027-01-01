// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Serialization;
using TranslationChecks;

var options = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
var results = new List<(string Name, byte[] Before, byte[] After, Report Report)>();

void Add(string name, byte[] a, byte[] b, Report r)
{
    results.Add((name, a, b, r));
    Console.WriteLine($"{name} {r.Verdict} ({r.Reason}), {a.Length} -> {b.Length} bytes, " +
        $"{r.DifferentialPairs} checked pairs, {r.InconclusivePairs} skipped");
    if (r.Witness is { } w)
    {
        string extra = w.SecondInput is int second ? $", {second}" : "";
        string argument = w.BytesHex is string hex ? "0x" + hex :
            w.TextInput is string text ? JsonSerializer.Serialize(text) : $"{w.Input}{extra}";
        Console.WriteLine($"  {w.Entry}({argument}), visit limit {w.VisitLimit}, " +
            $"{w.Before.Outcome} / {w.After.Outcome}, events {w.Before.Trace.Length} / {w.After.Trace.Length}");
    }
}

static byte[] Read(string path)
{
    using var file = File.OpenRead(path);
    if (file.Length > Validation.WireLimit) throw new InvalidDataException("artifact exceeds 1 MiB");
    var data = new byte[file.Length];
    file.ReadExactly(data);
    if (file.ReadByte() >= 0) throw new InvalidDataException("artifact changed while reading");
    return data;
}

try
{
    string? output = null;
    if (args is [.., "--out", var target])
    {
        output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
        if (Path.Exists(output)) throw new IOException("Output path already exists.");
        if (!Directory.Exists(Path.GetDirectoryName(output))) throw new IOException("Missing output parent.");
        args = args[..^2];
    }
    int status = 0;
    if (args.Length == 0) Cases.Run(Add);
    else if (args is ["--pair", var original, var optimized])
    {
        var before = Read(original);
        var after = Read(optimized);
        var report = Validation.Check(before, after);
        Add("pair", before, after, report);
        status = report.Verdict switch { Verdict.Proved => 0, Verdict.Counterexample => 2, _ => 3 };
        if (output == null) Console.WriteLine(JsonSerializer.Serialize(report, options));
    }
    else throw new ArgumentException("Expected [--pair BEFORE AFTER] [--out NEW_DIRECTORY]");

    if (output != null)
    {
        // Publish the complete set at once, without replacing an existing destination.
        string staging = output + ".tmp-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(staging);
        try
        {
            foreach (var item in results)
            {
                var dir = Directory.CreateDirectory(Path.Combine(staging, item.Name)).FullName;
                File.WriteAllBytes(Path.Combine(dir, "before.json"), item.Before);
                File.WriteAllBytes(Path.Combine(dir, "after.json"), item.After);
                File.WriteAllText(Path.Combine(dir, "report.json"), JsonSerializer.Serialize(item.Report, options));
            }
            Directory.Move(staging, output);
        }
        catch
        {
            Directory.Delete(staging, true);
            throw;
        }
        Console.WriteLine($"Wrote {results.Count} pairs to {output}");
    }
    if (args.Length == 0)
        Console.WriteLine($"PASS {results.Count} expected verdicts, {results.Sum(r => r.Report.DifferentialPairs)} checked pairs");
    return status;
}
catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
