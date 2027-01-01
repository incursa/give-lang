// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

namespace Monad.Library;

internal static class ModuleCommands
{
    internal static int Run(string[] args, GiveTextMode textMode, bool checkOnly = false)
    {
        var limits = PackageCommands.TakeLimits(ref args, out _);
        var pins = new List<(string Path, string Pin)>();
        int index = 1;
        while (index < args.Length && args[index] == "--module")
        {
            if (index + 2 >= args.Length || pins.Count >= 62)
                throw new InvalidDataException("Expected up to 62 dependencies as --module FILE SHA256.");
            pins.Add((args[index + 1], args[index + 2]));
            index += 3;
        }
        if (pins.Count != 0)
        {
            if (textMode != GiveTextMode.Inline)
                throw new InvalidDataException("Pinned dependencies require current Give.");
            args = [args[0], .. args[index..]];
        }
        IEnumerable<(ReadOnlyMemory<byte>, string)> Documents() =>
            pins.Select(item => ((ReadOnlyMemory<byte>)ReadBytes(item.Path), item.Pin));
        if (args is ["pack", var name, var library, .. var more])
        {
            if (more.Length > 63) throw new InvalidDataException("At most 64 module files.");
            var first = Load(library);
            var rest = more.Select(Load).ToArray();
            if (textMode != GiveTextMode.Inline && (first.Root.RequiresRecordSyntax ||
                rest.Any(file => file.Root.RequiresRecordSyntax)))
                throw new InvalidDataException("GV2128: Constructed record fields and fixed type arguments require current Give.");
            if (textMode != GiveTextMode.Inline && (DataCompiler.UsesInferredCalls(first.Root) ||
                rest.Any(file => DataCompiler.UsesInferredCalls(file.Root))))
                throw new InvalidDataException("GV2127: Inferred generic calls require current Give.");
            if (textMode != GiveTextMode.Inline && (first.Root.UsesExtendedCollections ||
                rest.Any(file => file.Root.UsesExtendedCollections)))
                throw new InvalidDataException("GV2126: Guarded generic foreach, integer index arithmetic, fixed int or bool storage and private unary fields require current Give.");
            if (textMode != GiveTextMode.Inline && (first.Root.UsesTrailingCommaOrGenericForeach ||
                rest.Any(file => file.Root.UsesTrailingCommaOrGenericForeach)))
                throw new InvalidDataException("GV2123: Trailing commas and generic foreach require current Give.");
            if (textMode != GiveTextMode.Inline && (!first.Root.Theorems.IsEmpty || rest.Any(file => !file.Root.Theorems.IsEmpty)))
                throw new InvalidDataException("GV2114: Theorems require a scoped package with current Give.");
            if (textMode != GiveTextMode.Inline && (first.Root.UsesTypedLocals || rest.Any(file => file.Root.UsesTypedLocals)))
                throw new InvalidDataException("GV2120: Typed locals require current Give lowering.");
            if (textMode != GiveTextMode.Inline && (first.Root.UsesUpdates || rest.Any(file => file.Root.UsesUpdates)))
                throw new InvalidDataException("GV2093: Writable arguments require current Give lowering.");
            if (textMode != GiveTextMode.Inline && (first.Root.UsesGenericPairs || rest.Any(file => file.Root.UsesGenericPairs)))
                throw new InvalidDataException("GV2085: Two-parameter templates require current Give with inline text.");
            if (textMode != GiveTextMode.Inline && (first.Root.UsesArrays || rest.Any(file => file.Root.UsesArrays)))
                throw new InvalidDataException("GV2085: Array source requires current Give with inline text.");
            var module = pins.Count != 0
                ? GiveModule.CreateWithImports(name, [first.SourceText, .. rest.Select(file => file.SourceText)],
                    GiveModule.ReadMany(textMode, Documents(), limits), limits)
                : rest.Length == 0 ? GiveModule.Create(name, first, limits) :
                GiveModule.Create(name, [first.SourceText, .. rest.Select(file => file.SourceText)], limits);
            if (textMode != GiveTextMode.Inline && module.RequiresRecordProfile)
                throw new InvalidDataException("GV2128: This module's record declarations require current Give.");
            if (textMode != GiveTextMode.Inline && module.UsesInferredCalls)
                throw new InvalidDataException("GV2127: Inferred generic calls require current Give.");
            if (textMode != GiveTextMode.Inline && module.UsesPeerHelpers)
                throw new InvalidDataException("GV2125: Cross-file generic helpers require current Give.");
            if (textMode != GiveTextMode.Inline && module.UsesExtendedExpressions)
                throw new InvalidDataException("GV2121: Expression modules require current Give.");
            if (textMode != GiveTextMode.Inline && module.UsesUpdates)
                throw new InvalidDataException("GV2093: Writable arguments require current Give lowering.");
            if (textMode != GiveTextMode.Inline && module.UsesRecordState)
                throw new InvalidDataException("GV2092: Record loop state requires current lowering.");
            byte[] bytes = module.Write();
            if (checkOnly) Console.WriteLine($"PASS Give library {name}");
            else Console.OpenStandardOutput().Write(bytes);
            return 0;
        }
        if (args is ["link", var path, var pin, var consumer])
        {
            pins.Add((path, pin));
            var modules = GiveModule.ReadMany(textMode, Documents(), limits);
            var module = modules[^1];
            var tree = Load(consumer);
            var binding = modules.Length == 1 ? module.Link(tree, textMode, limits) :
                module.LinkWithImports(tree, modules.RemoveAt(modules.Length - 1), limits);
            var result = checkOnly ? null : binding.Plan();
            var diagnostics = result?.Diagnostics ?? binding.Diagnostics;
            foreach (var issue in diagnostics)
                Console.Error.WriteLine(module.Format(tree, issue));
            if (!diagnostics.IsEmpty) return 1;
            if (result == null)
            {
                Console.WriteLine($"PASS Give types with {module.Name}");
                return 0;
            }
            Program.WritePlan(result);
            return 0;
        }
        Console.Error.WriteLine("Usage: pack [CONST_OPTIONS] [--module FILE SHA256]... NAME LIBRARY.gv [MORE.gv ...] | link [CONST_OPTIONS] [--module FILE SHA256]... MODULE.json SHA256 CONSUMER.gv");
        return 2;
    }

