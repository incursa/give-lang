// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

const string saved = "[pickup] 0c 1d\n[dock\nA] 120c 3d\n[dock\r\nA] 140c 2d\n";
int checks = 0;
if (args is ["--filter", "intern" or "scopes" or "forest" or "frontend" or "packing" or "types" or "passes"
    or "dependencies" or "calls" or "ids" or "edits" or "slots" or "locals" or "queue" or "routes"])
{
    BuilderChecks.Run(args[1]);
    return;
}
if (args is ["--filter", "pairs"])
{
    IndexedChecks.CheckPairs();
    return;
}
if (args is ["--filter", ..])
{
    Console.Error.WriteLine("Expected --filter pairs, intern, scopes, forest, frontend, packing, types, passes, dependencies, calls, ids, edits, slots, locals, queue or routes.");
    Environment.ExitCode = 2;
    return;
}
if (args is ["--index" or "--large-index"])
{
    IndexedChecks.Run(args[0] == "--large-index");
    return;
}
void Check(bool ok, string reason)
{
    if (!ok) throw new Exception(reason);
    checks++;
}

static SourceText Load(string path) => new(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, path)), path);
static string Pin(byte[] wire) => Convert.ToHexStringLower(SHA256.HashData(wire));

var program = Load("Tariffs.gv");
var library = Load("Dictionary.gv");
SourceText Edit(string before, string after)
{
    Check(program.Text.Contains(before, StringComparison.Ordinal), "Missing edit target " + before);
    return new(program.Text.Replace(before, after, StringComparison.Ordinal), program.Path);
}

void Reject(Action build, params string[] reasons)
{
    try { build(); }
    catch (InvalidDataException e) when (reasons.All(s => e.Message.Contains(s, StringComparison.Ordinal)))
    {
        checks++;
        return;
    }
    throw new Exception("Expected rejection with " + string.Join(", ", reasons));
}

void Test(EntryPackage model)
{
    Check(model.Exports.SequenceEqual(["Tariffs.AddRoute", "Tariffs.Current", "Tariffs.Position",
        "Tariffs.Quote", "Tariffs.Reprice", "Tariffs.TransitDays"]), "Unexpected public surface");
    var linked = model.Link(model.Exports, []);
    var runners = linked.ToDictionary(pair => pair.Key,
        pair => new EntryRunner(pair.Value, (_, _) => throw new Exception("Unexpected host call")));
    void Expect(string name, object expected, params object[] input)
    {
        var runner = runners["Tariffs." + name];
        foreach (bool strict in new[] { true, false })
        {
            object actual;
            try { actual = strict ? runner.RunChecked(input) : runner.Run(input); }
            catch (Exception e) when (expected is ScalarFailure && ScalarRunner.Classify(e) is { } failure)
            {
                actual = failure;
            }
            Check(actual.Equals(expected),
                $"{name}({JsonSerializer.Serialize(input)}) checked={strict} expected {expected}, got {actual}");
        }
    }

    Expect("Current", saved);
    foreach (var (key, index, cents, days) in new[] {
        ("pickup", 0, 0, 1), ("dock\nA", 1, 120, 3), ("dock\r\nA", 2, 140, 2),
        ("dock\rA", -1, -1, 9), ("Pickup", -1, -1, 9), ("pickup ", -1, -1, 9), ("", -1, -1, 9)
    })
    {
        Expect("Position", index, key);
        Expect("Quote", cents, key);
        Expect("TransitDays", days, key, 9);
    }
    // A hit leaves an invalid fallback dormant. A miss must validate it.
    Expect("TransitDays", 1, "pickup", 0);
    Expect("TransitDays", ScalarFailure.Contract, "missing", 0);

    Expect("AddRoute", saved + "[Pickup] 25c 5d\n", "Pickup", 25, 5);
    Expect("AddRoute", saved + "[dock\rA] 0c 2d\n", "dock\rA", 0, 2);
    Expect("AddRoute", ScalarFailure.Contract, "pickup", 25, 1);
    Expect("AddRoute", ScalarFailure.Contract, "dock\r\nA", 140, 2);
    Expect("AddRoute", ScalarFailure.Contract, "new", -1, 1);
    Expect("Reprice", saved + "=>\n[pickup] 0c 1d\n[dock\nA] 155c 4d\n[dock\r\nA] 140c 2d\n",
        "dock\nA", 155, 4);
    Expect("Reprice", ScalarFailure.Contract, "missing", 5, 1);
    Expect("Reprice", ScalarFailure.Contract, "pickup", 25, 0);
    Expect("Current", saved);
    Expect("Quote", 120, "dock\nA");
    Expect("Quote", -1, "Pickup");
}

