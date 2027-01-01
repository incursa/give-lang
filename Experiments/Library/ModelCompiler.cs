// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text.Json;
using Monad.Computation;
using Monad.MapExecution;

namespace Monad.Library;

// Both source and file commands arrive here with a document. No path,
// syntax tree, approval or library resolver is needed to lower the model.
internal static class ModelCompiler
{
    internal const string Choices = "cil|aot|wasm|cil,wasm";
    internal const string Usage = "give compile-plan --target " + Choices + " PLAN.json NEW_DIRECTORY";
    internal static bool IsTarget(string value) => value is "cil" or "aot" or "wasm" or "cil,wasm";

    internal static byte[] Read(string path)
    {
        using var input = File.OpenRead(path);
        if (input.Length > Math.Max(ScalarPlan.MaxBytes, EntryPackage.MaxBytes))
            throw new InvalidDataException("Oversize plan document.");
        byte[] bytes = new byte[input.Length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1) throw new InvalidDataException("Plan changed while reading.");
        return bytes;
    }

    private static string Schema(byte[] bytes)
    {
        var root = JsonElement.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schema", out var field) ||
            field.ValueKind != JsonValueKind.String)
            throw new InvalidDataException("Expected a Give plan with a schema.");
        var format = field.GetString()!;
        if (format.StartsWith("give.transform.", StringComparison.Ordinal))
            throw new InvalidDataException("Retained transforms require give run-plan. Numeric CIL and Wasm require scalar plans.");
        if (format.StartsWith("give.entries.", StringComparison.Ordinal) && !EntryPackage.IsSupportedSchema(format))
            throw new InvalidDataException($"Unsupported entry package version. Expected {EntryPackage.SupportedSchemas}.");
        return format;
    }

    private const string NeedsHost = "Entry packages require a host. Only a closed Console main can be compiled. " +
        "Use give inspect-effects PACKAGE.json ENTRY to see the required operations. " +
        "For local int to int entries that are pure or use one table provider, start with " +
        "give inspect --package --entry ENTRY and supply the source, pins and table.";

    // These are established export contracts. Inspection and explicit
    // publication share both the emitter and the exact manifest bytes.
    private sealed record Images(string Name, byte[] Dll, byte[] Api, byte[]? Runtime = null, byte[]? Wasm = null);

    private static Images Pair(ScalarPlan plan, byte[] bytes)
    {
        // Both backends use the same checked numeric capability predicate.
        // No file is staged until both complete.
        NumericTarget.Validate(plan);
        var dll = Cil.EmitNumeric(plan);
        var wasm = NumericWasm.Emit(plan);
        byte[] manifest = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = NumericTarget.Version(plan), assembly = "GiveNumeric", type = "Give.Generated.Numeric",
            method = "Run", wasmExport = "run", input = plan.Input, leaves = NumericTarget.Inputs(plan),
            output = plan.Output, planSha256 = ReplayFiles.Hash(bytes), assemblySha256 = ReplayFiles.Hash(dll),
            wasmSha256 = ReplayFiles.Hash(wasm)
        });
        return new("GiveNumeric", dll, manifest, Wasm: wasm);
    }

    private static Images Pipeline(string schema, byte[] bytes)
    {
        var (name, dll) = schema is SegmentPlan.Schema or SegmentPlan.SchemaV2
            ? ("SegmentPipeline", Cil.EmitSegments(SegmentPlan.Read(bytes)))
            : ("RecordPipeline", Cil.EmitPipeline(PipelinePlan.Read(bytes)));
        var runtime = File.ReadAllBytes(typeof(Monad.Runtime.Library).Assembly.Location);
        var api = DescribeLibrary(name, bytes, dll, runtime);
        return new(name, dll, api, runtime);
    }

    internal static byte[] DescribeLibrary(string name, byte[] bytes, byte[] dll, byte[] runtime) =>
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            assembly = name, type = $"Monad.Generated.{name}", method = "Run",
            planSha256 = ReplayFiles.Hash(bytes), assemblySha256 = ReplayFiles.Hash(dll),
            runtimeSha256 = ReplayFiles.Hash(runtime)
        }, Program.Json);

    internal static string Explain(byte[] bytes)
    {
        var schema = Schema(bytes);
        if (EntryPackage.IsSupportedSchema(schema)) throw new InvalidDataException(NeedsHost);
        if (schema.StartsWith("give.scalar.", StringComparison.Ordinal))
        {
            var plan = ScalarPlan.Read(bytes);
            var pair = Pair(plan, bytes);
            return JsonSerializer.Serialize(new
            {
                schema = "give.lowering.v1", strategy = "checked-numeric",
                reason = "Verified numeric scalar plan with a fixed-width result",
                targets = new[] { "cil", "wasm" }, api = JsonElement.Parse(pair.Api),
                assemblyBytes = pair.Dll.Length, wasmBytes = pair.Wasm!.Length,
                numeric = NumericTarget.Describe(plan)
            }, Program.Json);
        }
        var pipeline = Pipeline(schema, bytes);
        bool segments = pipeline.Name == "SegmentPipeline";
        return JsonSerializer.Serialize(new
        {
            schema = "give.lowering.v1", strategy = segments ? "segment-pipeline" : "record-pipeline",
            reason = segments ? "Generated rules bound to the runtime segment reader" :
                "Generated record loop using the runtime cursor and declared host bindings",
            targets = new[] { "cil" }, api = JsonElement.Parse(pipeline.Api), assemblyBytes = pipeline.Dll.Length
        }, Program.Json);
    }

    internal static void Write(string target, byte[] bytes, string destination, Action<string>? link = null,
        bool wasi = false, Duplex.DuplexProfile? duplex = null)
    {
        if (!IsTarget(target)) throw new InvalidDataException("Choose a compilation target. " + Usage);
        string output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        string? parent = Path.GetDirectoryName(output);
        if (parent == null || !Directory.Exists(parent) || Path.Exists(output))
            throw new InvalidDataException("MS5299: Choose a new directory inside an existing folder.");
        var schema = Schema(bytes);
        bool scalar = schema.StartsWith("give.scalar.", StringComparison.Ordinal);
        bool entry = EntryPackage.IsSupportedSchema(schema);
        if (duplex != null)
        {
            if (!entry || wasi || target == "cil,wasm")
                throw new InvalidDataException("The duplex profile requires an entry package and one of cil, aot or wasm without --wasi.");
            var lowered = duplex.Lower(EntryPackage.Read(bytes));
            Stage(output, staging => Duplex.DuplexProfile.Write(lowered, target, staging, ReplayFiles.Hash(bytes)));
            return;
        }
        if (wasi && (target != "wasm" || !entry))
            throw new InvalidDataException("WASI requires --target wasm and a closed Console main.");
        if (target == "cil,wasm" && !scalar)
            throw new InvalidDataException((entry ? NeedsHost + " " : "") +
                "The cil,wasm pair requires a numeric scalar plan. Choose cil for a record or segment pipeline.");

        if (!scalar && !entry)
        {
            if (target != "cil")
                throw new InvalidDataException("Record and segment pipelines support cil only.");
            Publish(Pipeline(schema, bytes), output);
            return;
        }

        byte[] image;
        string file, program;
        string? input;
        string result;
        if (entry)
        {
            var package = EntryPackage.Read(bytes);
            try { input = ConsoleHost.Link(package).Linked.Entry.Inputs.SingleOrDefault(); }
            catch (InvalidDataException error)
            {
                throw new InvalidDataException($"{NeedsHost} {error.Message}", error);
            }
            if (wasi)
            {
                Stage(output, stage => ConsoleWasi.Write(package, stage));
                return;
            }
            result = "int";
            program = "console";
            file = target == "wasm" ? "GiveConsole.wasm" : "GiveConsole.dll";
            image = target == "wasm" ? ConsoleWasm.Emit(package) : Cil.EmitConsole(package);
        }
        else
        {
            var plan = ScalarPlan.Read(bytes);
            if (target == "cil,wasm")
            {
                Publish(Pair(plan, bytes), output);
                return;
            }
            if (target == "aot" && plan is not { Input: "int", Output: "int" })
                throw new InvalidDataException("The Native AOT numeric host requires int main(int).");
            input = plan.Input;
            result = plan.Output;
            program = "numeric";
            file = target == "wasm" ? "GiveNumeric.wasm" : "GiveNumeric.dll";
            image = target == "wasm" ? NumericWasm.Emit(plan) : Cil.EmitNumeric(plan);
        }

        if (target == "aot" && link == null)
            throw new InvalidDataException("Use give compile-plan --target aot with the SDK or Native AOT kit.");
        Stage(output, staging =>
        {
            string work = target == "aot" ? Directory.CreateDirectory(Path.Combine(staging, "link")).FullName : staging;
            File.WriteAllBytes(Path.Combine(work, file), image);
            if (program == "console" && target == "wasm")
            {
                using var host = typeof(ModelCompiler).Assembly.GetManifestResourceStream("GiveConsole.mjs")
                    ?? throw new InvalidOperationException("Missing Console host.");
                using var fileStream = File.Create(Path.Combine(work, "GiveConsole.mjs"));
                host.CopyTo(fileStream);
            }
            else if (program == "console")
            {
                var assembly = typeof(Monad.Runtime.ConsoleProgram).Assembly;
                File.Copy(assembly.Location, Path.Combine(work, "Monad.Runtime.dll"));
                File.WriteAllText(Path.Combine(work, "GiveConsole.runtimeconfig.json"),
                    """{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}""");
            }
            if (target == "aot")
            {
                link!(work);
                file = "GiveApp";
                File.Move(Path.Combine(work, "app"), Path.Combine(staging, file));
                Directory.Delete(work, recursive: true);
            }
            using var stream = File.OpenRead(Path.Combine(staging, file));
            var api = new
            {
                schema = "give.compilation.v1", target, program, file, input, output = result,
                planSha256 = ReplayFiles.Hash(bytes),
                imageSha256 = Convert.ToHexStringLower(SHA256.HashData(stream)),
                cilSha256 = target == "wasm" ? null : ReplayFiles.Hash(image)
            };
            File.WriteAllBytes(Path.Combine(staging, "api.json"), JsonSerializer.SerializeToUtf8Bytes(api));
        });
    }

    private static void Publish(Images product, string destination) => Stage(destination, stage =>
    {
        File.WriteAllBytes(Path.Combine(stage, product.Name + ".dll"), product.Dll);
        if (product.Runtime != null) File.WriteAllBytes(Path.Combine(stage, "Monad.Runtime.dll"), product.Runtime);
        if (product.Wasm != null) File.WriteAllBytes(Path.Combine(stage, product.Name + ".wasm"), product.Wasm);
        File.WriteAllBytes(Path.Combine(stage, "api.json"), product.Api);
    });

    private static void Stage(string output, Action<string> write)
    {
        string staging = Path.Combine(Path.GetDirectoryName(output)!, ".give-compile-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            write(staging);
            Directory.Move(staging, output);
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }
}
