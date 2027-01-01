// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using Monad.Compiler;
using Monad.MapExecution;

namespace Monad.Library;

internal static class ComponentCommand
{
    internal static int Run(string action, string[] args)
    {
        if (action is not ("inspect" or "check" or "run" or "test") || args.Length < 2)
            throw Usage();

        string name = args[0];
        var budget = new GiveBuildBudget();
        int remaining = 16 << 20, i = 1;
        var sources = new List<SourceText>();
        var pins = new List<(ReadOnlyMemory<byte>, string)>();
        var paths = new HashSet<string>(StringComparer.Ordinal);
        string? cases = null, against = null;
        int? calls = null, visits = null;
        string Take() => i < args.Length ? args[i++] : throw Usage();
        int Limit() => int.TryParse(Take(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n :
            throw new InvalidDataException("Expected a nonnegative 32-bit host limit.");
        string Unique(string file) => paths.Add(Path.GetFullPath(file)) ? file :
            throw new InvalidDataException($"Duplicate component file '{file}'.");
        SourceText Source(string path)
        {
            if (!path.EndsWith(".gv", StringComparison.Ordinal)) throw Usage();
            var text = ModuleCommands.Load(Unique(path)).SourceText.Text;
            remaining -= Encoding.UTF8.GetByteCount(text);
            if (remaining < 0) throw new InvalidDataException("Component files exceed 16 MiB.");
            return new SourceText(text, Path.GetFullPath(path));
        }

        while (i < args.Length && args[i].StartsWith("--", StringComparison.Ordinal))
        {
            switch (Take())
            {
                case "--source": sources.Add(Source(Take())); break;
                case "--module":
                    var bytes = ModuleCommands.ReadBytes(Unique(Take()));
                    remaining -= bytes.Length;
                    pins.Add((bytes, Take()));
                    break;
                case "--against" when action == "check" && against == null: against = Unique(Take()); break;
                case "--cases" when action == "test" && cases == null: cases = Take(); break;
                case "--call-limit" when action is "run" or "test" && calls == null: calls = Limit(); break;
                case "--iteration-limit" when action is "run" or "test" && visits == null: visits = Limit(); break;
                default: throw Usage();
            }
            if (sources.Count + pins.Count >= budget.Units || remaining < 0)
                throw new InvalidDataException("Component files exceed 64 inputs or 16 MiB.");
        }
        if (args.Length - i != (action == "run" ? 2 : 1)) throw Usage();
        string caller = Take();
        var selected = Source(caller);
        var modules = GiveModule.ReadMany(pins, budget.Constants, budget.Cancellation);
        if (against != null)
        {
            var saved = ComponentValues.Load(against);
            var current = GivePackage.BindDataComponent(name, selected, out var sites, [.. sources], modules, budget);
            new ComponentSignature(saved, sites).Check(current);
            Console.WriteLine($"PASS {name} matches the saved component signature.");
            return 0;
        }
        var component = GivePackage.BindDataComponent(name, selected, [.. sources], modules, budget);
        if (action == "check")
        {
            Console.WriteLine($"PASS {name} ({component.Input.Name}) -> {component.Output.Name}");
            return 0;
        }
        if (action == "inspect")
        {
            Console.WriteLine(ComponentValues.Inspect(component));
            return 0;
        }

        var runner = new ComponentCases(component, calls, visits);
        if (action == "run")
        {
            var input = ComponentValues.Read(component.Input, ComponentValues.Load(Take(), stdin: true), "input");
            var output = runner.Invoke(input, false, out var failure);
            if (failure != null) throw new InvalidDataException($"Give failure in {name}. {failure}.");
            Console.WriteLine(Encoding.UTF8.GetString(output));
            return 0;
        }

        var tests = ComponentValues.Load(cases ?? caller + ".tests.json");
        var (count, mismatch) = runner.Compare(tests);
        if (mismatch != null)
            throw new InvalidDataException($"{name} case {mismatch.Index} ({mismatch.Mode}) expected " +
                $"{mismatch.Expected}, got {mismatch.Actual} at {mismatch.Path}.");
        Console.WriteLine($"PASS {name} · {count} {(count == 1 ? "case" : "cases")} (checked and prepared)");
        return 0;
    }

    private static InvalidDataException Usage() => new("Expected give inspect|check|test|run --component " +
        "Namespace.Function [--source HELPER.gv | --module FILE SHA256]... [--against SIGNATURE.json | --cases FILE] CALLER.gv [INPUT.json|-].");
}
