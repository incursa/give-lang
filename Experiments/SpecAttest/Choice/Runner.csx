// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

string dll = args[0];
var probes = Probe.Cases().ToArray();
if (args.Length == 2)
{
    var smoke = new Probe(0, "smoke", "int main(){var n=1;return n;}", Probe.Result(1));
    var held = new Probe(0, "held", "", Probe.Result(1), "pause", Probe.Read);
    const string partial = """
        {"trace":[{"id":"main/n","state":"ok"}],"observation":{"values":{"result":1},"effects":[],"failures":[],"world":{}}}
        """;
    const string layout = """
        {"version":1,"nodes":[
          {"id":"main/flag","op":"const","value":1},
          {"id":"left","op":"const","value":7,"guards":[{"id":"main/flag","nonzero":true}]},
          {"id":"right","op":"const","value":9,"guards":[{"id":"main/flag","nonzero":false}]},
          {"id":"pick","op":"select","inputs":["main/flag","left","right"],"guards":[]}
        ],"outputs":{"result":"pick"}}
        """;
    var compile = probes.Single(p => p.Name == "select-layout");
    if (await Test(smoke) != null || await Test(smoke with { Observation = Probe.Result(2) }) == null
        || !Matches(held, partial) || Matches(held, partial.Replace("main/n", Probe.Read))
        || Matches(held, partial.Replace("\"effects\":[]", "\"effects\":[{}]"))
        || Matches(held, partial.Replace("\"result\":1", "\"result\":0"))
        || Matches(held, partial.Replace("\"state\":\"ok\"", "\"state\":\"pending\""))
        || !Matches(compile, layout) || Matches(compile, layout.Replace("\"left\",\"right\"", "\"right\",\"left\""))
        || Matches(compile, layout.Replace("false", "true"))
        || probes.Select(p => p.Name).Distinct().Count() != probes.Length)
        throw new InvalidDataException("CLI or oracle control failed");
    Console.Error.WriteLine($"PASS CLI smoke and oracle controls. {probes.Length} conformance cases not run.");
    return 0;
}

var results = new List<(Probe Case, string? Error)>();
foreach (var probe in probes)
{
    string? error = await Test(probe);
    Console.Error.WriteLine($"{probe.Name}: {error ?? "PASS"}");
    results.Add((probe, error));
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
    snapshot_id = $"choice-{now.UtcTicks}", generated_at = now,
    producer = new { name = "Choice offline oracle", version = Hash(File.ReadAllBytes(typeof(Probe).Assembly.Location)) },
    requirements = results.GroupBy(r => r.Case.Rule).OrderBy(g => g.Key).Select(group => new
    {
        requirement_id = $"REQ-MSH-CHOICE-{group.Key:D4}",
        observations = group.Select(r => new
        {
            kind = "test_" + r.Case.Name.Replace('-', '_'), status = r.Error == null ? "passed" : "failed",
            refs = new[] { $"VER-MSH-CHOICE-{group.Key:D4}", r.Case.Name, $"cli-sha256:{cli}",
                $"source-sha256:{Hash(Encoding.UTF8.GetBytes(r.Case.Text))}" }.Concat(binaries),
            summary = r.Error ?? $"Matched {r.Case.Command} oracle for {r.Case.Name}."
        })
    })
};
Console.WriteLine(JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true }));
int failures = results.Count(r => r.Error != null);
Console.Error.WriteLine($"{results.Count - failures}/{results.Count} choice cases passed");
return failures == 0 ? 0 : 1;

