// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Monad.Computation;
using Monad.MapExecution;
using Monad.ModelLanguage;

namespace ModelLanguageChecks;

internal static partial class Program
{
    private sealed record Format(string Name, Func<CheckedModel, byte[]> Encode, Func<byte[], CheckedModel> Decode);
    private sealed record Timing(double Us, long AllocatedBytes, int Iterations, long[] Ticks, long[] Allocations);

    // Warm single-threaded in-process batches. Calibrate independently, then
    // retain the raw observations. This is not a startup or execution clock.
    private static Timing Time(Func<object> action)
    {
        static long Batch(Func<object> run, int n, out long allocated)
        {
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            object? result = null;
            for (int i = 0; i < n; i++) result = run();
            long elapsed = Stopwatch.GetTimestamp() - start;
            allocated = GC.GetAllocatedBytesForCurrentThread() - bytes;
            GC.KeepAlive(result);
            return elapsed;
        }

        Batch(action, 3, out _);
        int count = 1;
        while (count < 8192 && Batch(action, count, out _) < Stopwatch.Frequency / 100) count *= 2;
        var ticks = new long[9];
        var memory = new long[9];
        for (int sample = 0; sample < ticks.Length; sample++)
            ticks[sample] = Batch(action, count, out memory[sample]);
        return new(Math.Round(ticks.Order().ElementAt(4) * 1e6 / Stopwatch.Frequency / count, 3),
            memory.Order().ElementAt(4) / count, count, ticks, memory);
    }

    private static int Gzip(byte[] bytes)
    {
        using var stream = new MemoryStream();
        using (var gzip = new GZipStream(stream, CompressionLevel.SmallestSize, true)) gzip.Write(bytes);
        return (int)stream.Length;
    }

    private static CheckedModel VerifyAgain(CheckedModel source)
    {
        // Isolate the common model construction and verification cost on already
        // decoded fields. All production loaders also verify during decoding.
        var definitions = source.Package.Definitions.Select(d => new NamedPlan(d.Name,
            Plan.Create([.. d.Plan.Steps.Select(s => s.Activity)], d.Plan.Result)));
        return new(new([.. definitions], source.Package.Exports));
    }

    private static object MeasureFormat(CheckedModel original, CheckedModel edit, Format format)
    {
        byte[] data = format.Encode(original), changed = format.Encode(edit);
        var restored = format.Decode(data);
        Require(original.Package.Write().SequenceEqual(restored.Package.Write()) &&
            data.SequenceEqual(format.Encode(restored)), "Measurement workload mismatch.");
        Require(data.Length == changed.Length, "Expected an equal-length single-operand edit.");
        int differences = data.Zip(changed).Count(pair => pair.First != pair.Second);
        var encode = Time(() => format.Encode(original));
        var verifiedLoad = Time(() => format.Decode(data));
        int compressed = Gzip(data);
        Console.WriteLine(FormattableString.Invariant(
            $"  {format.Name,-7} {data.Length,7} B {compressed,6} gz {differences,2} changed    encode {encode.Us,9:F2} µs {encode.AllocatedBytes,9} B    load {verifiedLoad.Us,9:F2} µs {verifiedLoad.AllocatedBytes,9} B"));
        return new { format.Name, raw = data.Length, gzip = compressed, differences, sha256 = Convert.ToHexStringLower(SHA256.HashData(data)), encode, verifiedLoad };
    }

    private static object EditImpact(CheckedModel before, CheckedModel after)
    {
        // A fresh deserialization naturally has all new plan identities. Reuse
        // only byte-identical bodies, then exercise the registry's update path.
        var old = before.Package.Definitions.ToDictionary(d => d.Name, StringComparer.Ordinal);
        var changed = new List<string>();
        NamedPlan Reuse(NamedPlan candidate)
        {
            if (PlanDocument.Write([old[candidate.Name]]) == PlanDocument.Write([candidate])) return old[candidate.Name];
            changed.Add(candidate.Name);
            return candidate;
        }
        var updated = new EntryPackage([.. after.Package.Definitions.Select(Reuse)], after.Package.Exports, before.Package);
        var affected = updated.Exports.Where(e => changed.Contains(e) ||
            updated.Analyze(e).Dependencies.Any(d => changed.Contains(d.Name))).ToArray();
        var rebuilt = updated.Exports.Where(e => !ReferenceEquals(before.Package.Analyze(e), updated.Analyze(e))).ToArray();
        Require(changed.Count == 1 && affected.SequenceEqual(rebuilt) && updated.Write().SequenceEqual(after.Package.Write()),
            "Unexpected invalidation after a private edit.");
        return new { changed, affected = affected.Length, reused = updated.Exports.Length - rebuilt.Length };
    }

