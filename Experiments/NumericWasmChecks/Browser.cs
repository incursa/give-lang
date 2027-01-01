// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.Library;
using Monad.MapExecution;

internal static partial class TypedChecks
{
    // Read the same application units as the self-hosting driver. Compile
    // from a separate checkout without importing its test code or outputs.
    internal static byte[] CompileBrowser(string root)
    {
        const string home = "Experiments/SelfHosting/";
        const string compiler = home + "WasmCompiler/";
        string[] paths = [
            "examples/collections/Stack.gv", "Experiments/TypesBcl/ScalarText/Positions.gv",
            home + "Lexer.gv", home + "Assemble.gv", home + "Parser.gv",
            compiler + "Digit.gv", compiler + "Wasm.gv", compiler + "Compiler.gv", compiler + "Browser.gv"
        ];
        var encoding = new System.Text.UTF8Encoding(false, true);
        var sources = paths.Select(file => new SourceText(File.ReadAllText(Path.Combine(root, file), encoding), file));
        var package = new GivePackage([.. sources], entries: ["Browser.main", "Playground.ErrorOffset"]).Model;
        return EmitBrowserCompiler(package);
    }

    // Match the cancellable worker built by WasmCompiler/BrowserTarget.cs.
    // Counting all allocations, including collectible lexer frames, exhausts
    // the ordinary entry budget while scanning long edits.
    internal static byte[] EmitBrowserCompiler(EntryPackage package) =>
        BrowserWasm.EmitStandalone(package, "Browser.main", "Playground.ErrorOffset",
            diagnosticBytes: null, limitFrames: false);

    // Compare an independently packaged Give compiler with the same reopened
    // model used to emit the browser module. Only the tests run this engine.
    internal static void BrowserReference(EntryPackage package, string entry)
    {
        var runner = new EntryRunner(package.Link([entry], [])[entry],
            (_, _) => throw new Exception("Unexpected host operation."));
        foreach (string source in JsonSerializer.Deserialize<string[]>(Console.OpenStandardInput())!)
        {
            int status = 0;
            object? value = null;
            try { value = runner.RunChecked([source]); }
            catch (Exception e) when (ScalarRunner.Classify(e) is { } failure) { status = (int)failure + 1; }
            Console.WriteLine(JsonSerializer.Serialize(new { status, value }));
        }
    }
}
