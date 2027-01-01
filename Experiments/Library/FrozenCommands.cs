// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.MapExecution;

namespace Monad.Library;

internal static partial class FrozenCommands
{
    internal static int Run(string[] args)
    {
        var limits = PackageCommands.TakeLimits(ref args, out bool specified);
        using var stop = new CancellationTokenSource();
        void Cancel(object? sender, ConsoleCancelEventArgs e)
        {
            e.Cancel = !stop.IsCancellationRequested;
            stop.Cancel();
        }
        bool cancellable = args[0] is "freeze" or "frozen";
        if (cancellable) Console.CancelKeyPress += Cancel;
        try
        {
            return args switch
            {
                ["freeze", var source, var destination] => Build(source, destination, limits, stop.Token),
                ["frozen", var path, var pin, .. var options] when !specified => Read(path, pin, options, stop.Token),
                ["build-frozen", var path, var pin, var destination] when !specified => Deploy(path, pin, destination),
                ["explain-frozen", var path, var pin] when !specified => Deploy(path, pin, null),
                _ => throw new InvalidDataException("Expected give freeze, frozen, build-frozen or explain-frozen with the documented arguments.")
            };
        }
        catch (FrozenTableLimitException e) { throw new InvalidDataException(e.Message, e); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            Console.Error.WriteLine("Frozen operation canceled.");
            return 130;
        }
        finally { if (cancellable) Console.CancelKeyPress -= Cancel; }
    }

