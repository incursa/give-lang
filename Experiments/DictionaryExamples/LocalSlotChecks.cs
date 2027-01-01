// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class BuilderChecks
{
    [GiveRecord("LocalReferences.SlotUse")]
    private readonly record struct SlotUse(int Position, int Declaration, int Writes);
    [GiveRecord("LocalReferences.SlotPlan")] private sealed record SlotPlan(SlotUse[] Accesses, int Error);
    private sealed record LocalCase(string Source, int[][]? Accesses, JsonElement[][]? Runs,
        string? ErrorAt, string? Diagnostic);

    private static void LocalSlots(Func<string, Input> read, ImmutableArray<SourceText> sources,
        ImmutableArray<GiveModule> libraries)
    {
        const string entry = "LocalReferences.PlanLocals";
        var slots = Source("SlotMap");
        var app = Source("LocalSlots");
        var pins = GiveModule.ReadMany([.. libraries.Select(Pin), Pin(GiveModule.Create("Give.SlotMaps", [slots]))], new());
        var direct = GivePackage.BindComponent<Input, SlotPlan>(entry, [.. sources, slots, app]);
        var pinned = GivePackage.BindComponent<Input, SlotPlan>(entry, [sources[0], app], pins);
        var samples = JsonSerializer.Deserialize<LocalCase[]>(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "BrowserLocals.json")), JsonSerializerOptions.Web)!;
        foreach (var sample in samples)
        {
            var input = read(sample.Source);
            var source = new SourceText(sample.Source, "LocalTest.gv");
            GivePackage Build() => new([source], entries: ["LocalTest.main"]);
            int error = -1;
            SlotUse[] expected = [];
            if (sample.ErrorAt is { } anchor)
            {
                error = sample.Source.IndexOf(anchor, StringComparison.Ordinal);
                Check(error >= 0 && error == sample.Source.LastIndexOf(anchor, StringComparison.Ordinal),
                    $"Ambiguous error site {anchor}");
                Reject<InvalidDataException>(() => Build(), sample.Diagnostic!);
            }
            else
            {
                expected = sample.Accesses!.Select(row => new SlotUse(row[0], row[1], row[2])).ToArray();
                var expect = Expectations(EntryPackage.Read(Build().Model.Write()), "LocalTest", cil: true);
                foreach (var pair in sample.Runs!)
                {
                    object result = pair[1].ValueKind == JsonValueKind.Number
                        ? pair[1].GetInt32() : Enum.Parse<ScalarFailure>(pair[1].GetString()!);
                    expect("main", result, [pair[0].GetInt32()]);
                }
            }
            foreach (var component in new[] { direct, pinned })
            foreach (bool strict in new[] { true, false })
            {
                var result = strict ? component.RunChecked(input) : component.Run(input);
                Check(result.Error == error && result.Accesses.SequenceEqual(expected),
                    $"Unexpected access trace at {result.Error} for {sample.Source}: {string.Join(", ", result.Accesses)}");
            }
        }
    }
}
