// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text.Json;
using Acme;
using Monad.Runtime;

namespace ClrTrace;

internal sealed class TraceException(string message) : Exception(message);

internal sealed record Location(string File, int Start, int Length, int Line, int Column)
{
    public override string ToString() => $"{File}:{Line}:{Column}";
}

internal record Site(int Slot, string Import, Location Location, Location[] CallSites);
internal sealed record Entry(int Sequence, string Phase, int Slot, string Import, Location Location,
    Location[] CallSites) : Site(Slot, Import, Location, CallSites);
internal sealed record Recording(string Case, string Export, string Status, Entry[] Events, Site[] Omitted);

internal sealed class SourceMap
{
    private readonly Dictionary<string, Dictionary<int, Site>> exports = new();

    public SourceMap()
    {
        var dir = AppContext.BaseDirectory;
        var files = new[] { "Quotes.msf", "Comparisons.msf" }
            .ToDictionary(file => file, file => File.ReadAllText(Path.Combine(dir, file)));
        using var api = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(dir, "api.json")));
        var root = api.RootElement;
        if (root.GetProperty("schema").GetString() != "monadsharp.library.v1" ||
            root.GetProperty("type").GetString() != typeof(Quotes).FullName ||
            root.GetProperty("assemblySha256").GetString() != Hash(typeof(Quotes)) ||
            root.GetProperty("runtimeSha256").GetString() != Hash(typeof(CallbackTrace)))
            throw new TraceException("The API map and loaded binaries do not match.");

        foreach (var export in root.GetProperty("exports").EnumerateArray())
        {
            if (!export.GetProperty("isAsync").GetBoolean()) continue;
            var slots = new Dictionary<int, Site>();
            foreach (var node in export.GetProperty("graph").GetProperty("nodes").EnumerateArray())
            {
                if (node.GetProperty("op").GetString() != "ClrCall") continue;
                int id = node.GetProperty("id").GetInt32();
                string import = node.GetProperty("resource").GetString()!;
                var leaf = Locate(node.GetProperty("location"), import);
                var callers = node.GetProperty("callSites").EnumerateArray().Select(site => Locate(site)).ToArray();
                slots.Add(id, new(id, import, leaf, callers));
            }
            exports.Add(export.GetProperty("name").GetString()!, slots);
        }

        Location Locate(JsonElement element, string? expected = null)
        {
            var loc = element.Deserialize<Location>(JsonSerializerOptions.Web)!;
            if (!files.TryGetValue(loc.File, out var source) || loc.Start < 0 || loc.Length < 3 ||
                loc.Start > source.Length - loc.Length)
                throw new TraceException("Invalid source range in api.json.");
            // Offsets use the original UTF-16 buffer. Only line counting folds CRLF.
            var prefix = source[..loc.Start].Replace("\r\n", "\n").Replace('\r', '\n').AsSpan();
            var call = source.AsSpan(loc.Start, loc.Length);
            int paren = call.IndexOf('(');
            if (loc.Line != 1 + prefix.Count('\n') || loc.Column != prefix.Length - prefix.LastIndexOf('\n') ||
                paren < 1 || call[^1] != ')' || (expected != null && !call[..paren].TrimEnd().SequenceEqual(expected)))
                throw new TraceException($"Source does not match api.json at {loc}.");
            return loc;
        }

        static string Hash(Type type) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(type.Assembly.Location)));
    }

    // Only completed invocations reach here. Missing starts are a set difference,
    // never synthetic scheduler events or an inferred reason for non-execution.
    public Recording Map(string example, string export, string status, CallbackEvent[] events)
    {
        var sites = exports[export];
        var seen = new HashSet<int>();
        var active = new HashSet<int>();
        var mapped = new List<Entry>();
        foreach (var e in events)
        {
            if (e.Sequence != mapped.Count + 1 || e.Export != export ||
                !sites.TryGetValue(e.Slot, out var site) || site.Import != e.Import)
                throw new TraceException("Callback event does not match the export map or sequence.");
            bool valid = e.Phase switch
            {
                "start" => seen.Add(e.Slot) && active.Add(e.Slot),
                "ok" or "failed" or "canceled" => active.Remove(e.Slot),
                _ => false
            };
            if (!valid) throw new TraceException($"Unexpected callback phase for slot {e.Slot}.");
            mapped.Add(new(e.Sequence, e.Phase, e.Slot, e.Import, site.Location, site.CallSites));
        }
        if (active.Count != 0) throw new TraceException("A callback has no terminal event.");
        return new(example, export, status, [.. mapped], [.. sites.Values.Where(s => !seen.Contains(s.Slot))]);
    }
}
