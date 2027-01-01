// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

namespace Monad.Library;

// Resolve only the files named on this invocation. A dependency source
// may be standalone. The runnable project always needs its v3 manifest.
internal static class ConsoleCommands
{
    internal static int Build(string[] args, bool checkOnly)
    {
        var budget = new GiveBuildBudget();
        var libraries = new List<SourceText>();
        var pins = new List<(string File, string Pin)>();
        int next = 0, bytes = 0;
        while (next < args.Length - 1)
        {
            if (libraries.Count + pins.Count >= budget.Units - 1)
                throw new InvalidDataException($"Expected at most {budget.Units - 1} Console dependencies.");
            if (args[next] == "--source" && next + 2 < args.Length)
            {
                var library = GiveProject.LoadStandalone(args[next + 1]).SourceText;
                if ((bytes += GiveProject.SourceByteCount(library)) > budget.SourceBytes)
                    throw new InvalidDataException("Console sources exceed the Give package size limit.");
                libraries.Add(library);
                next += 2;
            }
            else if (args[next] == "--module" && next + 3 < args.Length)
            {
                pins.Add((args[next + 1], args[next + 2]));
                next += 3;
            }
            else throw Usage();
        }
        if (next == 0 || next != args.Length - 1) throw Usage();
        var caller = ModuleCommands.Load(args[next]);
        var modules = GiveModule.ReadMany(GiveTextMode.Inline, pins.Select(m =>
            ((ReadOnlyMemory<byte>)ModuleCommands.ReadBytes(m.File), m.Pin)), budget.Constants);
        var package = GivePackage.BindConsole(caller.SourceText, [.. libraries], modules, budget);
        var model = package.Model;
        _ = ConsoleHost.Link(model);
        if (checkOnly) Console.WriteLine("PASS Give types");
        else Program.WriteDocument(Encoding.UTF8.GetString(model.Write()), EntryPackage.MaxBytes);
        return 0;

        static InvalidDataException Usage() => new("Supply --source LIBRARY.gv or --module FILE SHA256 before the Console project.");
    }
}
