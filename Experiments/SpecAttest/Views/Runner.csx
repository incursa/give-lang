// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

string dll = args[0];
var probes = Probe.All();
if (args.Length == 2)
{
    var success = await Test(new(0, "scalar", "int main(){var n=7;return n;}", 7));
    var rejection = await Test(new(0, "missing", "int main(){return absent;}", null));
    if (success != null || rejection != null) throw new InvalidDataException($"{success} {rejection}");
    var good = await Invoke("run", "scalar.msf");
    var syntax = new Output(1, "", "probe.msf(1,1): error MS2001: expected token");
    var bind = new Output(1, "", "probe.msf(1,1): error MS3040: incompatible");
    var wrong = JsonNode.Parse(good.Out)!;
    wrong["run"]!["observation"]!["values"]!["result"] = 99;
    if (Accepted(good, 1) || Accepted(good with { Out = wrong.ToJsonString() }, 7)
        || Accepted(good with { Out = "{}" }, 7) || Rejected(syntax)
        || Rejected(bind with { Out = "spurious graph" }) || Rejected(bind with { Exit = 2 })
        || Rejected(bind with { Error = syntax.Error + "\n" + bind.Error })
        || probes.DistinctBy(p => p.Name).Count() != probes.Length
        || probes.Any(p => p.Source.Contains("{{", StringComparison.Ordinal))
        || probes.GroupBy(p => p.Rule).Any(g => !g.Any(p => p.Result == null) || !g.Any(p => p.Result != null)))
        throw new InvalidDataException("Views oracle control failed");
    Console.Error.WriteLine($"PASS CLI smoke and oracle controls for {probes.Length} cases. Views conformance not run.");
    return 0;
}

var results = new List<(Probe Case, string? Error)>();
foreach (var probe in probes)
{
    var error = await Test(probe);
    results.Add((probe, error));
    Console.Error.WriteLine($"{probe.Name}: {error ?? "PASS"}");
}

var now = DateTimeOffset.UtcNow;
string cli = Hash(File.ReadAllBytes(dll));
string compiler = Path.Combine(Path.GetDirectoryName(dll)!, "Monad.Compiler.dll");
string simulation = Path.Combine(Path.GetDirectoryName(dll)!, "Monad.Simulation.dll");
List<string> binaries = [];
if (File.Exists(compiler)) binaries.Add($"compiler-sha256:{Hash(File.ReadAllBytes(compiler))}");
if (File.Exists(simulation)) binaries.Add($"simulation-sha256:{Hash(File.ReadAllBytes(simulation))}");
var snapshot = new
{
    snapshot_id = $"views-{now.UtcTicks}", generated_at = now,
    producer = new { name = "Views offline oracle", version = Hash(File.ReadAllBytes(typeof(Probe).Assembly.Location)) },
    requirements = results.GroupBy(r => r.Case.Rule).Select(group => new
    {
        requirement_id = $"REQ-MSH-VIEWS-{group.Key:D4}",
        observations = group.Select(r => new
        {
            kind = "test_" + r.Case.Name.Replace('-', '_'), status = r.Error == null ? "passed" : "failed",
            refs = new[] { $"VER-MSH-VIEWS-{group.Key:D4}", r.Case.Name, $"cli-sha256:{cli}",
                $"source-sha256:{Hash(Encoding.UTF8.GetBytes(r.Case.Source))}" }.Concat(binaries),
            summary = r.Error ?? (r.Case.Result == null ? "Binding rejected by check and run." : $"Scalar result {r.Case.Result}.")
        })
    })
};
Console.WriteLine(JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true }));
int failures = results.Count(r => r.Error != null);
Console.Error.WriteLine($"{results.Count - failures}/{results.Count} views cases passed");
return failures == 0 ? 0 : 1;

async Task<string?> Test(Probe probe)
{
    string file = probe.Name + ".msf";
    File.WriteAllText(file, probe.Source);
    var check = await Invoke("check", file);
    var run = await Invoke("run", file);
    if (probe.Result is not int value)
        return Rejected(check) && Rejected(run) ? null : "Expected binding rejection. " + Describe(check, run);
    if (check.Exit != 0 || !check.Out.StartsWith("Valid source and graph", StringComparison.Ordinal)
        || !string.IsNullOrWhiteSpace(check.Error) || !Accepted(run, value))
        return $"Expected pure result {value}. " + Describe(check, run);
    return null;
}

static string Describe(Output check, Output run)
{
    static string Detail(Output o) => $"exit {o.Exit} " + (o.Error.Split('\n')[0] is { Length: > 0 } line ? line : "");
    return $"check {Detail(check)}, run {Detail(run)}";
}

static bool Rejected(Output output)
{
    if (output.Exit != 1 || output.Out.Length != 0) return false;
    var diagnostics = Regex.Matches(output.Error, @": error (MS\d{4}):");
    return diagnostics.Count > 0 && diagnostics.All(d => d.Groups[1].Value.StartsWith("MS3", StringComparison.Ordinal));
}

static bool Accepted(Output output, int value)
{
    if (output.Exit != 0 || !string.IsNullOrWhiteSpace(output.Error)) return false;
    try
    {
        var result = JsonNode.Parse(output.Out, documentOptions: new() { AllowDuplicateProperties = false });
        var expected = JsonSerializer.SerializeToNode(new { values = new { result = value },
            effects = Array.Empty<object>(), failures = Array.Empty<object>(), world = new { } });
        return result?["matchesSource"]?.GetValue<bool>() == true
            && JsonNode.DeepEquals(expected, result["expected"])
            && JsonNode.DeepEquals(expected, result["run"]?["observation"]);
    }
    catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return false; }
}

async Task<Output> Invoke(string command, string source)
{
    using var process = Process.Start(new ProcessStartInfo("dotnet")
    {
        ArgumentList = { dll, command, source }, UseShellExecute = false,
        RedirectStandardOutput = true, RedirectStandardError = true
    })!;
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    try { await process.WaitForExitAsync(timeout.Token); }
    catch (OperationCanceledException)
    {
        process.Kill(entireProcessTree: true);
        throw new TimeoutException($"{command} {source}");
    }
    return new(process.ExitCode, await stdout, await stderr);
}

static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
internal sealed record Output(int Exit, string Out, string Error);
