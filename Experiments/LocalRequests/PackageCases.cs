// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using static Monad.Library.ReplayFiles;

namespace LocalRequests;

internal static partial class PackageCases
{
    private const int MiB = 1 << 20;

    private static byte[] Load(string path, int limit)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Local case files must not be links.");
        using var stream = File.OpenRead(path);
        if (stream.Length > limit) throw new InvalidDataException($"{Path.GetFileName(path)} exceeds its byte limit.");
        var data = new byte[stream.Length];
        stream.ReadExactly(data);
        if (stream.ReadByte() >= 0) throw new InvalidDataException("Local case file changed during load.");
        return data;
    }

    private static int Number(string? text)
    {
        if (!int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int value) ||
            value.ToString(CultureInfo.InvariantCulture) != text)
            throw new InvalidDataException("Expected a signed 32-bit decimal integer.");
        return value;
    }

    private static async Task<int> Argument(string path, Stream stdin)
    {
        if (path != "-") return Number(Encoding.UTF8.GetString(Load(path, 256)).Trim());
        // One small, complete input, just as with a saved input file.
        byte[] input = new byte[257];
        int length = 0;
        while (length < input.Length)
        {
            int count = await stdin.ReadAsync(input.AsMemory(length));
            if (count == 0) return Number(Encoding.UTF8.GetString(input, 0, length).Trim());
            length += count;
        }
        throw new InvalidDataException("Expected at most 256 input bytes.");
    }

    private sealed record Case(int Input, int? Value, ScalarFailure? Failure);

    private static Case[] Cases(byte[] bytes)
    {
        var document = JsonElement.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
        if (document.GetPropertyCount() != 2 || document.GetProperty("schema").GetString() != "give.tests.v1" ||
            document.GetProperty("cases").GetArrayLength() is < 1 or > 256)
            throw new InvalidDataException("Expected 1..256 give.tests.v1 cases.");
        return [.. document.GetProperty("cases").EnumerateArray().Select(item =>
        {
            int input = Number(item.GetProperty("input").GetString());
            if (item.GetPropertyCount() != 2) throw new InvalidDataException("Expected one value or failure per case.");
            if (item.TryGetProperty("value", out var value))
                return new Case(input, Number(value.GetString()), null);
            var text = item.GetProperty("failure").GetString();
            if (text == null || !Enum.IsDefined(typeof(ScalarFailure), text))
                throw new InvalidDataException("Expected a named Give runtime failure.");
            return new Case(input, null, Enum.Parse<ScalarFailure>(text));
        })];
    }

    internal static async Task Run(string action, string[] args, Stream stdin)
    {
        if (action is not ("inspect" or "test" or "run"))
            throw new InvalidDataException("Expected inspect, test or run.");
        string? entry = null, table = null, grant = null;
        var modules = new List<LocalApplication.Module>();
        var sources = new List<string>();
        int remaining = 16 * MiB, index = 0;
        string Take() => index < args.Length ? args[index++] : throw new InvalidDataException("Missing option value.");
        while (index < args.Length && args[index].StartsWith("--", StringComparison.Ordinal))
        {
            switch (Take())
            {
                case "--entry" when entry == null: entry = Take(); break;
                case "--source" when action != "inspect" && sources.Count < 15:
                    sources.Add(Take());
                    break;
                case "--module" when modules.Count < 63:
                    var bytes = Load(Take(), Math.Min(remaining, GiveModule.MaxBytes));
                    modules.Add(new(bytes, Take()));
                    remaining -= bytes.Length;
                    break;
                case "--table" when table == null: table = Take(); break;
                case "--allow-read" when grant == null && action != "inspect": grant = Take(); break;
                default: throw new InvalidDataException("Unknown, repeated or misplaced local package option.");
            }
        }
        if (entry == null || args.Length - index != (action == "run" ? 2 : 1))
            throw new InvalidDataException("Expected --entry NAME, explicit modules, a Give source and (for run) INPUT|-.");
        string file = Take();
        if (sources.Count != 0)
        {
            if (modules.Count != 0 || table != null || grant != null)
                throw new InvalidDataException("Use --source alone for a pure saved caller, without modules, tables or grants.");
            if (action == "run") await RunBound(file, [.. sources], Take(), stdin, entry);
            else await Bound(file, [.. sources], entry);
            return;
        }
        var app = new LocalApplication(entry, Path.GetFileName(file), Load(file, MiB), Load(file + ".json", 16384),
            modules, table == null ? null : Load(table, 65536));
        if (action == "inspect")
        {
            Commands.Reply(new { app.Identity, app.GrantSha256 });
            return;
        }

        // Complete admission before examining expected failures. A table
        // miss or quota exception is a host error, never a Give outcome.
        var linked = app.Authorize(grant);
        var runner = new AsyncEntryRunner(linked, (binding, values, token) =>
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult<object>(app.Table!.Lookup(binding, values));
        }, callLimit: LocalApplication.CallLimit);
        if (action == "run")
        {
            int input = await Argument(Take(), stdin);
            var actual = await Execute(runner, input, false);
            PrintResult(actual);
            return;
        }
        var cases = Cases(Load(file + ".tests.json", MiB));
        PrintComparison(entry, cases.Length, await Compare(runner, cases));
    }

    private static void PrintResult(Case actual)
    {
        if (actual.Failure is { } failure) throw new InvalidOperationException($"Give failure: {failure}.");
        Commands.Reply(actual.Value!.Value.ToString(CultureInfo.InvariantCulture));
    }

    private static void PrintComparison(string entry, int count, Mismatch? mismatch)
    {
        if (mismatch != null)
            throw new InvalidOperationException($"Case {mismatch.Index} ({mismatch.Mode}) failed. " +
                $"Expected {mismatch.Expected}, got {mismatch.Actual}.");
        Console.WriteLine($"PASS {entry} · {count} {(count == 1 ? "case" : "cases")}, checked and prepared");
    }

    private sealed record Mismatch(int Index, int Input, string Mode, string Expected, string Actual);

    private static async Task<Mismatch?> Compare(AsyncEntryRunner runner, Case[] cases)
    {
        static string Describe(Case outcome) =>
            outcome.Failure?.ToString() ?? outcome.Value!.Value.ToString(CultureInfo.InvariantCulture);

        for (int i = 0; i < cases.Length; i++)
        {
            var test = cases[i];
            foreach (bool reference in new[] { true, false })
            {
                var actual = await Execute(runner, test.Input, reference);
                if (actual != test)
                    return new(i + 1, test.Input, reference ? "checked" : "prepared", Describe(test), Describe(actual));
            }
        }
        return null;
    }

    private static async Task<Case> Execute(AsyncEntryRunner runner, int input, bool reference)
    {
        var iterations = new IterationOptions(LocalApplication.VisitLimit);
        try
        {
            object output = reference
                ? await runner.RunCheckedAsync([input], iterations: iterations)
                : await runner.RunAsync([input], iterations: iterations);
            return new(input, (int)output, null);
        }
        catch (Exception error) when (ScalarRunner.Classify(error) is { } failure)
        {
            return new(input, null, failure);
        }
    }
}
