// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;

namespace Monad.Apps;

public static class PolicyTests
{
    public static void Test()
    {
        Defaults();
        Malformed();
        Isolation();
        Console.WriteLine("PASS timer policy, explicit opt-outs, strict manifests and isolated read admission");
    }

    private static string Source(string fields) => $$$"""
        {"title":"Policy","description":"Read policy","inputs":[
            {"name":"remote","label":"Rate","value":8,{{{fields}}}}
        ],"outputs":{}}
        """;

    private static void Defaults()
    {
        foreach (string? provider in new string?[] { null, "external", "timer" })
        foreach (bool? requested in new bool?[] { null, false, true })
        foreach (int delay in new[] { 0, 1, 10000 })
        {
            string fields = FormattableString.Invariant($"\"delayMs\":{delay}");
            if (requested.HasValue) fields += requested.Value ? ",\"cancelable\":true" : ",\"cancelable\":false";
            if (provider != null) fields += $",\"provider\":\"{provider}\"";
            string json = Source(fields);
            if (delay == 0 && (provider == "timer" || requested == true))
            {
                Reject(() => Manifest.Parse(json), fields);
                continue;
            }

            bool expected = requested ?? (provider == "timer");
            var manifest = Manifest.Parse(json);
            var input = manifest.Inputs.Single();
            Require(input.Provider == (provider ?? "external") && input.Cancelable == expected, fields);
            string saved = Format.Json(manifest);
            using var doc = JsonDocument.Parse(saved);
            var stored = doc.RootElement.GetProperty("inputs")[0];
            Require(stored.GetProperty("cancelable").GetBoolean() == expected &&
                stored.GetProperty("provider").GetString() == input.Provider, "Package omitted resolved policy");
            Require(Format.Parse<Manifest>(saved).Inputs.Single() == input &&
                Manifest.Parse(saved).Inputs.Single() == input, "Policy changed on reload");
        }

        var mixed = Manifest.Parse("""
            {"title":"Mixed","description":"Per-input defaults","inputs":[
                {"name":"op","label":"Operation","value":1,"choices":["+","-"]},
                {"name":"a","label":"A","value":0,"provider":"timer","delayMs":1},
                {"name":"b","label":"B","value":0,"delayMs":1,"provider":"timer","cancel\u0061ble":false},
                {"name":"c","label":"C","value":0,"delayMs":1}
            ],"outputs":{}}
            """);
        Require(mixed.Inputs is [{ Cancelable: false, Choices: ["+", "-"] }, { Cancelable: true },
            { Cancelable: false }, { Cancelable: false }], "Policy leaked between inputs or changed menu choices");
    }

    private static void Malformed()
    {
        const string timer = "\"provider\":\"timer\",\"delayMs\":1";
        foreach (string value in new[] { "null", "true", "\"Timer\"", "\"other\"", "\"\\ud800\"" })
            RejectField($"\"delayMs\":1,\"provider\":{value}");
        foreach (string value in new[] { "-1", "10001", "\"1\"", "1.5", "null" })
            RejectField($"\"provider\":\"timer\",\"delayMs\":{value}");
        foreach (string value in new[] { "null", "\"false\"", "0", "[]" })
            RejectField($"{timer},\"cancelable\":{value}");

        RejectField("\"provider\":\"timer\"");
        RejectField(timer + ",\"cancellable\":true");
        RejectField(timer + ",\"provider\":\"external\"");
        RejectField(timer + ",\"delayMs\":0");
        RejectField(timer + ",\"cancelable\":true,\"cancel\\u0061ble\":false");
        RejectField(timer + ",\"cancelable\":false,\"cancelable\":false");
        string duplicate = Source(timer).Replace("\"outputs\":{}", "\"outputs\":{},\"outputs\":{}");
        foreach (string text in new[] { "{", "null", "[]", "{}", duplicate })
            Reject(() => Manifest.Parse(text), text);

        static void RejectField(string fields) => Reject(() => Manifest.Parse(Source(fields)), fields);
    }

    private static void Isolation()
    {
        var app = Manifest.Parse(Source("\"delayMs\":1,\"provider\":\"timer\""));
        var read = new Node("main/r", "main", "/functions/0/body/0", "read", [], null, "remote", [], [], []);
        var result = new Node("main/v", "main", "/functions/0/body/1", "const", [], 7, null, [], [], []);
        var graph = new Flow(1, [read, result], new() { ["result"] = result.Id });
        var serial = graph with { Nodes = [read, result with { Success = [read.Id] }] };
        foreach (var (candidate, required) in new[] { (graph, false), (serial, true) })
        {
            Verifier.Verify(candidate);
            app.Validate(candidate);
            var needed = Demand.Needed(candidate, new Dictionary<string, Outcome>(), new HashSet<string> { read.Id });
            Require(needed.Contains(read.Id) == required, "Serial permission lost or invented");
        }

        Reject(() => app.Validate(graph with { Nodes = [read, result with { Order = [read.Id] }] }), "outgoing order");
        Reject(() => app.Validate(graph with { Nodes = [result, read with { Order = [result.Id] }] }), "incoming order");
        var repeated = read with { Id = "main/again", Location = "/functions/0/body/2", Order = [read.Id] };
        var shared = graph with { Nodes = [read, result, repeated] };
        Verifier.Verify(shared);
        Reject(() => app.Validate(shared), "second read of the same resource");
        foreach (var bad in new[] { app.Inputs[0] with { Provider = "unknown" },
            app.Inputs[0] with { DelayMs = 0, Cancelable = false } })
            Reject(() => (app with { Inputs = [bad] }).Validate(graph), "invalid packaged policy");
    }

    private static void Reject(Action action, string label)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException($"Accepted invalid policy {label}");
    }

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
}
