// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;

namespace Monad.Library.Duplex;

// The build selects a profile. Neither an import nor a serialized resource
// name can select a provider, switch input order or grant an HTTP destination.
internal sealed class DuplexProfile
{
    private readonly string? endpoint;

    internal DuplexProfile(string? endpoint)
    {
        if (endpoint != null && (endpoint.Length is 0 or > 64 || !char.IsAsciiLetter(endpoint[0]) ||
            endpoint.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_'))))
            throw new InvalidDataException("Expected a symbolic GET name, not a URL.");
        this.endpoint = endpoint;
    }

    internal static ImmutableArray<SourceText> HttpLibrary()
    {
        SourceText Read(string name)
        {
            using var reader = new StreamReader(Resource("Http." + name + ".gv"));
            return new(reader.ReadToEnd(), name + ".gv");
        }
        return [Read("Protocol"), Read("Request"), Read("Headers"), Read("Http")];
    }

    internal static EntryPackage Bind(SourceText caller, bool duplex = true) =>
        GivePackage.BindConsoleWithHttp(caller, HttpLibrary(), duplex).Model;

    internal static byte[] Plan(string source)
    {
        var caller = ReplayFiles.Saved(source, false, out _, out _, "Caller");
        var model = Bind(caller);
        _ = Link(model, true);
        return Program.PlanBytes(new GiveAnalysis(null, []) { Entries = model });
    }

    internal static LinkedEntry Link(EntryPackage package, bool duplex)
    {
        if (package.Exports is not [var entry] || !entry.EndsWith(".main", StringComparison.Ordinal) ||
            package.Library != null || package.RecordResults.Count != 0)
            throw new InvalidDataException("Expected a single namespaced main entry.");
        string owner = entry[..^5];
        string input = duplex ? "stdin" : "stdout";
        var linked = package.Link(package.Exports, [
            new(new($"host.{owner}.Console.ReadLine", [], "text", Effect.Ordered, input), input),
            new(new($"host.{owner}.Console.WriteLine", ["text"], "int", Effect.Ordered, "stdout"), "stdout"),
            new(new("host.Give.Http.SendV3", ["text", "text", "text", "bytes", "bytes", "int"], "bytes", Effect.Ordered, "http"), "http")
        ])[entry];
        if (!linked.Entry.Inputs.IsEmpty || linked.Entry.Output != "int")
            throw new InvalidDataException("Expected int main().");
        return linked;
    }

    internal Lowered Lower(EntryPackage package) =>
        Lowering.Build(package, Link(package, true).Entry.Plan, endpoint);

    private static Stream Resource(string name) => typeof(DuplexProfile).Assembly.GetManifestResourceStream(name)
        ?? throw new InvalidDataException($"Missing duplex resource {name}.");

    internal static void Write(Lowered program, string target, string staging, string modelHash)
    {
        string file;
        string? rid = null, cilSha256 = null;
        if (target == "wasm")
        {
            file = "GiveProgram.wasm";
            File.WriteAllBytes(Path.Combine(staging, file), program.Wasm());
            foreach (string module in new[] { "host.mjs", "session.mjs" })
            {
                using var input = Resource("Duplex." + module);
                using var output = File.Create(Path.Combine(staging, module));
                input.CopyTo(output);
            }
        }
        else if (target is "cil" or "aot")
            (file, rid, cilSha256) = ManagedBuild.Write(program, target, staging);
        else throw new InvalidDataException("Choose a single duplex target.");
        var api = new
        {
            target, file, rid, modelSha256 = modelHash, cilSha256,
            imageSha256 = ReplayFiles.Hash(File.ReadAllBytes(Path.Combine(staging, file))),
            contract = JsonElement.Parse(program.Manifest)
        };
        File.WriteAllBytes(Path.Combine(staging, "api.json"), JsonSerializer.SerializeToUtf8Bytes(api));
    }
}
