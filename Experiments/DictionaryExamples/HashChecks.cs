// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.MapExecution;

public static class HashChecks
{
    public static int Run()
    {
        int checks = 0;
        void Check(bool ok, string reason)
        {
            if (!ok) throw new Exception(reason);
            checks++;
        }
        static SourceText Load(string name) => new(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, name)), name);
        static string Pin(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        var library = Load("FrozenDictionary.gv");
        var app = Load("HashTariffs.gv");
        var wire = GiveModule.Create("FrozenCollections", [library]).Write();
        var module = GiveModule.Read(wire, Pin(wire));
        Check(module.Write().SequenceEqual(wire), "Library replay changed bytes");

        // Bound checked work and output independently of the key span.
        var limits = new GiveConstantLimits(1 << 20, 4096, 8 << 20, 8192);
        GivePackage Build(SourceText client, bool pinned, GivePackage? prior = null, GiveConstantLimits? policy = null) =>
            new(pinned ? [client] : [client, library], prior, modules: pinned ? [module] : default,
                budget: new() { Constants = policy ?? limits });
        void Reject(Action action, string reason)
        {
            try { action(); }
            catch (InvalidDataException e) when (e.Message.Contains(reason, StringComparison.Ordinal))
            {
                checks++;
                return;
            }
            throw new Exception("Expected refusal " + reason);
        }
        var original = Build(app, false);
        var bytes = original.Model.Write();
        Check(new GivePackage([library, app]).Model.Write().SequenceEqual(bytes), "Source order changed bytes");
        var model = EntryPackage.Read(bytes);
        Check(model.Write().SequenceEqual(bytes), "Package replay changed bytes");
        static Dictionary<string, EntryRunner> Runners(EntryPackage snapshot) =>
            snapshot.Link(snapshot.Exports, []).ToDictionary(x => x.Key,
                x => new EntryRunner(x.Value, (_, _) => throw new Exception("Unexpected host")));
        var entries = Runners(model);

        // Derive expected positions from the source rows, independent of the stored index.
        int[] zones = [int.MinValue, int.MaxValue, -1, -101, -76, -51, -26, 0, 24, 49, 74, 99];
        int[] signs = [49, 74, 99, 124, 174, 199, 224, 249, 274, 299, 324, 0x1f689];
        static int Home(int key, int width) => (int)((key + (1L << 31) * width) % width);
        static int[] Index(int[] keys)
        {
            int width = 2 * keys.Length + 1;
            var index = new int[width];
            foreach (var (i, key) in keys.Index())
            {
                int home = Home(key, width);
                int slot = Enumerable.Range(home, width).First(j => index[j % width] == 0) % width;
                index[slot] = i + 1;
            }
            return index;
        }
        static int Probes(int key, int[] keys, int[] index)
        {
            int start = Home(key, index.Length);
            for (int step = 0; step <= keys.Length; step++)
            {
                int row = index[(start + step) % index.Length];
                if (row == 0 || keys[row - 1] == key) return step + 1;
            }
            throw new Exception("No terminating slot");
        }
        var zoneIndex = Index(zones);
        var signIndex = Index(signs);
        void Snapshot(EntryPackage source, string name, int[] expected, int low, int high)
        {
            var body = source.Definitions.Single(b => b.Name == "HashTariffs." + name).Plan;
            var steps = body.Steps.Select(s => s.Activity).ToArray();
            var columns = steps.Select(a => a.Bytes).OfType<ByteConstant>().ToArray();
            Check(columns.Length == 3 && columns.Sum(c => c.Length) <= 4300, name + " literal storage");
            var offsets = columns[2].ToArray();
            Check(OwnedColumn.Count("int", offsets) == expected.Length &&
                expected.Index().All(p => (int)OwnedColumn.Get("int", offsets, p.Index) == p.Item),
                name + " offset layout");
            Check(steps.Where(a => a.Name == "Const").Select(a => a.Literal).SequenceEqual([low, high]),
                name + " index bounds");
        }

        void Expect(string method, object expected, int limit, params object[] args)
        {
            var runner = entries["HashTariffs." + method];
            foreach (bool strict in new[] { true, false })
            {
                int visits = 0;
                var budget = new IterationOptions(limit, e => { if (e.Phase == IterationPhase.Visit) visits++; });
                var meter = new CheckedWorkMeter(new(1 << 20, 4096, 8 << 20));
                object actual;
                try { actual = strict ? runner.RunChecked(args, default, budget, meter) : runner.Run(args, default, budget); }
                catch (Exception e) when (expected is ScalarFailure && ScalarRunner.Classify(e) is { } fault)
                { actual = fault; }
                bool exact = method is "Sign" or "Position" or "Quote" or "Small" or "Dense" or "Rows";
                Check(expected.Equals(actual) && (!exact || visits == limit),
                    $"{method}({string.Join(',', args)}) checked={strict} expected {expected}, got {actual} after {visits}");
            }
        }

        foreach (bool pinned in new[] { false, true })
        {
            var previous = pinned ? Build(app, true) : original;
            Check(previous.Model.Write().SequenceEqual(bytes), "Source and module outputs differ");
            var edit = new SourceText(app.Text.Replace("i * 5", "i * 6", StringComparison.Ordinal), app.Path);
            var changed = Build(edit, pinned, previous);
            var updated = changed.Model.Write();
            Check(!updated.SequenceEqual(bytes) && updated.SequenceEqual(Build(edit, pinned).Model.Write()),
                "Stale fee after incremental edit");
            Check(Build(app, pinned, changed).Model.Write().SequenceEqual(bytes), "Restore changed bytes");
            var duplicate = new SourceText(app.Text.Replace("if (i == 2) { return -1; }",
                "if (i == 2) { return 0; }", StringComparison.Ordinal), app.Path);
            Reject(() => Build(duplicate, pinned, previous), "GV2015");
            Reject(() => Build(app, pinned, previous, limits with { OutputBytes = 1 }), "GV2080");
        }
        Snapshot(model, "Remote", [], 0, 0);
        Snapshot(model, "Near", [3, 1, 4, 2], 65, 68);
        foreach (var key in new[] { int.MinValue, int.MaxValue, -1, 0 })
        {
            int pos = Array.IndexOf(zones, key, 0, 3);
            Expect("Small", pos, pos < 0 ? 3 : pos + 1, key);
        }
        foreach (var key in "ABCDE")
            Expect("Dense", "BDAC".IndexOf(key), 0, new Rune(key));

        Snapshot(model, "Zones", zoneIndex, 1, 0);
        Snapshot(model, "Signs", signIndex, 1, 0);
        foreach (int key in zones.Concat([int.MinValue + 1, int.MaxValue - 1, -126, 124, 1, -2]))
        {
            int pos = Array.IndexOf(zones, key);
            int probes = Probes(key, zones, zoneIndex);
            Expect("Position", pos, probes, key);
            Expect("Quote", pos < 0 ? 888 : pos * 5, probes, key, pos < 0 ? 888 : -1);
        }
        foreach (int key in signs.Concat([349, 0, 0x10ffff]))
            Expect("Sign", Array.IndexOf(signs, key), Probes(key, signs, signIndex), new Rune(key));
        Expect("Quote", ScalarFailure.Contract, Probes(124, zones, zoneIndex), 124, -1);
        // All twelve keys collide. A missing thirteenth key must read the gap.
        Check(Probes(349, signs, signIndex) == 13, "Collision fixture weakened");
        var sign = entries["HashTariffs.Sign"];
        foreach (bool strict in new[] { true, false })
        {
            try
            {
                if (strict) sign.RunChecked([new Rune(349)], default, new(12));
                else sign.Run([new Rune(349)], default, new(12));
            }
            catch (IterationLimitException) { checks++; continue; }
            throw new Exception("Miss bypassed its probe budget");
        }
        string rows = string.Concat(zones.Select((key, i) => FormattableString.Invariant($"[{key}={i*5}]")));
        Expect("Rows", rows, zones.Length);
        Expect("Repriced", rows.Replace("[0=35]", "[0=92]", StringComparison.Ordinal), 25, 0, 92);
        Expect("Revised", "11/55/90", 39, 99, 90);
        Expect("Revised", ScalarFailure.Contract, 13, 124, 90);
        Expect("Extended", ScalarFailure.Contract, 13, 99, 90);
        Expect("Extended", 900, 512, 124, 124);
        Expect("Extended", 55, 512, 124, 99);
        Expect("Rows", rows, zones.Length);
        foreach (int n in new[] { 0, 7, 8, 12 })
        {
            Expect("Runtime", n == 0 ? -1 : 0, 512, n, int.MinValue);
            Expect("Runtime", n == 12 ? 55 : -1, 512, n, 99);
        }
        // Width depends on row count, never on the full signed key span.
        // Limit even the two larger required initializers to modest checked work.
        foreach (int n in new[] { 7, 8, 256, 257 })
        {
            var edge = new SourceText(app.Text.Replace("Zones = Build(12)", $"Zones = Build({n})",
                StringComparison.Ordinal), app.Path);
            var budget = limits with { Iterations = 40000, DataBytes = 32 << 20 };
            var snapshot = Build(edge, true, policy: budget).Model;
            int[] keys = [.. zones.Take(n),
                .. Enumerable.Range(12, Math.Max(0, n - 12)).Select(i => (i - 7) * 25 - 1)];
            bool hash = n is 8 or 256;
            int[] offsets = hash ? Index(keys) : [];
            Snapshot(snapshot, "Zones", offsets, hash ? 1 : 0, 0);
            const string entry = "HashTariffs.Position";
            var route = new EntryRunner(snapshot.Link([entry], [])[entry], (_, _) => throw new Exception("host"));
            foreach (int key in new[] { keys[^1], -999 })
            {
                int result = Array.IndexOf(keys, key);
                int bound = hash ? Probes(key, keys, offsets) : n;
                Check(route.RunChecked([key], default, new(bound)).Equals(result) &&
                    route.Run([key], default, new(bound)).Equals(result), $"Threshold {n}, key {key}");
            }
        }
        // Inspect what a consumer actually receives. Keep the reference rows
        // independent of both the inferred demands and the optimized artifact.
        Activity[] Select(params string[] names)
        {
            var roots = names.Select(n => "HashTariffs." + n).ToArray();
            var source = new GivePackage([library, app], entries: [.. roots]).Model;
            var sealedSource = new GivePackage([app], modules: [module], entries: [.. roots]).Model;
            var data = GiveSpecialization.Apply(source).Write();
            Check(data.SequenceEqual(GiveSpecialization.Apply(sealedSource).Write()), "Specialization pin mismatch");
            var result = EntryPackage.Read(data);
            Check(data.SequenceEqual(GiveSpecialization.Apply(result).Write()), "Unstable specialization");
            entries = Runners(result);
            return [.. result.Definitions.SelectMany(d => d.Plan.Steps).Select(s => s.Activity)];
        }

        void Columns(Activity[] activities, params int[] sizes)
        {
            var lengths = activities.Select(a => a.Bytes).OfType<ByteConstant>().Select(b => b.Length).Order();
            Check(lengths.SequenceEqual(sizes), "Unexpected retained columns: " + string.Join(", ", lengths));
            Check(!activities.Any(a => a.Name.StartsWith("ColumnAppend.", StringComparison.Ordinal) ||
                a.Name.StartsWith("ColumnSet.", StringComparison.Ordinal)), "Runtime writer retained for a constant");
        }

        var enumeration = Select("Rows");
        Columns(enumeration, 92, 92);
        Check(enumeration.Single(a => Iteration.StepName(a.Name) != null).Inputs.Length == 4,
            "Expected two captures after source and state");
        Expect("Rows", rows, 12);
        Columns(Select("Position"), 92, 144);
        foreach (int key in zones.Append(124))
            Expect("Position", Array.IndexOf(zones, key), Probes(key, zones, zoneIndex), key);
        Columns(Select("Small"), 56);
        Expect("Small", -1, 3, 999);
        var dense = Select("Dense");
        Columns(dense, 60);
        Check(!dense.Any(a => Iteration.StepName(a.Name) != null), "Residual dense loop");
        Expect("Dense", 0, 0, new Rune('B'));
        Columns(Select("Sign"), 92, 92, 144);
        Expect("Sign", -1, 13, new Rune(349));

        // These two methods share one closed lookup. Neither lookup strategy
        // holds for every invocation, so both must survive the caller join.
        var mixed = Select("Dense", "Sign");
        Check(mixed.Any(a => Iteration.StepName(a.Name) != null), "Missing hash probe on mixed roots");
        Expect("Dense", 2, 0, new Rune('A'));
        Expect("Sign", 0, 1, new Rune('1'));
        Expect("Sign", -1, 13, new Rune(349));
        var dynamicCalls = Select("Runtime", "Quote", "Rows");
        Check(dynamicCalls.Any(a => a.Name == "ColumnAppend.int"), "Missing dynamic builder");
        Expect("Runtime", 55, 512, 12, 99);
        Expect("Runtime", -1, 512, 3, 99);
        Expect("Quote", 0, Probes(int.MinValue, zones, zoneIndex), int.MinValue, -1);
        Expect("Quote", ScalarFailure.Contract, Probes(124, zones, zoneIndex), 124, -1);
        Expect("Rows", rows, 12);
        Console.WriteLine($"PASS sparse integer and character tariffs {Pin(bytes)}");
        return checks;
    }
}