    private static int Build(string source, string destination, GiveConstantLimits limits, CancellationToken token)
    {
        var tree = GiveProject.LoadFrozen(source);
        int Report(ImmutableArray<Diagnostic> diagnostics)
        {
            foreach (var error in diagnostics) Console.Error.WriteLine(tree.SourceText.Format(error));
            return 1;
        }

        var output = new DirectoryInfo(destination);
        var parent = output.Parent ?? throw new IOException("An output subdirectory is required.");
        if (Path.Exists(output.FullName) || output.LinkTarget != null)
            throw new IOException("Choose a new directory for frozen output.");
        parent.Create();
        string stage = Path.Combine(parent.FullName, $".give-frozen-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stage);
        try
        {
            string file, pin;
            FrozenIndex index;
            byte[] program;
            using (var stream = File.Open(Path.Combine(stage, "table.gtb"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (DataCompiler.IsCollectionSource(tree))
                {
                    var result = DataCompiler.FreezeCollections(tree, stream, limits, cancellation: token);
                    if (!result.Diagnostics.IsEmpty) return Report(result.Diagnostics);
                    index = result.Index!;
                    file = "query.json";
                    program = result.Query!.Write();
                    pin = result.Query.Pin;
                }
                else
                {
                    var result = DataCompiler.FreezeGive(tree, stream, limits, cancellation: token);
                    if (!result.Diagnostics.IsEmpty) return Report(result.Diagnostics);
                    index = result.Index!;
                    file = "reader.json";
                    program = Encoding.UTF8.GetBytes(result.ReaderPlan!.Write());
                    pin = result.Reader!.Pin;
                }
            }
            File.WriteAllBytes(Path.Combine(stage, file), program);
            File.WriteAllText(Path.Combine(stage, "table.sha256"), index.Pin);
            token.ThrowIfCancellationRequested();
            Directory.Move(stage, output.FullName);
            Console.WriteLine(pin);
            return 0;
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
        }
    }

    private static int Read(string directory, string approvedPin, string[] options, CancellationToken token)
    {
        bool check = false;
        long? maxVisits = null;
        for (int i = 0; i < options.Length; i++)
        {
            if (!check && options[i] == "--checked") check = true;
            else if (maxVisits == null && options[i] == "--iteration-limit" && ++i < options.Length &&
                long.TryParse(options[i], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long visits))
                maxVisits = visits;
            else throw new InvalidDataException("Expected [--checked] [--iteration-limit N] with a nonnegative visit limit.");
        }
        var iterations = new IterationOptions(maxVisits);
        var files = new Deployment(directory, token);
        if (files.IsQuery)
        {
            var (query, table) = files.Query(approvedPin);
            var runner = new FrozenQueryRunner(query, table, approvedPin, token);
            return Serve(query.Inputs, check ? runner.RunChecked : runner.Run, iterations, token);
        }
        else
        {
            var (reader, table) = files.Reader(approvedPin);
            var runner = new FrozenRunner(reader, table, approvedPin);
            return Serve(reader.Inputs, check ? runner.RunChecked : runner.Run, iterations, token);
        }
    }

    private static (FrozenReader Reader, FrozenTable Table) Load(string directory, string approvedPin) =>
        new Deployment(directory, default).Reader(approvedPin);

    private static int Deploy(string directory, string approvedPin, string? destination)
    {
        if (destination != null && (Path.Exists(destination) || new DirectoryInfo(destination).LinkTarget != null))
            throw new IOException("Choose a new output directory.");
        var (reader, table) = Load(directory, approvedPin);
        var program = NumericTarget.FrozenProgram.Bind(reader, table, approvedPin);
        var plan = program.Plan;
        var leaves = program.Arguments;
        var image = Cil.EmitFrozen(program);
        var wasm = NumericWasm.EmitFrozen(program);
        static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
        // The numeric calling convention sees dynamic arguments only. Keep
        // the authenticated input to the compiler distinct from that ABI.
        var api = new
        {
            schema = NumericTarget.Version(plan), assembly = "GiveNumeric", type = "Give.Generated.Numeric",
            method = "Run", wasmExport = "run",
            input = leaves.Length switch
            {
                0 => null,
                1 => leaves[0],
                _ => "record.FrozenArguments." + string.Join('.', leaves.Select((type, i) => $"a{i}.{type}"))
            },
            leaves, output = plan.Output, planSha256 = Hash(Encoding.UTF8.GetBytes(plan.Write())),
            readerSha256 = reader.Pin, tableSha256 = table.Index.Pin,
            assemblySha256 = Hash(image), wasmSha256 = Hash(wasm)
        };
        if (destination == null)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                schema = "give.lowering.v1", strategy = "checked-numeric",
                reason = "Approved frozen reader with numeric arguments and immutable data",
                targets = new[] { "cil", "wasm" }, api, assemblyBytes = image.Length,
                wasmBytes = wasm.Length, numeric = NumericTarget.Describe(plan, program)
            }, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        Program.Publish(destination, "GiveNumeric", image, null, JsonSerializer.SerializeToUtf8Bytes(api), null, wasm);
        Console.WriteLine("Built GiveNumeric.dll and GiveNumeric.wasm");
        return 0;
    }

    private static int Serve(ImmutableArray<string> types, Func<object[], CancellationToken, IterationOptions, object> run,
        IterationOptions iterations, CancellationToken token)
    {
        var json = new JsonSerializerOptions { MaxDepth = ScalarJson.MaxDepth + 2 };
        using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false, true), false);
        foreach (string line in Rows(input, token))
        {
            token.ThrowIfCancellationRequested();
            object[] values;
            try
            {
                using var row = JsonDocument.Parse(line);
                if (row.RootElement.ValueKind != JsonValueKind.Array || row.RootElement.GetArrayLength() != types.Length)
                    throw new InvalidDataException($"Expected a JSON array of {types.Length} arguments.");
                values = [.. types.Select((t, i) => ScalarJson.ReadValue(row.RootElement[i], t))];
            }
            catch (Exception error) when (error is InvalidDataException or InvalidOperationException or
                FormatException or ArgumentException or OverflowException or JsonException)
            {
                Console.WriteLine("{\"ok\":false,\"error\":\"InvalidRequest\"}");
                continue;
            }
            try
            {
                object value = run(values, token, iterations);
                Console.WriteLine(JsonSerializer.Serialize(new { ok = true, value = ScalarJson.Publish(value) }, json));
            }
            catch (IterationLimitException)
            {
                Console.WriteLine("{\"ok\":false,\"error\":\"IterationLimit\"}");
            }
            catch (Exception error) when (ScalarRunner.Classify(error) is { } failure)
            {
                Console.WriteLine(JsonSerializer.Serialize(new { ok = false, error = failure.ToString() }));
            }
        }
        return 0;
    }

    private static IEnumerable<string> Rows(TextReader input, CancellationToken token)
    {
        var line = new StringBuilder();
        var buffer = new char[4096];
        while (true)
        {
            // A redirected console may block even after the token is canceled.
            int count = input.ReadAsync(buffer.AsMemory(), token).AsTask().WaitAsync(token).GetAwaiter().GetResult();
            if (count == 0) break;
            for (int i = 0; i < count; i++)
            {
                if (buffer[i] == '\n')
                {
                    yield return line.ToString();
                    line.Clear();
                    continue;
                }
                if (line.Length >= 65536) throw new InvalidDataException("Expected at most 65536 UTF-16 units per request.");
                line.Append(buffer[i]);
            }
        }
        if (line.Length > 0) yield return line.ToString();
    }
}