    // Use the same module binder and scalar serialization as ordinary link.
    // Check the declared port types before any record layout is flattened.
    internal static int HttpPlan(string file, string? pin, string caller)
    {
        var module = pin == null
            ? GiveModule.Create(ReplayFiles.Saved(file, false, out _, out _, "Library"))
            : GiveModule.Read(ReadBytes(file), pin);
        var tree = SyntaxTree.ParseGiveText(ReplayFiles.Saved(caller, true, out _, out _, "Caller"));
        // Require a scoped import on both routes. A legacy flat module
        // cannot establish the caller's declared namespace dependency.
        var result = GiveModule.Link(tree, [module]).Plan();
        foreach (var issue in result.Diagnostics)
            Console.Error.WriteLine(module.Format(tree, issue));
        if (!result.Diagnostics.IsEmpty) return 1;
        if (result.Scalar is not { Input: "int", Output: "int" })
        {
            const string message = "Give HTTP requires a pure public int main(int) and one pure library.";
            var entry = tree.Root.Functions.FirstOrDefault(f => f.Name.Text == "main");
            if (entry == null) throw new InvalidDataException(message);
            Console.Error.WriteLine(tree.SourceText.Format(new("MS5299", message, entry.Name.Span)));
            return 1;
        }
        Program.WritePlan(result);
        return 0;
    }

    internal static byte[] ReadBytes(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > GiveModule.MaxBytes) throw new InvalidDataException("Module exceeds 4 MiB.");
        byte[] bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException("Module changed during read.");
        return bytes;
    }

    internal static SyntaxTree Load(string path)
    {
        var project = GiveProject.Load(path);
        return project.Profile == "give" ? project.Tree :
            throw new InvalidDataException("Module commands require give.project.v3.");
    }
}
