// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Json;
using Monad.MapExecution;

internal static class Program
{
    private const string Pilot = "../SyntaxGeneration/";
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static void Save(string path, byte[] data)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        stream.Write(data);
    }

    internal static void SaveJson<T>(string path, T value) => Save(path, JsonSerializer.SerializeToUtf8Bytes(value, Json));

    private static string[] Sources(string syntax) =>
        ["../../examples/collections/Stack.gv", Pilot + "Policy.gv", syntax,
            Pilot + "Observe.gv", Pilot + "Consumer.gv", Pilot + "Documents.gv", "BrowserSource.gv", "Declarations.gv",
            "Applications.gv", "Locations.gv"];

    private static readonly string[] Entries =
        ["Pilot.BrowserSource", "Pilot.BrowserPreview", "Pilot.BrowserOccurrence", "Pilot.BrowserEdit"];

    private static readonly string[] Schema = [Pilot + "Schema.gv", Pilot + "DocumentShapes.gv",
        Pilot + "Generator.gv", Pilot + "Machinery.gv", Pilot + "SchemaCases.gv", "BrowserShapes.gv"];
    private static readonly string[] Generation = ["Generation.BrowserLibrary", "Generation.BrowserDiagnostic"];

    private static string GenerateLibrary(string output)
    {
        var generator = new Seed(Schema, Generation);
        var issue = generator.Compare("Generation.BrowserDiagnostic", 0);
        if (issue != "") throw new InvalidDataException(issue);
        var library = generator.Compare("Generation.BrowserLibrary", 0);
        if (library == "") throw new InvalidDataException("Empty syntax library.");
        Directory.CreateDirectory(output);
        var syntax = Path.Combine(output, "Syntax.gv");
        Save(syntax, Utf8.GetBytes(library));
        return syntax;
    }

    private static string[] CompilerSources(string root)
    {
        var host = Path.Combine(root, "Experiments/SelfHosting");
        var wasm = Path.Combine(host, "WasmCompiler");
        return [Path.Combine(root, "examples/collections/Stack.gv"),
            Path.Combine(root, "Experiments/TypesBcl/ScalarText/Positions.gv"),
            Path.Combine(host, "Lexer.gv"), Path.Combine(host, "Assemble.gv"), Path.Combine(host, "Parser.gv"),
            Path.Combine(host, "Frontend.gv"), Path.Combine(wasm, "Digit.gv"), Path.Combine(wasm, "Wasm.gv"),
            Path.Combine(wasm, "Compiler.gv"), Path.Combine(wasm, "Browser.gv")];
    }

    private static int Main(string[] args)
    {
        try
        {
            string? filter = null;
            if (args is ["check", .., "--filter", var selection])
            {
                if (selection is not ("base" or "records" or "applications"))
                    throw new ArgumentException("Choose base, records or applications.");
                filter = selection;
                args = args[..^2];
            }
            if (args is not (["check", _] or ["check", _, _] or ["generate", _, _] or ["wasm", _]))
                throw new ArgumentException("Use check OUTPUT [COMPILER_ROOT] [--filter GROUP], generate OUTPUT STEPS or wasm OUTPUT.");
            string output = args[1];
            if (Path.Exists(output)) throw new IOException("Choose a new output directory.");
            if (args[0] == "wasm")
            {
#if BROWSER_WASM
                Modules.Emit(output, Sources(GenerateLibrary(output)), Entries);
                Modules.Emit(output, Schema, Generation);
                File.Copy("syntax.mjs", Path.Combine(output, "syntax.mjs"));
                return 0;
#else
                throw new InvalidOperationException("Build with -p:BrowserBackend=PATH to enable Wasm output.");
#endif
            }
            var seed = new Seed(Sources(GenerateLibrary(output)), Entries);
            if (args[0] == "generate")
            {
                var source = seed.Compare("Pilot.BrowserSource", args[2]);
                var preview = Observation.Read(seed.Compare("Pilot.BrowserPreview", args[2]));
                if (preview.Text != source) throw new InvalidDataException("Source and location map disagree.");
                SaveJson(Path.Combine(output, "Sample.json"), preview);
                Save(Path.Combine(output, "Sample.gv"), Utf8.GetBytes(source));
                Console.WriteLine(source);
                return 0;
            }
            var browser = args.Length == 3
                ? new Seed(CompilerSources(args[2]), "Browser.main", "Playground.ErrorOffset", "Playground.DiagnosticBytes",
                    "Frontend.Lex", "Frontend.main")
                : null;
            new Checks(seed, output, browser).Run(filter);
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error is ContractException ? "Invalid or incomplete construction." : error.Message);
            return 1;
        }
    }
}
