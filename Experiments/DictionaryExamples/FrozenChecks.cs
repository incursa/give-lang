// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

public static class FrozenChecks
{
    public static int Run()
    {
        int checks = 0;
        void Check(bool ok, string why)
        {
            if (!ok) throw new Exception(why);
            checks++;
        }
        static SourceText Load(string file) => new(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, file)), file);
        static string Pin(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        var library = Load("FrozenDictionary.gv");
        var app = Load("FrozenTariffs.gv");
        var wire = GiveModule.Create("FrozenCollections", [library]).Write();
        Check(JsonElement.Parse(wire).GetProperty("schema").GetString() == "give.module.v15", "Expected a pair module");
        var packed = GiveModule.Read(wire, Pin(wire));
        Check(wire.SequenceEqual(packed.Write()), "Changed frozen library on replay");

        static EntryRunner Runner(LinkedEntry entry) =>
            new(entry, (_, _) => throw new Exception("Unexpected host"));

        byte[]? baseline = null;
        foreach (bool pinned in new[] { false, true })
        {
            GivePackage Build(SourceText source, GivePackage? previous = null) =>
                new(pinned ? [source] : [source, library], previous, modules: pinned ? [packed] : default);
            var original = Build(app);
            var bytes = original.Model.Write();
            baseline ??= bytes;
            Check(bytes.SequenceEqual(baseline), "Source and pinned frozen tariffs differ");
            var model = EntryPackage.Read(bytes);
            Check(bytes.SequenceEqual(model.Write()), "Changed frozen tariffs on replay");
            var entries = model.Link(model.Exports, []).ToDictionary(e => e.Key, e => Runner(e.Value));
            const string prefix = "FrozenTariffs.";
            void Expect(string name, object expected, int limit, params object[] args) =>
                Probe(entries[prefix + name], name, expected, limit, args);

            void Probe(EntryRunner runner, string name, object expected, int limit, params object[] args)
            {
                foreach (bool strict in new[] { true, false })
                {
                    int visits = 0;
                    var budget = new IterationOptions(limit, e => { if (e.Phase == IterationPhase.Visit) visits++; });
                    object actual;
                    try { actual = strict ? runner.RunChecked(args, default, budget) : runner.Run(args, default, budget); }
                    catch (Exception e) when (expected is ScalarFailure && ScalarRunner.Classify(e) is { } failure)
                    { actual = failure; }
                    Check(actual.Equals(expected) && visits <= limit,
                        $"{name}({string.Join(',', args)}) checked={strict} expected {expected}, got {actual}, visits {visits}");
                }
            }

            // Look only at literal storage in this consumer's query closure.
            // An extreme key gap must never become a range-sized allocation.
            void Storage(string name, params int[] offsets)
            {
                var root = model.Analyze(prefix + name);
                var columns = root.Dependencies.Append(root).SelectMany(body => body.Plan.Steps)
                    .Select(s => s.Activity.Bytes).OfType<ByteConstant>().ToArray();
                Check(columns.Length > 0 && columns.Sum(c => c.Length) <= 4096, "Excessive literal storage " + name);
                bool Matches(ByteConstant column)
                {
                    var raw = column.ToArray();
                    if (raw.Length != 44 + 4 * offsets.Length || !raw.AsSpan(0, 8).SequenceEqual("GIVECOL1"u8) ||
                        BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(40)) != offsets.Length) return false;
                    for (int i = 0; i < offsets.Length; i++)
                        if (BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(44 + 4 * i)) != offsets[i]) return false;
                    return true;
                }
                Check(columns.Any(Matches), "Unexpected offset column " + name);
            }
            Storage("CityQuote", 2, 3, 0, 1);
            Storage("LocalQuote", 2, 0, 3, 1);
            Storage("GroundQuote", 2, 0, 3, 0, 0, 1);
            Storage("RemoteQuote");

            foreach (var (area, low, middle, high, fee, gap) in new[]
            {
                ("City", 40, 41, 43, 125, 42),
                ("Local", -3, -1, 0, 225, -2),
                ("Ground", 0, 2, 5, 15, 3),
                ("Remote", int.MinValue, 0, int.MaxValue, 325, 1)
            })
            {
                int limit = area == "Remote" ? 3 : 0;
                int[] keys = [high, low, middle];
                int[] fees = [0, fee, 70];
                foreach (int key in keys.Concat([gap, -1, 0, int.MinValue, int.MaxValue]).Distinct())
                {
                    int at = Array.IndexOf(keys, key);
                    int expected = at < 0 ? 999 : fees[at];
                    // Hits, including a zero quote, must leave the invalid fallback dormant.
                    int fallback = at < 0 ? 999 : -1;
                    Expect(area + "Quote", expected, limit, key, fallback);
                    Expect("RuntimeQuote", expected, 32, low, middle, high, fee, key, fallback);
                    if (area is "City" or "Remote")
                        Expect(area == "City" ? "Position" : "RemotePosition", at, limit, key);
                }
                Expect(area + "Quote", ScalarFailure.Contract, limit, gap, -1);
            }

            // The same zero-visit limit that admitted all direct lookups must
            // actually stop the sparse scan in both runners.
            var sparse = entries[prefix + "RemotePosition"];
            foreach (bool strict in new[] { true, false })
            {
                try
                {
                    if (strict) sparse.RunChecked([1], default, new(0));
                    else sparse.Run([1], default, new(0));
                }
                catch (IterationLimitException) { checks++; continue; }
                throw new Exception("A sparse miss ignored the zero-visit limit");
            }

            // Shift a dense range to each signed endpoint on an incremental
            // rebuild. Subtracting the base before checking a miss would overflow.
            const string city = "Build(40, 41, 43, 125)";
            foreach (var (low, miss) in new[] { (int.MinValue, int.MaxValue), (int.MaxValue - 3, int.MinValue) })
            {
                string shifted = FormattableString.Invariant($"Build({low}, {low + 1}, {low + 3}, 125)");
                var edge = Build(new(app.Text.Replace(city, shifted), app.Path), original).Model;
                const string entry = prefix + "CityQuote";
                var quote = Runner(edge.Link([entry], [])[entry]);
                Probe(quote, entry, 125, 0, low, -1);
                Probe(quote, entry, 0, 0, low + 3, -1);
                Probe(quote, entry, 9, 0, low + 2, 9);
                Probe(quote, entry, 9, 0, miss, 9);
            }

            const string current = "[43] 0c 1d\n[40] 125c 3d\n[41] 70c 2d\n";
            for (int i = 0; i < 3; i++)
            {
                Expect("Key", new[] { 43, 40, 41 }[i], 0, i);
                Expect("Days", new[] { 1, 3, 2 }[i], 0, i);
            }
            Expect("Key", ScalarFailure.Bounds, 0, -1);
            Expect("Days", ScalarFailure.Bounds, 0, 3);
            Expect("RemoteSchedule", "[2147483647] 0c 1d\n[-2147483648] 325c 3d\n[0] 70c 2d\n", 3);
            Expect("Reprice", current + "=>\n[43] 0c 1d\n[40] 88c 4d\n[41] 70c 2d\n", 6, 40, 88, 4);
            Expect("RevisedQuote", 88, 0, 40, 88, 4);
            Expect("RevisedQuote", ScalarFailure.Contract, 0, 42, 88, 4);
            Expect("RevisedQuote", ScalarFailure.Contract, 0, 40, 88, 0);
            Expect("Extend", current + "[42] 8c 5d\n", 20, 42, 8, 5);
            Expect("NewQuote", 8, 4, 42, 8);
            Expect("NewQuote", ScalarFailure.Contract, 0, 40, 8);
            Expect("NewQuote", ScalarFailure.Contract, 4, 42, -1);
            Expect("RuntimeQuote", ScalarFailure.Contract, 32, 40, 40, 43, 125, 40, 999);
            Expect("RuntimeQuote", ScalarFailure.Contract, 32, 40, 41, 43, -1, 40, 999);
            Expect("CityQuote", 125, 0, 40, -1);
            Expect("CityQuote", 999, 0, 42, 999);

            foreach (string replacement in new[] { "Build(40, 40, 43, 125)", "Build(40, 41, 43, -1)" })
            {
                var invalid = new SourceText(app.Text.Replace(city, replacement), app.Path);
                try { _ = Build(invalid, original); }
                catch (InvalidDataException e) when (e.Message.Contains("GV2015", StringComparison.Ordinal) &&
                    e.Message.Contains("City", StringComparison.Ordinal) && e.Message.Contains("Contract", StringComparison.Ordinal))
                { checks++; continue; }
                throw new Exception("Accepted invalid frozen constant " + replacement);
            }
        }
        return checks;
    }
}
