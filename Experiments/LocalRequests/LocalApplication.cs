// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;

namespace LocalRequests;

// Exactly one immutable snapshot is checked, approved and run. File names in
// the description are labels. Only the caller opens files or supplies bytes.
internal sealed class LocalApplication
{
    // The CLI and the editor run the same program under the same limits.
    // A call may be pure. It need not correspond to a provider invocation.
    internal const int CallLimit = 65536;
    internal const int VisitLimit = 100000;

    internal sealed record Module(byte[] Bytes, string Pin);
    internal readonly GivePackage Source;
    internal readonly SourceText Caller;
    internal readonly EntrySummary Summary;
    internal readonly JsonElement Identity;
    internal readonly string? GrantSha256;
    internal readonly ReadTable? Table;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    private static string Decode(byte[] bytes)
    {
        var text = Utf8.GetString(bytes);
        return text.StartsWith('\uFEFF') ? text[1..] : text;
    }

    internal static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    internal LocalApplication(string entry, string file, byte[] source, byte[] manifest,
        IReadOnlyList<Module> modules, byte[]? table)
    {
        if (source.Length > 1 << 20 || manifest.Length > 16384 || modules.Count > 63 ||
            modules.Sum(m => (long)m.Bytes.Length) > 16 << 20)
            throw new InvalidDataException("Local source, manifest or module set exceeds its byte limit.");
        GiveProject.CheckUnifiedManifest(Decode(manifest), file);
        var pins = GiveModule.ReadMany(modules.Select(m => ((ReadOnlyMemory<byte>)m.Bytes, m.Pin)), new());
        Caller = new SourceText(Decode(source), file);
        Source = new GivePackage([Caller], modules: pins, entries: [entry]);
        Summary = Source.Model.Analyze(entry);
        if (Summary.Inputs is not ["int"] || Summary.Output != "int")
            throw new InvalidDataException("Expected one int input and an int result for this local host.");
        HostRequirement? operation = Summary.Requirements switch
        {
            [] => null,
            [{ Effect: Effect.Read, Inputs: ["int"], Output: "int", Resource: null } read]
                when read.Groups.IsDefault => read,
            _ => throw new InvalidDataException("Local cases support pure entries or one int to int read.")
        };
        if (table != null)
        {
            Table = new ReadTable(table);
            if (Table.Name != operation?.Name)
                throw new InvalidDataException("The table does not match the qualified read required by this entry.");
        }

        // Canonical ordering makes the same pins relocatable. Reapproval is
        // required even if an edit preserves the effect report or plan bytes.
        var identity = new
        {
            schema = "give.local-binding.v1",
            host = "Give.Local.Table",
            entry,
            inputs = Summary.Inputs,
            output = Summary.Output,
            source = new { file, sha256 = Digest(source), projectSha256 = Digest(manifest) },
            modules = pins.Select((m, i) => new { name = m.Name, sha256 = modules[i].Pin })
                .OrderBy(m => m.name, StringComparer.Ordinal),
            packageSha256 = Digest(Source.Model.Write()),
            read = operation == null ? null : new
            {
                name = operation.Name, inputs = operation.Inputs, output = operation.Output, effect = "read"
            },
            tableSha256 = table == null ? null : Digest(table)
        };
        byte[] description = JsonSerializer.SerializeToUtf8Bytes(identity);
        Identity = JsonElement.Parse(description);
        if (Table != null) GrantSha256 = Digest(description);
    }

    // The hash is a comparison against an explicit decision made outside
    // the project. Neither the application nor a saved case grants a read.
    internal LinkedEntry Authorize(string? approval)
    {
        if (Summary.Requirements.IsEmpty)
        {
            if (approval != null) throw new InvalidDataException("No read grant is needed for a pure entry.");
            return Source.Model.Link([Summary.Name], [])[Summary.Name];
        }
        if (Table == null || approval == null || approval != GrantSha256)
            throw new InvalidDataException("Use --table and --allow-read with the reviewed binding digest from inspect --package.");
        var binding = new HostBinding(new(Table.Name, ["int"], "int", Effect.Read));
        return Source.Model.Link([Summary.Name], [binding])[Summary.Name];
    }
}

// A missing response is a host configuration error. It cannot satisfy a
// saved case expecting a Give failure, including InvalidValue.
internal sealed class MissingRowException(string name, int key)
    : InvalidOperationException($"No local row for {name}({key}).");

internal sealed class ReadTable
{
    private readonly Dictionary<int, int> rows = [];
    internal readonly string Name;

    internal ReadTable(byte[] data)
    {
        if (data.Length > 65536) throw new InvalidDataException("Local table exceeds 64 KiB.");
        var root = JsonElement.Parse(data, new JsonDocumentOptions { AllowDuplicateProperties = false });
        if (root.GetPropertyCount() != 3 || root.GetProperty("schema").GetString() != "give.read-table.v1" ||
            root.GetProperty("name").GetString() is not { Length: > 0 } name ||
            root.GetProperty("rows").GetArrayLength() is < 1 or > 256)
            throw new InvalidDataException("Expected give.read-table.v1 with a qualified read and 1..256 rows.");
        Name = name;
        foreach (var row in root.GetProperty("rows").EnumerateArray())
            if (row.GetPropertyCount() != 2 || !rows.TryAdd(row.GetProperty("input").GetInt32(), row.GetProperty("value").GetInt32()))
                throw new InvalidDataException("Expected distinct int inputs and one int value per row.");
    }

    internal int Lookup(HostBinding binding, object[] arguments)
    {
        if (binding.Contract.Name != Name || arguments is not [int key])
            throw new InvalidOperationException("Unexpected table request.");
        if (!rows.TryGetValue(key, out int value))
            throw new MissingRowException(Name, key);
        return value;
    }
}
