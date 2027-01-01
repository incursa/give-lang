// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// The parent project includes all nested .cs files by default.
#if RECORDS_OPTIONALS
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.Library;
using Monad.MapExecution;

internal static class Reference
{
    private const string MainEntry = "Trial.main";
    private const string Emitter = "Browser.main";
    private const string Diagnostic = "Playground.ErrorOffset";

    private sealed record Input(string Name, string Source, int[][] Inputs);
    private sealed record Result(int Status, int Value);

    private static EntryRunner Runner(EntryPackage model, string entry) =>
        new(model.Link([entry], [])[entry], (_, _) => throw new InvalidOperationException("Unexpected host call"));

    private static EntryPackage Compiler()
    {
        const string folder = "Experiments/SelfHosting/";
        const string compiler = folder + "WasmCompiler/";
        string[] files = [
            "examples/collections/Stack.gv", "Experiments/TypesBcl/ScalarText/Positions.gv",
            folder + "Lexer.gv", folder + "Assemble.gv", folder + "Parser.gv",
            compiler + "Digit.gv", compiler + "Wasm.gv", compiler + "Compiler.gv", compiler + "Browser.gv"
        ];
        var package = new GivePackage([.. files.Select(path => new SourceText(File.ReadAllText(path), path))],
            entries: [Emitter, Diagnostic]).Model;
        var document = package.Write();
        Console.Error.WriteLine($"Give compiler package has {package.Definitions.Length} definitions, {document.Length} bytes");
        return EntryPackage.Read(document);
    }

    private static Result Execute(EntryRunner runner, int[] arguments, bool prepared)
    {
        object[] input = [.. arguments.Cast<object>()];
        try { return new(0, (int)(prepared ? runner.Run(input) : runner.RunChecked(input))); }
        catch (Exception error) when (ScalarRunner.Classify(error) is { } failure)
        {
            return new((int)failure + 1, 0);
        }
    }

    private static object Observe(Input test)
    {
        EntryPackage model;
        try { model = new GivePackage([new SourceText(test.Source, "Trial.gv")], entries: [MainEntry]).Model; }
        catch (InvalidDataException error)
        {
            return new { test.Name, Diagnostic = error.Message.Split('\n')[0].TrimEnd() };
        }

        var runner = Runner(model, MainEntry);
        List<Result> observations = [];
        foreach (var row in test.Inputs)
        {
            var result = Execute(runner, row, false);
            if (result != Execute(runner, row, true))
                throw new InvalidDataException($"{test.Name} disagrees in prepared execution for [{string.Join(",", row)}]");
            observations.Add(result);
        }
        return new { test.Name, Calls = observations };
    }

    private static IEnumerable<object> Managed(EntryPackage compiler, Input[] cases)
    {
        var emit = Runner(compiler, Emitter);
        var diagnose = Runner(compiler, Diagnostic);
        foreach (var test in cases)
        {
            var image = (byte[])emit.Run([test.Source]);
            int offset = (int)diagnose.Run([test.Source]);
            if (!image.SequenceEqual((byte[])emit.RunChecked([test.Source])) ||
                offset != (int)diagnose.RunChecked([test.Source]))
                throw new InvalidDataException($"{test.Name} differs between checked and prepared Give emission");
            yield return new { test.Name, Image = image, Offset = offset };
        }
    }

    public static void Main(string[] args)
    {
        if (args is ["compiler", var destination])
        {
            var model = Compiler();
            File.WriteAllBytes(destination, BrowserWasm.EmitStandalone(model, Emitter, Diagnostic));
            return;
        }

        var json = JsonSerializerOptions.Web;
        var cases = JsonSerializer.Deserialize<Input[]>(Console.OpenStandardInput(), json)
            ?? throw new InvalidDataException("Missing comparison inputs");
        if (args is ["reference"])
            Console.WriteLine(JsonSerializer.Serialize(cases.Select(Observe), json));
        else if (args is ["managed", var path])
        {
            var model = Compiler();
            File.WriteAllBytes(path, BrowserWasm.EmitStandalone(model, Emitter, Diagnostic));
            Console.WriteLine(JsonSerializer.Serialize(Managed(model, cases), json));
        }
        else throw new ArgumentException("Expected compiler <path>, managed <path> or reference");
    }
}
#endif