async Task<string?> Test(Probe probe)
{
    string file = probe.Name + (probe.Text.StartsWith('{') ? ".json" : ".msf");
    File.WriteAllText(file, probe.Text);
    var start = new ProcessStartInfo("dotnet")
    {
        ArgumentList = { dll, probe.Command, file }, UseShellExecute = false,
        RedirectStandardOutput = true, RedirectStandardError = true
    };
    if (probe.Argument != null) start.ArgumentList.Add(probe.Argument);
    using var process = Process.Start(start)!;
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    try { await process.WaitForExitAsync(timeout.Token); }
    catch (OperationCanceledException)
    {
        process.Kill(entireProcessTree: true);
        return "CLI timeout";
    }
    string output = await stdout, error = await stderr;
    if (probe.Command == "check")
    {
        // Reject a private reference, not just the unsupported choose operation.
        string reference = probe.Name == "invalid-then" ? "other" : "first";
        if (process.ExitCode == 1 && output.Length == 0 && error.Contains(reference, StringComparison.Ordinal)
            && error.Contains("visible", StringComparison.OrdinalIgnoreCase)) return null;
        return $"Expected a visibility diagnostic for {reference}. {error.Split('\n')[0]}";
    }
    if (process.ExitCode != 0 || error.Length != 0)
        return $"{probe.Command} exit {process.ExitCode}: {error.Split('\n')[0]}";
    try { return Matches(probe, output) ? null : $"Unexpected {probe.Command} result for {probe.Name}"; }
    catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
    { return $"Invalid {probe.Command} response: {e.Message}"; }
}

static bool Matches(Probe probe, string output)
{
    var root = JsonNode.Parse(output, documentOptions: new() { AllowDuplicateProperties = false });
    if (probe.Command == "compile") return Layout(root, probe.Name == "outer-prefix");
    var expected = JsonSerializer.SerializeToNode(probe.Observation, JsonSerializerOptions.Web);
    bool pause = probe.Command == "pause";
    if (!pause && (root?["matchesSource"]?.GetValue<bool>() != true || !JsonNode.DeepEquals(root["expected"], expected)))
        return false;
    var run = pause ? root : root?["run"];
    if (!JsonNode.DeepEquals(run?["observation"], expected) || run?["trace"] is not JsonArray { Count: > 0 } trace)
        return false;
    var seen = new HashSet<string>(StringComparer.Ordinal);
    bool found = false;
    foreach (var frame in trace)
    {
        string? id = frame?["id"]?.GetValue<string>();
        if (string.IsNullOrEmpty(id) || !seen.Add(id) || pause && id == probe.Argument
            || frame?["state"]?.GetValue<string>() is not ("ok" or "failed" or "blocked" or "skipped")) return false;
        if (id == probe.Frame) found = frame?["state"]?.GetValue<string>() == probe.State;
    }
    return probe.Frame == null || found;
}

static bool Layout(JsonNode? graph, bool nested)
{
    if (graph?["version"]?.GetValue<int>() != 1 || graph["nodes"] is not JsonArray nodes) return false;
    var selects = nodes.Where(n => n?["op"]?.GetValue<string>() == "select").ToArray();
    if (selects.Length != 1 || selects[0] is not JsonObject select || select["guards"] is not JsonArray prefix
        || select["inputs"] is not JsonArray { Count: 3 } inputs || select["id"] == null) return false;
    if (nested)
        return prefix.Count == 1 && prefix[0]?["id"]?.GetValue<string>() == "main/outer"
            && prefix[0]?["nonzero"]?.GetValue<bool>() == true
            && JsonNode.DeepEquals(inputs, new JsonArray("main/flag", "main/flag", "main/outer"));
    if (prefix.Count != 0 || !JsonNode.DeepEquals(graph["outputs"]?["result"], select["id"])) return false;
    JsonNode? Producer(int index) => nodes.Single(n => JsonNode.DeepEquals(n?["id"], inputs[index]));
    bool Arm(int index, int value, bool nonzero) =>
        Producer(index)?["value"]?.GetValue<int>() == value && Producer(index)?["guards"] is JsonArray { Count: 1 } guards
        && JsonNode.DeepEquals(guards[0]?["id"], inputs[0]) && guards[0]?["nonzero"]?.GetValue<bool>() == nonzero;
    return inputs[0]?.GetValue<string>() == "main/flag" && Arm(1, 7, true) && Arm(2, 9, false);
}

static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