var wire = GiveModule.Create("Collections", [library]).Write();
Check(JsonElement.Parse(wire).GetProperty("schema").GetString() == "give.module.v15", "Expected v15 module");
var module = GiveModule.Read(wire, Pin(wire));
Check(wire.SequenceEqual(module.Write()), "Module round trip changed bytes");
Reject(() => GiveModule.Read(wire, new string('0', 64)), "pin");

byte[]? reference = null;
foreach (bool pinned in new[] { false, true })
{
    GivePackage Build(SourceText file, GivePackage? previous = null, GiveBuildBudget? budget = null) =>
        new(pinned ? [file] : [library, file], previous, modules: pinned ? [module] : default, budget: budget);
    var original = Build(program);
    var bytes = original.Model.Write();
    reference ??= bytes;
    Check(bytes.SequenceEqual(reference), "Source and sealed packages differ");
    var model = EntryPackage.Read(bytes);
    Check(bytes.SequenceEqual(model.Write()), "Package round trip changed bytes");
    if (!pinned)
        Check(bytes.SequenceEqual(new GivePackage([program, library]).Model.Write()), "Source order changed bytes");
    Test(model);

    var updated = Edit("Rate(120, 3)", "Rate(150, 3)");
    var revised = Build(updated, original);
    var revisedBytes = revised.Model.Write();
    Check(!bytes.SequenceEqual(revisedBytes) && revisedBytes.SequenceEqual(Build(updated).Model.Write()),
        "A changed rate must invalidate the snapshot");
    var quote = new EntryRunner(revised.Model.Link(["Tariffs.Quote"], [])["Tariffs.Quote"],
        (_, _) => throw new Exception("Unexpected host call"));
    Check(quote.RunChecked(["dock\nA"]).Equals(150) && quote.Run(["dock\nA"]).Equals(150),
        "Revised quote used the original tariff");
    Check(Build(program, revised).Model.Write().SequenceEqual(bytes), "Restoring the rate changed package bytes");

    // Even the unused snapshot must publish a complete, validated dictionary.
    var dormant = new SourceText(program.Text + """

        private const Dictionary<string, Rate> Unused =
            Add<string, Rate>(Routes, "other", Rate(5, 0));
        """, program.Path);
    Reject(() => Build(dormant, original), "GV2015", "Unused", "Contract");
    Reject(() => Build(Edit("\"dock\\r\\nA\"", "\"dock\\nA\""), original), "GV2015", "Routes", "Contract");
    Reject(() => Build(Edit("days > 0", "days > 1"), original), "GV2015", "Routes", "Contract");
    foreach (var (limits, option) in new[] {
        (new GiveConstantLimits(Slots: 0), "--const-slots"),
        (new GiveConstantLimits(Iterations: 0), "--const-iterations"),
        (new GiveConstantLimits(DataBytes: 0), "--const-bytes"),
        (new GiveConstantLimits(OutputBytes: 0), "--const-output")
    })
    foreach (var prior in new GivePackage?[] { null, original })
        Reject(() => Build(program, prior, new() { Constants = limits }), "GV2080", "Routes", option);
    Console.WriteLine($"PASS Tariffs ({(pinned ? "sealed" : "source")}) {Pin(bytes)}");
}
Console.WriteLine($"PASS {checks} dictionary checks");
Console.WriteLine($"PASS {FrozenChecks.Run()} frozen tariffs");
DenseIndexChecks.Run();
Console.WriteLine($"PASS {HashChecks.Run()} hash and tariff checks");
