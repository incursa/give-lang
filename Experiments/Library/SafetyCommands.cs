// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Monad.Compiler;

namespace Monad.Library;

internal static class SafetyCommands
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    internal static int Run(string[] args)
    {
        int budget = 50000;
        if (args is [.., "--budget", var amount])
        {
            if (!int.TryParse(amount, NumberStyles.None, CultureInfo.InvariantCulture, out budget) || budget > 500000)
                throw new InvalidDataException("Expected a safety budget from 0 to 500000.");
            args = args[..^2];
        }

        if (args is [_, "--entry", var file, var entry])
        {
            var package = PackageCommands.ReadPackage(file);
            var inputs = package.Analyze(entry).Inputs;
            if (!Domain(inputs, out var domain)) return Unsupported("calls", inputs);
            return Write("calls", inputs, GiveCallSafety.Analyze(package, entry, domain, budget));
        }
        if (args is not [_, var path] || path.StartsWith("--", StringComparison.Ordinal))
            throw new InvalidDataException("Expected a Give source or --entry PACKAGE.json NAME, optionally followed by --budget N.");

        var tree = GiveProject.LoadStandalone(path);
        if (DataCompiler.IsFrozenSource(tree) || DataCompiler.IsCollectionSource(tree))
            throw new InvalidDataException("Use an ordinary Give main for division analysis.");
        var main = DataCompiler.AnalyzeGive(tree);
        foreach (var issue in main.Diagnostics)
            Console.Error.WriteLine(tree.SourceText.Format(issue));
        if (!main.Diagnostics.IsEmpty) return 1;
        if (main.Scalar is not { } scalar)
            return Write("divisions", [], new { unknownReason = "Expected a scalar main." });
        ImmutableArray<string> types = scalar.InputLayout?.Leaves ?? (scalar.Input is { } type ? [type] : []);
        if (!Domain(types, out var box)) return Unsupported("divisions", types);
        return Write("divisions", types, GiveSafety.Divisions(main, box, budget));

        static int Write(string kind, ImmutableArray<string> inputs, object evidence)
        {
            // An explanation describes the checked program. No consumer can
            // use this JSON as a plan, authority, proof cache or input filter.
            JsonSerializer.Serialize(Console.OpenStandardOutput(), new { schema = "give.safety.v1", kind, inputs, evidence }, Json);
            return 0;
        }

        static int Unsupported(string kind, ImmutableArray<string> inputs) =>
            Write(kind, inputs, new { unknownReason = "Expected at most 16 signed int or Boolean inputs." });
    }

    // Never shrink the domain to satisfy a check in this body or a callee.
    private static bool Domain(ImmutableArray<string> types, out ImmutableArray<SafetyRange> ranges)
    {
        ranges = [];
        if (types.Length > 16 || types.Any(t => t is not ("int" or "bool"))) return false;
        ranges = [.. types.Select(t => t == "bool" ? new SafetyRange(0, 1) : new SafetyRange(int.MinValue, int.MaxValue))];
        return true;
    }
}
