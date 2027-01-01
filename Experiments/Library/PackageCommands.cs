// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;

namespace Monad.Library;

internal static class PackageCommands
{
    internal static GiveConstantLimits TakeLimits(ref string[] args, out bool specified)
    {
        var limits = new GiveConstantLimits();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int index = 1;
        while (index < args.Length && ConstantOption(args[index]))
        {
            string key = args[index++];
            if (index == args.Length) throw new InvalidDataException($"Missing value for {key}.");
            limits = SetLimit(limits, key, args[index++], seen);
        }
        specified = index > 1;
        if (specified) args = [args[0], .. args[index..]];
        return limits;
    }

    private static bool ConstantOption(string key) =>
        key is "--const-slots" or "--const-iterations" or "--const-bytes" or "--const-output";

    private static GiveConstantLimits SetLimit(GiveConstantLimits current, string key, string value,
        HashSet<string> seen)
    {
        if (!seen.Add(key)) throw new InvalidDataException($"Duplicate {key}.");
        if (!long.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long n))
            throw new InvalidDataException($"Expected a nonnegative integer for {key}.");
        return key switch
        {
            "--const-slots" => current with { Slots = n },
            "--const-iterations" => current with { Iterations = n },
            "--const-bytes" => current with { DataBytes = n },
            "--const-output" => current with { OutputBytes = n },
            _ => throw new InvalidDataException($"Unknown build option {key}.")
        };
    }

    public static int Build(string[] files, GiveTextMode textMode, bool checkOnly = false)
    {
        var entries = new List<string>();
        var recordEntries = new List<string>();
        bool specialize = files is ["--specialize", ..];
        if (specialize) files = files[1..];
        var paths = new List<string>();
        while (files is ["--proofs", ..])
        {
            if (!specialize || textMode != GiveTextMode.Inline || files.Length < 3 || paths.Count >= 64)
                throw new InvalidDataException("Expected --specialize --proofs FILE with current Give sources.");
            paths.Add(files[1]);
            files = files[2..];
        }
        var proofs = paths.Count == 0 ? null : ProofCommands.Load([.. paths]);
        EntryPackage Deploy(EntryPackage original) => proofs != null
            ? GiveSpecialization.Apply(original, proofs)
            : specialize ? GiveSpecialization.Apply(original) : original;
        bool catalog = files is ["--catalog", ..];
        if (catalog) files = files[1..];
        var budget = textMode == GiveTextMode.Inline
            ? new GiveBuildBudget(int.MaxValue, int.MaxValue, int.MaxValue)
            : new GiveBuildBudget();
        var pinned = new List<(string Path, string Pin)>();
        int index = 0;
        var limits = new HashSet<string>(StringComparer.Ordinal);
        while (index < files.Length && (ConstantOption(files[index]) ||
            files[index] is "--units" or "--source-bytes" or "--declarations" or "--entry" or "--record-entry" or "--module"))
        {
            string key = files[index++];
            if (index == files.Length) throw new InvalidDataException($"Missing value for {key}.");
            string value = files[index++];
            if (key == "--module")
            {
                if (index == files.Length || pinned.Count >= 63)
                    throw new InvalidDataException("Expected up to 63 modules as --module FILE SHA256.");
                pinned.Add((value, files[index++]));
            }
            else if (key == "--entry") entries.Add(value);
            else if (key == "--record-entry") recordEntries.Add(value);
            else if (ConstantOption(key)) budget = budget with { Constants = SetLimit(budget.Constants, key, value, limits) };
            else if (!int.TryParse(value, out int limit)) throw new InvalidDataException($"Invalid integer for {key}.");
            else budget = key switch
            {
                "--units" => budget with { Units = limit },
                "--source-bytes" => budget with { SourceBytes = limit },
                _ => budget with { Declarations = limit }
            };
        }
        budget.Validate();
        files = files[index..];
        ScalarComposition? library = null;
        if (files is ["--library", var path, .. var units])
        {
            if (catalog) throw new InvalidDataException("Catalogs cannot embed a scalar library.");
            using var stream = File.OpenRead(path);
            if (stream.Length > ScalarComposition.MaxBytes)
                throw new InvalidDataException("Oversized scalar library.");
            var data = new byte[stream.Length];
            stream.ReadExactly(data);
            library = ScalarComposition.Read(data);
            files = units;
        }
        while (files is ["--module", var fileName, var pin, .. var remaining])
        {
            if (pinned.Count == 63) throw new InvalidDataException("At most 63 pinned modules.");
            pinned.Add((fileName, pin));
            files = remaining;
        }
        if (files is ["--module", ..]) throw new InvalidDataException("Expected --module FILE SHA256.");
        var modules = GiveModule.ReadMany(textMode, pinned.Select(m =>
            ((ReadOnlyMemory<byte>)ModuleCommands.ReadBytes(m.Path), m.Pin)), budget.Constants, budget.Cancellation);
        if (files.Length < 1 || files.Length > budget.Units)
            throw new InvalidDataException($"Source admission received {files.Length} files. Expected 1..{budget.Units} .gv units. Adjust --units.");
        var sources = new List<SourceText>();
        var encoding = new UTF8Encoding(false, true);
        long total = 0;
        foreach (var file in files)
        {
            using var stream = File.OpenRead(file);
            long length = stream.Length;
            if (textMode == GiveTextMode.LegacyExpansion && length > 1 << 20)
                throw new InvalidDataException($"Source {file} has {length} bytes, unit limit 1048576.");
            if (length > budget.SourceBytes - total)
                throw new InvalidDataException($"Source {file} needs {length} bytes with {budget.SourceBytes - total} remaining, --source-bytes limit {budget.SourceBytes}.");
            if (length > Array.MaxLength)
                throw new InvalidDataException($"Source {file} exceeds the host byte array capacity of {Array.MaxLength}.");
            total += length;
            var data = new byte[length];
            stream.ReadExactly(data);
            if (stream.ReadByte() != -1)
                throw new InvalidDataException($"Source {file} changed while loading.");
            string text;
            try { text = encoding.GetString(data); }
            catch (DecoderFallbackException error)
            {
                throw new InvalidDataException($"{Path.GetFileName(file)} has invalid UTF-8 at byte offset {error.Index}.", error);
            }
            sources.Add(new(text.TrimStart('\uFEFF'), file));
        }
        if (catalog)
        {
            if (recordEntries.Count != 0) throw new InvalidDataException("Catalogs cannot publish record results.");
            var parts = GivePackage.Catalog(textMode, [.. sources], modules,
                entries.Count == 0 ? default : [.. entries], budget);
            if (specialize) parts = parts.Select(Deploy);
            EntryCatalog.Write(parts, checkOnly ? Stream.Null : Console.OpenStandardOutput());
            if (checkOnly) Console.WriteLine("PASS Give catalog");
            return 0;
        }
        var package = new GivePackage(textMode, [.. sources], library: library, modules: modules,
            entries: entries.Count == 0 ? default : [.. entries], budget: budget, recordEntries: [.. recordEntries]);
        if (checkOnly && !package.HasEntries && package.HasTheorems && !specialize)
        {
            Console.WriteLine("PASS Give theorem library");
            return 0;
        }
        var model = Deploy(package.Model);
        var bytes = model.Write();
        if (checkOnly) Console.WriteLine($"PASS Give package with {package.Model.Exports.Length} entries");
        else Console.OpenStandardOutput().Write(bytes);
        return 0;
    }

    public static int Inspect(string file, string entry) => Inspect(ReadPackage(file), entry);

    internal static EntryPackage ReadPackage(string file)
    {
        using var stream = File.OpenRead(file);
        if (stream.Length > EntryPackage.MaxBytes) throw new InvalidDataException("Entry package exceeds the host byte array capacity.");
        var data = new byte[stream.Length];
        stream.ReadExactly(data);
        return EntryPackage.Read(data);
    }

    public static int Inspect(EntryPackage package, string entry, TransformPlan? transform = null)
    {
        var summary = package.Analyze(entry);
        var proof = package.Prove(entry);
        var bodies = summary.Dependencies.Append(summary).ToDictionary(d => d.Name);
        // IDs are frame-local. Include a bounded path to distinguish two uses
        // of the very same body without flattening an exponential call graph.
        IEnumerable<object> Decisions(string name, EntryProof frame, string path)
        {
            foreach (var check in frame.Local.Checks)
                yield return new { path, name, check };
            foreach (var step in bodies[name].Plan.Steps)
            {
                var a = step.Activity;
                if (frame.Calls.TryGetValue(a.Id, out var child))
                    foreach (var row in Decisions(a.Name[5..], child, $"{path}/{a.Id}")) yield return row;
                if (!frame.Scalars.TryGetValue(a.Id, out var scalar)) continue;
                var parts = package.Library!.Entry(a.Name[7..]).Calls;
                for (int i = 0; i < parts.Length; i++)
                    if (scalar.Stages[i] is { } stage)
                        foreach (var check in stage.Checks)
                            yield return new { path = $"{path}/{a.Id}/{i}", name = parts[i], check };
            }
        }
        var checks = Decisions(entry, proof, "root").Take(513).ToArray();
        var possible = summary.Slots.ToHashSet();
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            entry, version = transform?.Version ?? package.Version,
            // The process accepts one complete value. Steps and the checked
            // entry signature below still refer to the flattened arguments.
            Inputs = transform?.RecordInput is { } descriptor ? [descriptor] : summary.Inputs,
            summary.Output,
            RequiredArguments = transform?.RecordInput != null ? [0] : summary.RequiredArguments,
            summary.Slots,
            package.TextBytes,
            recordResult = package.RecordResults.GetValueOrDefault(entry),
            result = summary.Plan.Result, completion = summary.Plan.Roots,
            steps = summary.Plan.Steps.Select(s => new
            {
                slot = s.Activity.Id, s.Activity.Name, s.Activity.Type, s.Activity.Inputs,
                textBytes = s.Activity.Text == null ? (int?)null : Encoding.UTF8.GetByteCount(s.Activity.Text),
                possible = possible.Contains(s.Activity.Id), s.Activity.Guards, s.Activity.After,
                effect = s.Activity.Effect.ToString(), s.Activity.Resource, s.Previous,
                predecessors = s.Predecessors.IsDefault ? [] : s.Predecessors
            }),
            dependencies = summary.Dependencies.Select(d => d.Name),
            scalarCalls = bodies.Values.SelectMany(d => d.Plan.Steps
                .Where(s => s.Activity.Name.StartsWith("scalar.", StringComparison.Ordinal))
                .Select(s => new { caller = d.Name, slot = s.Activity.Id, entry = s.Activity.Name[7..],
                    parts = package.Library!.Entry(s.Activity.Name[7..]).Calls })),
            proof = new { proof.Truncated, moreChecks = checks.Length > 512, checks = checks.Take(512) },
            requirements = summary.Requirements.Select(r => new { r.Name, r.Inputs, r.Output,
                effect = r.Effect.ToString(), r.Resource, groups = r.Groups.IsDefault ? null : r.Groups.ToArray() }),
            hostCalls = summary.Plan.Steps.Select(s => s.Activity).Where(a => a.Name.StartsWith("host.", StringComparison.Ordinal))
                .Select(a => new { slot = a.Id, a.Name, possible = possible.Contains(a.Id), a.Guards, a.After })
        }, JsonSerializerOptions.Web));
        return 0;
    }
}
