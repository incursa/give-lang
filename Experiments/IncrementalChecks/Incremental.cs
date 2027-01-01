// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using Monad.Computation;
using Monad.MapExecution;

internal sealed record Build(string? Result, ImmutableDictionary<int, string> Published,
    ImmutableArray<IncrementalVisit> Trace);

/// <summary>The decimal workload owns its vocabulary and injected miss failures.</summary>
internal sealed class Incremental(Plan plan)
{
    private readonly IncrementalRunner<string> runner = new(plan, "text");

    public Build Run(string[] sources, int? fail = null)
    {
        IncrementalOperation<string> Bind(string name, int arity) =>
            new(name, "decimal-lf-i32/v1", arity, (id, values) =>
                fail == id ? throw new InvalidDataException("injected") : Compute(name, values));

        var result = runner.Run("build/v1", [.. sources], [plan.Result],
            [Bind("Decimal.Normalize", 1), Bind("Decimal.Add", 2), Bind("Decimal.Mul", 2)]);
        return new(result.Targets.GetValueOrDefault(plan.Result), result.Published, result.Trace);
    }

    private static string Compute(string operation, ImmutableArray<string> inputs)
    {
        static int Number(string input)
        {
            if (input.Length is < 2 or > 65 || input[^1] != '\n' || input.Contains('\0') ||
                !int.TryParse(input.AsSpan(0, input.Length - 1), NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out int value))
                throw new InvalidDataException("invalid decimal");
            return value;
        }

        int first = Number(inputs[0]);
        int result = operation switch
        {
            "Decimal.Normalize" => first,
            "Decimal.Add" => checked(first + Number(inputs[1])),
            "Decimal.Mul" => checked(first * Number(inputs[1])),
            _ => throw new InvalidDataException("unknown operation")
        };
        return result.ToString(CultureInfo.InvariantCulture) + "\n";
    }
}
