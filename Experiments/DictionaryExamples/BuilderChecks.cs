// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class BuilderChecks
{
    private static int count;
    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new Exception(reason);
        count++;
    }

    private static void Reject<T>(Action action, string diagnostic = "") where T : Exception
    {
        try { action(); }
        catch (T error) when (error.Message.Contains(diagnostic, StringComparison.Ordinal))
        {
            count++;
            return;
        }
        throw new Exception($"Expected {typeof(T).Name} {diagnostic}");
    }

    private static SourceText Source(string name) =>
        new(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, name + ".gv")), name + ".gv");

    private static (ReadOnlyMemory<byte>, string) Pin(GiveModule module)
    {
        var bytes = module.Write();
        return (bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    private static EntryPackage Compile(SourceText app, ImmutableArray<SourceText> sources,
        ImmutableArray<GiveModule> modules, ImmutableArray<string> entries = default)
    {
        var direct = new GivePackage([app, .. sources], entries: entries).Model.Write();
        var pins = GiveModule.ReadMany(modules.Select(Pin), new());
        var pinned = new GivePackage([app], modules: pins, entries: entries).Model.Write();
        Check(direct.SequenceEqual(pinned), $"Different model after pinning {app.Path}");
        return EntryPackage.Read(pinned);
    }

    private static Action<string, object, object[]> Expectations(EntryPackage model, string prefix, bool cil = false)
    {
        var runners = model.Link(model.Exports, []).ToDictionary(p => p.Key,
            p => new EntryRunner(p.Value, (_, _) => throw new Exception("Unexpected host call")));
        var generated = cil ? model.Exports.ToDictionary(name => name,
            name => CompiledColumns.Compile(new EntryPackage(model.Definitions, [name]))) : null;
        return (name, expected, args) =>
        {
            var entry = prefix + "." + name;
            var runner = runners[entry];
            void Compare(string path, Func<object> run)
            {
                object actual;
                try { actual = run(); }
                catch (Exception e) when (expected is ScalarFailure && ScalarRunner.Classify(e) is { } failure)
                {
                    actual = failure;
                }
                Check(actual.Equals(expected),
                    $"{name}({string.Join(", ", args)}) {path} expected {expected}, got {actual}");
            }
            Compare("checked", () => runner.RunChecked(args));
            Compare("prepared", () => runner.Run(args));
            if (generated != null) Compare("CIL", () => generated[entry].RunIntegers(args));
        };
    }

    private static void Intern()
    {
        var index = Source("IndexedDictionary");
        var model = Compile(Source("InternCases"), [index], [GiveModule.Create("Indexes", [index])]);
        var expect = Expectations(model, "InternCases");
        foreach (int width in new[] { 0, 1, 2, 7, 8, 15, 16, 31, 32 })
        {
            // Aa and BB collide even before the bucket calculation.
            var names = Enumerable.Range(0, width).Select(i => i switch
                { 0 => "Aa", 1 => "BB", _ => i.ToString() }).ToArray();
            foreach (string key in new[] { "Aa", "BB", "", (width - 1).ToString(), "aa" }.Distinct())
            {
                int row = Array.IndexOf(names, key);
                int position = row < 0 ? width : row;
                int value = row < 0 ? 50 : 3 * row;
                object[] answers = [row, position, value, row < 0 ? width + 1 : width, position,
                    row < 0 ? -1 : value, 401, row < 0 ? 77 : value, value];
                for (int query = 0; query < answers.Length; query++)
                    expect("First", answers[query], [width, key, 2, query]);
                expect("First", row < 0 ? ScalarFailure.DivisionByZero : value, [width, key, 0, 2]);
            }
        }
        expect("Number", 45, [int.MinValue]);
        expect("Number", 107, [int.MaxValue]);
        expect("Word", 45, [0UL]);
        expect("Word", 107, [2147483647UL]);
        expect("Word", 107, [ulong.MaxValue]);

        const string entry = "InternCases.Visits";
        foreach (var plan in new[] { model, EntryPackage.Read(GiveSpecialization.Apply(model).Write()) })
        {
            var runner = new EntryRunner(plan.Link([entry], [])[entry], (_, _) => throw new Exception("Unexpected host"));
            var emitted = CompiledColumns.Compile(new EntryPackage(plan.Definitions, [entry]));
            long visits = 0;
            Check(runner.RunChecked([0], default, new(observe: e =>
            {
                if (e.Phase == IterationPhase.Visit) visits++;
            })).Equals(3) && visits > 0, "Missing reference search");
            foreach (var run in new Func<IterationOptions, object>[]
            {
                limit => runner.RunChecked([1], default, limit),
                limit => runner.Run([1], default, limit),
                limit => emitted.Run([1], iterations: limit)
            })
            {
                Check(run(new(visits)).Equals(3), "Ensuring a hit repeated the search");
                Reject<IterationLimitException>(() => run(new(visits - 1)));
            }
        }
    }

    private static void Scopes()
    {
        var names = Source("NameTable");
        var library = GiveModule.Create("Give.NameTables", [names]);
        var model = Compile(Source("ScopeCases"), [names], [library]);
        var expect = Expectations(model, "ScopeCases");
        // A hit in a parent survives an empty intervening scope.
        expect("Price", 0, [0, "Aa"]);
        expect("Price", 7, [1, "Aa"]);
        expect("Price", 12, [1, "BB"]);
        expect("Price", 8, [1, "extra"]);
        expect("Price", ScalarFailure.Contract, [1, "aa"]);
        expect("Price", 0, [2, "Aa"]);
        expect("Price", -1, [2, "extra"]);
        expect("Price", 1, [3, "Aa"]);
        expect("Price", 0, [3, "BB"]);
        expect("Price", -1, [3, "missing"]);
        expect("Price", 2, [4, ""]);
        expect("Price", 0, [5, ""]);
        expect("Price", 12, [6, "BB"]);
        expect("Price", ScalarFailure.Contract, [6, "missing"]);
        expect("Price", ScalarFailure.Contract, [7, "Aa"]);
        expect("Price", 3, [7, "BB"]);
        expect("Price", ScalarFailure.Contract, [8, ""]);
        expect("Price", 2, [9, ""]);
        expect("Price", ScalarFailure.Contract, [10, "extra"]);
        expect("Price", 0, [11, "Aa"]);
        expect("Local", "BB", [0]);
        expect("Local", "Aa", [1]);
        expect("Local", ScalarFailure.Bounds, [-1]);
        expect("Local", ScalarFailure.Bounds, [2]);
        foreach (int width in new[] { 0, 1, 7, 8, 15, 16, 33 })
        {
            expect("Grow", width - 1, [width, 3, (width - 1).ToString()]);
            expect("Grow", width - 1, [3, width, "inner"]);
            expect("Grow", -1, [width, 2, "missing"]);
        }
        const ScalarFailure missing = ScalarFailure.Contract;
        expect("Promotion", 20, [0, 1, 0]);
        expect("Promotion", missing, [0, 2, 0]);
        expect("Promotion", 30, [0, 3, 0]);
        expect("Promotion", 10, [1, 1, 0]);
        expect("Promotion", 15, [2, 1, 0]);
        expect("Promotion", 3, [3, 0, 0]);
        expect("Promotion", 30, [4, 0, 0]);
        expect("Promotion", 10, [5, 0, 0]);
        expect("Promotion", 11, [5, 0, 1]);
        expect("Promotion", missing, [6, 1, 0]);
        expect("Promotion", missing, [6, 2, 0]);
        expect("Promotion", 1, [6, 3, 0]);
        expect("Promotion", 30, [7, 0, 0]);
        expect("Promotion", 20, [8, 1, 0]);
        expect("Promotion", missing, [8, 3, 0]);
        expect("Promotion", 11, [9, 2, 0]);
        expect("Promotion", 99, [10, 2, 0]);
        foreach (int position in new[] { int.MinValue, -1, 1, int.MaxValue })
        foreach (int mode in new[] { 3, 4, 7 })
            expect("Promotion", ScalarFailure.Bounds, [mode, 0, position]);
    }

    private static void Forest()
    {
        var forest = Source("Forest");
        var library = GiveModule.Create("Give.Forests", [forest]);
        var model = Compile(Source("ForestCases"), [forest], [library]);
        var expect = Expectations(model, "ForestCases", cil: true);
        int[][] children = [[], [], [0, 1], [], [2, 3]];
        for (int i = 0; i < children.Length; i++)
        {
            expect("Inspect", 10 + i, [0, i, 0]);
            expect("Inspect", children[i].Length, [1, i, 0]);
            for (int j = 0; j < children[i].Length; j++)
            {
                expect("Inspect", children[i][j], [2, i, j]);
                expect("Inspect", children[i][j], [10, i, j]);
            }
            foreach (int j in new[] { int.MinValue, -1, children[i].Length, int.MaxValue })
                expect("Inspect", ScalarFailure.Bounds, [2, i, j]);
            expect("Inspect", 80 - i, [9, i, i]);
            expect("Inspect", 0, [9, i, (i + 1) % 5]);
        }
        expect("Inspect", 4, [3, 0, 0]);
        expect("Inspect", 4, [4, 0, 0]);
        expect("Inspect", ScalarFailure.Contract, [5, 0, 0]);
        expect("Inspect", ScalarFailure.Contract, [6, 0, 0]);
        expect("Inspect", 6, [7, 1, 0]);
        expect("Inspect", 2, [8, 0, 0]);
        foreach (int n in new[] { int.MinValue, -1, 5, int.MaxValue })
        {
            foreach (int mode in new[] { 0, 1, 2, 11 })
                expect("Inspect", ScalarFailure.Bounds, [mode, n, 0]);
            expect("Inspect", ScalarFailure.Bounds, [3, 0, n]);
        }
        expect("Inspect", ScalarFailure.Bounds, [3, 0, 1]);
        foreach (int n in new[] { int.MinValue, -1, 2, int.MaxValue })
        foreach (int mode in new[] { 7, 8 })
            expect("Inspect", ScalarFailure.Contract, [mode, n, 0]);
        foreach (int width in new[] { 0, 1, 2, 7, 32, 65 })
        foreach (int at in new[] { -1, 0, width / 2, width - 1, width }.Distinct())
            expect("Wide", at < 0 || at >= width ? ScalarFailure.Bounds : 2 * at, [width, at]);
        int[] starts = [0, 1, 0, 3, 0];
        for (int id = 0; id < starts.Length; id++)
        {
            int first = starts[id];
            expect("Copy", first, [id, 0, 0]);
            expect("Copy", 5 + id - first + 1, [id, 1, 0]);
            expect("Copy", 5, [id, 2, 0]);
            for (int row = first; row <= id; row++)
                expect("Copy", 10 + row, [id, 3, 5 + row - first]);
            for (int j = 0; j < children[id].Length; j++)
                expect("Copy", children[id][j] + 5 - first, [id, 4, j]);
            expect("Copy", 10 + id, [id, 5, 0]);
            expect("Copy", 10 + id, [id, 6, 0]);
        }
        foreach (int id in new[] { int.MinValue, -1, 5, int.MaxValue })
            expect("Copy", ScalarFailure.Bounds, [id, 1, 0]);
        foreach (int depth in new[] { 0, 1, 2, 31, 128 })
            expect("Chain", depth * (depth + 1) / 2, [depth]);

        // Every possible cut and replacement in the five-row tree. Describe
        // the expected postorder with array slices, independently of the builder.
        int[] rows = [0, 1, 2, 3, 4];
        foreach (int cut in rows)
        foreach (int replacement in rows)
        {
            int[] revised = [.. rows[..starts[cut]], .. rows[starts[replacement]..(replacement + 1)],
                .. rows[(cut + 1)..]];
            int last = revised.Length - 1;
            expect("Edit", revised.Length, [cut, replacement, 0, 0]);
            expect("Edit", revised.Length, [cut, replacement, 3, last]);
            expect("Edit", last, [cut, replacement, 4, 0]);
            expect("Edit", last, [cut, replacement, 6, 0]);
            expect("Edit", last + 1, [cut, replacement, 6, 1]);
            for (int i = 0; i < revised.Length; i++)
            {
                expect("Edit", 10 + revised[i], [cut, replacement, 1, i]);
                expect("Edit", children[revised[i]].Length, [cut, replacement, 2, i]);
            }
            if (last > 0)
            {
                int right = last - 1;
                int left = right - (revised[right] - starts[revised[right]] + 1);
                expect("Edit", left, [cut, replacement, 5, 0]);
                expect("Edit", right, [cut, replacement, 5, 1]);
            }
        }
        foreach (int invalid in new[] { int.MinValue, -1, 5, int.MaxValue })
        {
            expect("Edit", ScalarFailure.Bounds, [invalid, 1, 0, 0]);
            expect("Edit", ScalarFailure.Bounds, [1, invalid, 0, 0]);
        }
    }

    public static void Run(string filter)
    {
        if (filter is "intern" or "passes") Intern();
        if (filter is "scopes" or "passes") Scopes();
        if (filter is "forest" or "passes") Forest();
        if (filter is "frontend" or "calls" or "locals" or "passes") Frontend(filter);
        if (filter is "packing" or "passes") Packing();
        if (filter is "types" or "passes") Types();
        if (filter is "dependencies" or "passes") Dependencies();
        if (filter == "ids") IdSets();
        if (filter == "edits") ArrayEdits();
        if (filter == "slots") Slots();
        if (filter == "queue") Queues();
        if (filter == "routes") Reachability();
        Console.WriteLine($"PASS {count} checks ({filter})");
    }
}
