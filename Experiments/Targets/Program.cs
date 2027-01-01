// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using Monad.Compiler;

namespace Monad.Targets;

internal sealed record Kernel(EmitResult Emission, int Index)
{
    public Flow Graph => Emission.Graph!;
    public int Original => Index < 0 ? 0 : Graph.Nodes[Index].Value!.Value;

    public static Kernel Compile(string text, string? input)
    {
        var tree = SyntaxTree.ParseText(text);
        var result = new Compilation(tree).Emit();
        if (!result.Success) throw new InvalidDataException(tree.SourceText.Format(result.Diagnostics[0]));
        var graph = result.Graph!;
        Verifier.Verify(graph);
        if (graph.Nodes.Length is < 1 or > 256 || graph.Outputs.Count != 1 || !graph.Outputs.ContainsKey("result"))
            throw new InvalidDataException("Expected 1 to 256 nodes and one output named result.");
        foreach (var n in graph.Nodes)
        {
            if (n.Op is not ("const" or "copy" or "add") || n.Guards.Length + n.Success.Length + n.Order.Length != 0)
                throw new InvalidDataException($"Cannot emit {n.Id} ({n.Op}). Only pure, unguarded arithmetic without waits is supported.");
        }
        if (input is null) return new(result, -1);
        int index = Array.FindIndex(graph.Nodes, n => n.Id == $"main/{input}" && n.Op == "const");
        if (index < 0 || !result.Source!.Functions.Single(f => f.Name == "main").Body.Any(s => s.Id == input && s.Op == "const"))
            throw new InvalidDataException("Select a literal binding directly in main.");
        return new(result, index);
    }

    // Re-evaluate source with the same single parameter substitution as the target.
    public int Expected(int input)
    {
        var source = Emission.Source!;
        if (Index >= 0)
        {
            string id = Graph.Nodes[Index].Id["main/".Length..];
            source = new(source.Functions.Select(f => f.Name != "main" ? f : f with
            {
                Body = f.Body.Select(step => step.Id == id ? step with { Value = input } : step).ToArray()
            }).ToArray());
        }
        var result = Reference.Evaluate(source, []);
        if (result.Failures.Length != 0 || result.Effects.Length != 0)
            throw new InvalidDataException("Unexpected reference effects or failure.");
        return result.Values["result"];
    }

    public static Func<int, int> Load(byte[] cil) =>
        Assembly.Load(cil).GetType("Monad.Generated.Program", true)!.GetMethod("Evaluate")!.CreateDelegate<Func<int, int>>();

    public void Export(string directory)
    {
        var cil = CilEmitter.Emit(Graph, Index);
        var wasm = WasmEmitter.Emit(Graph, Index);
        string llvm = LlvmEmitter.Emit(Graph, Index);
        int result = Expected(Original);
        if (Load(cil)(Original) != result) throw new InvalidDataException("CIL result disagrees with reference.");
        Directory.CreateDirectory(directory);
        string FileName(string suffix) => Path.Combine(directory, "kernel." + suffix);
        File.WriteAllBytes(FileName("dll"), cil);
        File.WriteAllBytes(FileName("wasm"), wasm);
        File.WriteAllText(FileName("ll"), llvm);
        File.WriteAllText(FileName("json"), Format.Json(new
        {
            input = Index < 0 ? null : Graph.Nodes[Index].Id, original = Original, result,
            nodes = Graph.Nodes.Select(n => new { n.Id, n.Op, n.Inputs, n.Value, span = Emission.Locations[n.Location] }),
            Graph.Outputs
        }));
        Console.WriteLine($"Wrote CIL, Wasm, LLVM IR and pre-optimization graph in {directory}. Reference and CIL returned {result}.");
    }
}

internal static class Program
{
    public static int Main(string[] args)
    {
        try
        {
            switch (args)
            {
                case ["emit", var file, var directory, .. var rest] when rest.Length <= 1:
                    Kernel.Compile(File.ReadAllText(file), rest.SingleOrDefault()).Export(directory);
                    break;
                case ["choice", var source, var output]:
                    ChoiceKernel.Compile(File.ReadAllText(source)).Export(output);
                    break;
                case ["demo", var destination]:
                    BrowserDemo.Write(destination);
                    break;
                case ["test"]:
                    Differential.Test();
                    ChoiceChecks.Test();
                    break;
                default:
                    throw new ArgumentException("Use test, choice SOURCE.msf DIRECTORY, demo OUTPUT.html or emit SOURCE.msf DIRECTORY [MAIN_LITERAL_NAME] from repository root.");
            }
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }
}
