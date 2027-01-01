// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

int checks = 0;
void Check(bool condition, string label)
{
    if (!condition) throw new Exception(label);
    checks++;
}

static SourceText Load(string file) => new(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, file)), file);
static SourceText Edit(SourceText file, string before, string after)
{
    if (!file.Text.Contains(before, StringComparison.Ordinal)) throw new Exception("Missing target " + before);
    return new(file.Text.Replace(before, after, StringComparison.Ordinal), file.Path);
}

EntryPackage Compile(params SourceText[] sources)
{
    var bytes = new GivePackage([.. sources]).Model.Write();
    var model = EntryPackage.Read(bytes);
    Check(bytes.SequenceEqual(model.Write()), "Unstable package round trip");
    return model;
}

void Expect(EntryPackage model, string entry, params (object Input, object Expected)[] cases)
{
    Check(model.Analyze(entry).Requirements.IsEmpty, entry + " requires a provider");
    var runner = new EntryRunner(model.Link([entry], [])[entry], (_, _) => throw new Exception("Host call"));
    foreach (var (input, expected) in cases)
    foreach (var strict in new[] { true, false })
    {
        object result;
        try { result = strict ? runner.RunChecked([input]) : runner.Run([input]); }
        catch (Exception error) when (expected is ScalarFailure && ScalarRunner.Classify(error) is { } fault)
        {
            result = fault;
        }
        Check(expected.Equals(result), $"{entry}({input}) checked={strict} expected {expected}, got {result}");
    }
    Console.WriteLine($"PASS {entry}, {cases.Length} inputs, checked and prepared");
}

void Reject(string label, params SourceText[] sources)
{
    try { _ = new GivePackage([.. sources]); }
    catch (InvalidDataException e)
    {
        checks++;
        Console.WriteLine($"PASS rejected {label} ({e.Message.Split('\n')[0]})");
        return;
    }
    throw new Exception("Unexpected acceptance of " + label);
}

void Clients(EntryPackage model)
{
    Expect(model, "Tariffs.Quote", ("pickup", 0), ("dock\nA", 175), ("dock\r\nA", 140),
        ("dock\rA", -1), ("Pickup", -1), ("", -1));
    Expect(model, "Tariffs.Difference", (175, 0), (201, 26), (0, -175), (-1, ScalarFailure.Contract));
    Expect(model, "Tariffs.Quote", ("dock\nA", 175));
    Expect(model, "Legend.Label", (new Rune(0x1F686), "rail\nplatform"), (new Rune('A'), "arrival\r\n"),
        (new Rune('B'), "bus\rstop"), (new Rune('?'), "unknown"), (new Rune('a'), "unknown"));
}

void Reference()
{
    // Independent concrete answers. Neither source needs the array syntax.
    var tariffs = new SourceText("""
        namespace Tariffs;
        private record Rate { int cents; int days; requires Valid; }
        private bool Valid(int cents, int days) { return cents >= 0 && days > 0; }
        public int Quote(string key) {
            if (key == "pickup") { return 0; }
            if (key == "dock\nA") { return 175; }
            if (key == "dock\r\nA") { return 140; }
            return -1;
        }
        public int Difference(int cents) { return Rate(cents, 2).cents - 175; }
        """, "ConcreteRates.gv");
    var legend = new SourceText("""
        namespace Legend;
        public string Label(char symbol) {
            if (symbol == '🚆') { return "rail\nplatform"; }
            if (symbol == 'A') { return "arrival\r\n"; }
            if (symbol == 'B') { return "bus\rstop"; }
            return "unknown";
        }
        """, "ConcreteLabels.gv");
    Clients(Compile(tariffs, legend));
}

void Arrays()
{
    var samples = Load("Samples.gv");
    var model = Compile(samples);
    Expect(model, "Samples.SavedSize", (0, 0), (1, 1), (2, 2), (3, 3));
    Expect(model, "Samples.FromEnd", (1, 11), (2, 9), (3, 0), (0, ScalarFailure.Bounds),
        (4, ScalarFailure.Bounds), (-1, ScalarFailure.Bounds));
    Expect(model, "Samples.Difference", (7, 0), (13, 6), (0, -7), (int.MinValue, ScalarFailure.Overflow));
    Reject("indexed assignment via alias", Edit(samples, "var prior = Saved;", "var prior = Saved; prior[1] = 42;"));
    Reject("nested array suffix", Edit(samples, "int[] Empty = int[]()", "int[][] Empty = int[][]()"));
    Reject("wrong element type", Edit(samples, "Append(First, 7)", "Append(First, false)"));
    Reject("replacement past end", Edit(samples, "ReplaceAt(Saved, 1, 9)", "ReplaceAt(Saved, 3, 9)"));
}

void Series()
{
    var library = Load("Series.gv");
    var seed = new SourceText("""
        namespace Seed;
        import Collections;
        private const Series<int> Saved = Push<int>(Start<int>(), 7);
        public int Main(int i) { return Read<int>(Push<int>(Saved, 8), i, -1); }
        public int Empty(int i) { return Read<int>(Start<int>(), i, -1); }
        """, "Seed.gv");
    var numbers = Compile(library, seed);
    Expect(numbers, "Seed.Empty", (-1, -1), (0, -1), (1, -1));
    Expect(numbers, "Seed.Main", (int.MinValue, -1), (-1, -1), (0, 7), (1, 8), (2, -1), (int.MaxValue, -1));
    var tariffs = Load("Tariffs.gv");
    var legend = Load("Legend.gv");
    var direct = Compile(tariffs, library, legend);
    Clients(direct);
    var wire = GiveModule.Create("Collections", [library]).Write();
    var module = GiveModule.Read(wire, Convert.ToHexStringLower(SHA256.HashData(wire)));
    Check(wire.SequenceEqual(module.Write()), "Unstable module round trip");
    var pinned = new GivePackage([tariffs, legend], modules: [module]).Model.Write();
    Check(pinned.SequenceEqual(direct.Write()), "Pinned model differs from direct source");
    Clients(EntryPackage.Read(pinned));
    Reject("mutation through a field alias", library, Edit(tariffs, "var before = Rates;",
        "var before = Rates; before.values[3] = Rate(17, 2);"));
    Reject("superseded invalid rate", library, Edit(tariffs, "Rate(120, 3)", "Rate(120, 0)"));
}

void Growth()
{
    var model = Compile(Load("Series.gv"), Load("Growth.gv"));
    Expect(model, "Growth.Size", (0, 0), (1, 1), (2, 2), (8, 8), (17, 17));
    Expect(model, "Growth.StoredSize", (0, 0), (1, 1), (2, 11));
    Expect(model, "Growth.Stored", (-1, -1), (0, 0), (5, 15), (10, 30), (11, -1));
    Expect(model, "Growth.Newest", (0, -1), (1, 0), (2, 3), (8, 21), (17, 48));
}

try
{
    switch (args)
    {
        case []: Reference(); Arrays(); Series(); Growth(); break;
        case ["--reference"]: Reference(); break;
        case ["--arrays"]: Arrays(); break;
        case ["--series"]: Series(); break;
        case ["--growth"]: Growth(); break;
        default: throw new ArgumentException("Expected --reference, --arrays, --series, --growth or no arguments");
    }
    Console.WriteLine($"PASS {checks} checks");
    return 0;
}
catch (InvalidDataException error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
