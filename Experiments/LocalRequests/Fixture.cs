// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;

namespace LocalRequests;

// Only the installed kit and this binary own registrations. The wire carries
// source and pin bytes, never a command, a path to open, or a list of grants.
internal sealed class Fixture
{
    private sealed record Version(Dictionary<string, string> Pins, string Package);
    private sealed record Registration(string Host, string Entry, string[] Sources, string[] RecordEntries,
        string[] Operations, bool CanPublish, string? FixedId, Dictionary<string, string> Scenarios,
        Dictionary<string, string> Files, Version[] Versions);

    internal readonly string Run, Scenario, RequestId, Entry;
    internal readonly long Id;
    internal readonly bool CanPublish;
    internal readonly EntryPackage Package;
    internal readonly object Ready;
    internal readonly TableProject? Table;

    private static string Digest(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    internal Fixture(string frame)
    {
        using var stream = typeof(Fixture).Assembly.GetManifestResourceStream("LocalRequests.Catalog")!;
        var catalog = JsonSerializer.Deserialize<Registration[]>(stream, JsonSerializerOptions.Web)!;
        using var request = JsonDocument.Parse(frame, new() { MaxDepth = 3, AllowDuplicateProperties = false });
        var root = request.RootElement;
        Run = root.GetProperty("run").GetString()!;
        RequestId = root.GetProperty("requestId").GetString()!;
        Scenario = root.GetProperty("scenario").GetString()!;
        bool localTable = root.TryGetProperty("table", out var table);
        if (root.GetPropertyCount() != (localTable ? 5 : 4) || !localTable && frame.Length > 32768 ||
            !Guid.TryParseExact(Run, "D", out var guid) || guid.ToString() != Run ||
            !long.TryParse(RequestId, NumberStyles.None, CultureInfo.InvariantCulture, out Id) || Id < 1 ||
            Id.ToString(CultureInfo.InvariantCulture) != RequestId || string.IsNullOrEmpty(Scenario))
            throw new InvalidDataException("Expected one editor request with a positive decimal ID.");

        var files = root.GetProperty("files").EnumerateObject().ToDictionary(
            item => item.Name, item => item.Value.GetBytesFromBase64(), StringComparer.Ordinal);
        var hashes = files.ToDictionary(p => p.Key, p => Digest(p.Value), StringComparer.Ordinal);
        if (localTable)
        {
            if (Scenario != "table") throw new InvalidDataException("Expected the local read table scenario.");
            Table = new TableProject(table, files);
            var app = Table.Application;
            Entry = app.Summary.Name;
            Package = app.Source.Model;
            string digest = Digest(Package.Write());
            hashes.Add("application.json", digest);
            // A binding alone cannot select a source location. A held
            // snapshot may later identify a direct call in the caller.
            Ready = new { Run, RequestId, Scenario, host = "Give.Local.Table", stage = "ready", Entry,
                package = digest, hashes, operations = new[] { Table.Provider }, CanPublish,
                sites = Array.Empty<object>(), app.GrantSha256, Table.Input };
            return;
        }
        var matches = from candidate in catalog
                      from version in candidate.Versions
                      where candidate.Files.Count + version.Pins.Count == hashes.Count &&
                            candidate.Files.Concat(version.Pins).All(p => hashes.GetValueOrDefault(p.Key) == p.Value)
                      select (candidate, version);
        var (host, registered) = matches.SingleOrDefault();
        if (host == null || host.FixedId != null && host.FixedId != RequestId || !host.Scenarios.ContainsKey(Scenario))
            throw new InvalidDataException("Unregistered project, request or changed pin.");
        Entry = host.Entry;
        CanPublish = host.CanPublish;
        var modules = GiveModule.ReadMany(registered.Pins.Select(p =>
            ((ReadOnlyMemory<byte>)files[p.Key], p.Value)), new());
        var sources = host.Sources.Select(name => new SourceText(Encoding.UTF8.GetString(files[name]), name)).ToArray();
        var source = new GivePackage([.. sources], modules: modules,
            entries: host.RecordEntries.Contains(Entry) ? [] : [Entry], recordEntries: [.. host.RecordEntries]);
        Package = source.Model;
        string package = Digest(Package.Write());
        if (package != registered.Package) throw new InvalidDataException("Changed application model.");
        hashes.Add("application.json", package);

        var sites = new List<object>();
        foreach (var step in Package.Analyze(Entry).Plan.Steps)
        {
            var op = step.Activity;
            if (!host.Operations.Contains(op.Name) || source.HostSite(op.Name, op.Id) is not { } site ||
                site.Method != Entry || !ReferenceEquals(site.Source, sources[0])) continue;
            var (line, column) = site.Source.GetLinePosition(site.Span.Start);
            sites.Add(new { method = site.Method, provider = op.Name, slot = site.Slot, file = site.Source.Path,
                start = site.Span.Start, length = site.Span.Length, line = line + 1, column = column + 1 });
        }
        Ready = new { Run, RequestId, Scenario, host.Host, stage = "ready", Entry, package, hashes,
            host.Operations, CanPublish, sites };
    }
}