    private static object Work(CheckedModel model, string name, bool edited)
    {
        var package = model.Package;
        int checks = 0, proven = 0, possibleHeaders = 0, observedHeaders = 0, publications = 0, total = 0;
        void Visit(EntryProof proof)
        {
            Require(!proof.Truncated, "Unexpected incomplete proof.");
            checks += proof.Local.Checks.Length;
            proven += proof.Local.Checks.Count(c => c.Proven);
            foreach (var child in proof.Calls.Values) Visit(child);
        }
        foreach (string route in package.Exports)
        {
            Visit(package.Prove(route));
            var summary = package.Analyze(route);
            possibleHeaders += summary.Plan.Steps.Count(s => s.Activity.Name == "host.Header" && summary.Slots.Contains(s.Activity.Id));
        }
        if (name == "helper")
        {
            var result = Pure(model, "Pricing.Quote").Run([100, 9]);
            Require(result.Equals(edited ? 109 : 105), "Wrong helper output.");
            return new { checks, proven, required = package.Analyze("Pricing.Quote").RequiredArguments, result };
        }
        if (name == "periods")
        {
            long last = DateTime.MaxValue.Ticks;
            var test = Execute(Pure(model, "Calendar.Contains"), [0L, last, last - 1], true);
            Require(test == (edited ? new Outcome(null, "contract") : new Outcome(true)), "Wrong domain output.");
            return new { checks, proven, test };
        }

        var entries = package.Link(package.Exports, QuoteBindings());
        object Host(HostBinding binding, object[] inputs)
        {
            switch (binding.Contract.Name)
            {
                case "host.Authorize": return 1;
                case "host.Header": observedHeaders++; return 9;
                case "host.Publish": publications++; return 777;
                default: throw new InvalidOperationException("Unexpected host operation.");
            }
        }
        foreach (var route in package.Exports)
        {
            var runner = new EntryRunner(entries[route], Host);
            total += (int)runner.Run(package.Analyze(route).Inputs.IsEmpty ? [] : [100]);
        }
        Require(possibleHeaders == observedHeaders && observedHeaders == (edited ? 50 : 0) &&
            publications == 100 && total == (edited ? 10700 : 10500), "Wrong shared workload.");
        return new { checks, proven, possibleHeaders, observedHeaders, publications, total };
    }

    private static void Measure(string input, string output)
    {
        Format[] formats =
        [
            new("json", m => m.Package.Write(), b => new(EntryPackage.Read(b))),
            new("text", ModelText.Write, b => ModelText.Read(b)),
            new("compact", CompactModel.Write, b => CompactModel.Read(b))
        ];
        var rows = new List<object>();
        foreach (var name in new[] { "helper", "periods", "shared" })
        {
            var original = Load(Path.Combine(input, name + ".json"));
            var edit = Load(Path.Combine(input, name + "-edit.json"));
            Require(VerifyAgain(original).Package.Write().SequenceEqual(original.Package.Write()), "Verification mismatch.");
            var verify = Time(() => VerifyAgain(original));
            int slots = original.Package.Definitions.Sum(d => d.Plan.Steps.Length);
            Console.WriteLine(FormattableString.Invariant(
                $"{name} ({slots} slots)    verify {verify.Us:F2} µs {verify.AllocatedBytes} B"));
            var measurements = formats.Select(f => MeasureFormat(original, edit, f)).ToArray();
            rows.Add(new
            {
                name, slots, definitions = original.Package.Definitions.Length, exports = original.Package.Exports.Length,
                verify, measurements, edit = EditImpact(original, edit),
                before = Work(original, name, false), after = Work(edit, name, true)
            });
        }
        File.WriteAllBytes(output, JsonSerializer.SerializeToUtf8Bytes(new
        {
            framework = RuntimeInformation.FrameworkDescription, os = RuntimeInformation.OSDescription,
            architecture = RuntimeInformation.ProcessArchitecture.ToString(),
            tiered = Environment.GetEnvironmentVariable("DOTNET_TieredCompilation"),
            frequency = Stopwatch.Frequency, rows
        }, JsonSerializerOptions.Web));
    }
}
