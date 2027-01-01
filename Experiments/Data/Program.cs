// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Monad.Compiler;

namespace Monad.Data;

internal static class Program
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter<TextKind>(JsonNamingPolicy.CamelCase) }
    };

    private const string Usage = """
        Monad.Data test
        Monad.Data check FILE.msf | build FILE.msf DIR
        Monad.Data run FILE.msf [--rate TEXT] [--delay MS] [--demand deferred|prefetch|eager] [--fail] [--json]
        Monad.Data inspect FILE.msf [--rate TEXT] [--delay MS] [--demand deferred|prefetch|eager] [--fail]
        """;

    private static string ReadInput()
    {
        using var stream = Console.OpenStandardInput();
        // Even the longest valid UTF-8 sequence uses at most 3 bytes per UTF-16 unit.
        var buffer = new byte[3 * TextCatalog.MaxUnits + 1];
        int count = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        if (count == buffer.Length) throw new InvalidDataException("Source input exceeds the text limit.");
        return Utf8.GetString(buffer, 0, count);
    }

    private static async Task<int> Main(string[] args)
    {
        try
        {
            if (args is ["test"])
            {
                OperationTests.Test();
                EmitTests.Test();
                await GraphTests.Test();
                Console.WriteLine("PASS typed operations, CIL and Wasm, concurrent postage and serial deletion control");
                return 0;
            }
            if (args is not (["check", _] or ["build", _, _] or ["run" or "inspect", _, ..]))
                throw new ArgumentException(Usage);
            string source = File.ReadAllText(args[1], Utf8);
            var tree = SyntaxTree.ParseText(source, args[1]);
            var analysis = DataCompiler.Analyze(tree);
            if (analysis.Graph is not { } graph || !analysis.Diagnostics.IsEmpty)
            {
                foreach (var diagnostic in analysis.Diagnostics.Take(100))
                    Console.Error.WriteLine(tree.SourceText.Format(diagnostic));
                return 1;
            }
            DataVerifier.Verify(graph);
            if (args[0] == "check") return 0;
            if (args[0] == "build")
            {
                var module = Emit.Wasm(graph);
                var package = JsonSerializer.SerializeToUtf8Bytes(new { source, graph }, Json);
                Directory.CreateDirectory(args[2]);
                File.WriteAllBytes(Path.Combine(args[2], "app.wasm"), module);
                File.WriteAllBytes(Path.Combine(args[2], "app.json"), package);
                return 0;
            }

            var flags = new HashSet<string>(StringComparer.Ordinal);
            int delay = 900;
            string rate = "13";
            var mode = DemandMode.Deferred;
            for (int i = 2; i < args.Length; i++)
            {
                var option = args[i];
                if (!flags.Add(option)) throw new ArgumentException($"Duplicate option {option}.");
                switch (option)
                {
                    case "--rate" when i + 1 < args.Length: rate = args[++i]; break;
                    case "--delay" when i + 1 < args.Length:
                        if (!int.TryParse(args[++i], NumberStyles.None, CultureInfo.InvariantCulture, out delay)
                            || delay > 60000) throw new ArgumentException("Expected 0 to 60000 milliseconds.");
                        break;
                    case "--demand" when i + 1 < args.Length:
                        mode = DemandPolicy.Parse(args[++i]);
                        break;
                    case "--fail": break;
                    case "--json" when args[0] == "run": break;
                    default: throw new ArgumentException(Usage);
                }
            }

            async Task<string> Supplier(string resource, CancellationToken stop)
            {
                await Task.Delay(delay, stop).ConfigureAwait(false);
                if (flags.Contains("--fail")) throw new InvalidDataException($"Read failed for {resource}.");
                return rate;
            }

            List<DataExplanation>? explanations = args[0] == "inspect" ? [] : null;
            var report = await DataRuntime.RunCore(graph, ReadInput(), Supplier, null, mode, explanations);
            using var output = Console.OpenStandardOutput();
            if (args[0] == "inspect") JsonSerializer.Serialize(output, new
            {
                source, graph, report, demand = mode.ToString().ToLowerInvariant(),
                explanations
            }, Json);
            else if (flags.Contains("--json")) JsonSerializer.Serialize(output, report, Json);
            else if (report.Success) output.Write(Utf8.GetBytes(report.Result!));
            else foreach (var item in report.Events.Where(e => e.Kind == "failed"))
                Console.Error.WriteLine($"Slot {item.Id}: {item.Error}");
            return report.Success ? 0 : 2;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException
                                   or ArgumentException or FormatException or OverflowException)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }
}
