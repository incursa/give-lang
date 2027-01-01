// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Json;
using Monad.Compiler;

namespace Monad.Text;

internal static class Program
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static string Input()
    {
        // Three UTF-8 bytes per UTF-16 unit suffice even for supplementary characters.
        using var stream = Console.OpenStandardInput();
        var bytes = new byte[3 * TextCatalog.MaxUnits + 1];
        int count = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        if (count == bytes.Length) throw new InvalidDataException("Text input exceeds the profile limit.");
        return Utf8.GetString(bytes, 0, count);
    }

    private static int Main(string[] args)
    {
        try
        {
            if (args is ["test"])
            {
                LibraryTests.Test();
                BackendTests.Test();
                Console.WriteLine("PASS text library, plan verification, CIL and Wasm emission");
                return 0;
            }
            if (args is not (["run", _] or ["build", _, _] or ["check", _]))
                throw new ArgumentException("Usage: Monad.Text run FILE.msf | build FILE.msf DIR | check FILE.msf | test");
            var source = File.ReadAllText(args[1], Utf8);
            var tree = SyntaxTree.ParseText(source, args[1]);
            var analysis = TextCompiler.Analyze(tree);
            if (analysis.Plan is not { } plan || !analysis.Diagnostics.IsEmpty)
            {
                foreach (var diagnostic in analysis.Diagnostics.Take(100))
                    Console.Error.WriteLine(tree.SourceText.Format(diagnostic));
                return 1;
            }
            if (args[0] == "check") return 0;
            if (args[0] == "run")
            {
                string result = Emit.Cil(plan)(Input());
                Console.OpenStandardOutput().Write(Utf8.GetBytes(result));
                return 0;
            }
            var module = Emit.Wasm(plan);
            var data = JsonSerializer.Serialize(new { source, plan.Steps, plan.Result }, Json);
            Directory.CreateDirectory(args[2]);
            File.WriteAllBytes(Path.Combine(args[2], "app.wasm"), module);
            File.WriteAllText(Path.Combine(args[2], "app.json"), data, Utf8);
            return 0;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                                      or ArgumentException or FormatException or OverflowException)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }
}
