// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class Checks
{
    private static readonly SourceText Sequences = Load("Sequences");
    private static readonly SourceText Stack = Load("Stack");
    private static readonly SourceText Index = Load("IndexedDictionary");
    private static readonly GiveModule Lists = GiveModule.Create("Give.Sequences", [Sequences]);
    private static readonly GiveModule Stacks = GiveModule.Create("Give.Stacks", [Stack]);
    private static readonly GiveModule Indexes = GiveModule.Create("Indexes", [Index]);
    private static int count;

    private static SourceText Load(string name) =>
        new(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, name + ".gv")), name + ".gv");

    private static (ReadOnlyMemory<byte>, string) Pin(GiveModule module)
    {
        var bytes = module.Write();
        return (bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
        count++;
    }

    private static void Throws<T>(Action run, string diagnostic = "") where T : Exception
    {
        try { run(); }
        catch (T e) when (e.Message.Contains(diagnostic, StringComparison.Ordinal)) { count++; return; }
        throw new Exception($"Expected {typeof(T).Name} {diagnostic}");
    }

    private static EntryPackage Compile(ImmutableArray<SourceText> clients, ImmutableArray<SourceText> libraries,
        ImmutableArray<GiveModule> modules, ImmutableArray<string> entries)
    {
        var direct = new GivePackage([.. libraries, .. clients], entries: entries);
        var pinned = new GivePackage(clients, modules: GiveModule.ReadMany(modules.Select(Pin), new()), entries: entries);
        var bytes = pinned.Model.Write();
        Check(direct.Model.Write().SequenceEqual(bytes), $"Source and pinned models differ for {entries[0]}");
        return EntryPackage.Read(bytes);
    }

    private static EntryRunner Runner(EntryPackage package, string entry) =>
        new(package.Link([entry], [])[entry], (_, _) => throw new Exception("Unexpected host call"));

    private enum Engine { Checked, Prepared, Cil }

    private static void Snapshots()
    {
        string[] names = ["Copy", "Repeat", "Prefix", "Frame", "Top", "Matrix", "Recount",
            "Demand", "ByKey", "ByWord", "Refill"];
        var package = Compile([Load("Snapshots")], [Sequences, Stack, Index], [Lists, Stacks, Indexes],
            [.. names.Select(name => "Snapshots." + name)]);
        var trace = new CheckedEntryTrace(1024);
        var meter = new CheckedWorkMeter(new(10000, 10, 10000));
        Check(Runner(package, "Snapshots.Refill").RunRecorded(default, meter, trace) is 1 && !trace.Truncated,
            "Incomplete buffer recording");
        var writes = trace.Events.Where(e => e.Operation is "ColumnAppend.int" or "ColumnSet.int");
        Check(writes.Select(e => e.Operation).SequenceEqual(["ColumnAppend.int", "ColumnAppend.int",
            "ColumnSet.int", "ColumnSet.int", "ColumnAppend.int"]), "Expected two replacements before growth");
        foreach (var model in new[] { package, EntryPackage.Read(GiveSpecialization.Apply(package).Write()) })
        {
            var runners = names.ToDictionary(name => name, name => Runner(model, "Snapshots." + name));
            var compiled = names.ToDictionary(name => name,
                name => CompiledColumns.Compile(new EntryPackage(model.Definitions, ["Snapshots." + name])));
            foreach (var engine in Enum.GetValues<Engine>())
            {
                object Run(string name, object[] args, IterationOptions? limit = null) => engine switch
                {
                    Engine.Checked => runners[name].RunChecked(args, default, limit),
                    Engine.Prepared => runners[name].Run(args, default, limit),
                    Engine.Cil => compiled[name].RunIntegers(args, iterations: limit),
                    _ => throw new ArgumentOutOfRangeException(nameof(engine))
                };
                void Expect(string name, object expected, params object[] args)
                {
                    object actual;
                    try { actual = Run(name, args); }
                    catch (Exception e) when (expected is ScalarFailure && ScalarRunner.Classify(e) is { } kind)
                    { actual = kind; }
                    Check(actual.Equals(expected),
                        $"{name}({string.Join(", ", args)}) {engine} expected {expected}, got {actual}");
                }

                const ScalarFailure bounds = ScalarFailure.Bounds;
                const ScalarFailure contract = ScalarFailure.Contract;
                const ScalarFailure division = ScalarFailure.DivisionByZero;
                foreach (int n in new[] { 0, 1, 2, 7, 8, 31, 32, 33, 129 })
                {
                    foreach (int at in new[] { -1, 0, 1, n - 1, n, n + 1, 2 * n - 1, 2 * n }.Distinct())
                    {
                        Expect("Copy", at < 0 || at > n ? bounds : at, n, at);
                        Expect("Repeat", at < 0 || at >= 2 * n ? bounds : at % n, n, at);
                    }
                }
                Throws<IterationLimitException>(() => Run("Copy", [8, 8], new(15)));
                Check(Run("Copy", [8, 8], new(16)).Equals(8), "Writing eight items after eight visits");
                Expect("Refill", 1);
                object[] prefix = [0, 1, 2, 8, bounds, bounds, bounds, 3, 1, 8, 2];
                for (int i = 0; i < prefix.Length; i++) Expect("Prefix", prefix[i], i);
                object[] top = [0, 8, division, bounds, bounds, 0, 2, 7, bounds, 9];
                for (int i = 0; i < top.Length; i++) Expect("Top", top[i], i);
                object[] demand = [bounds, division, division, contract, 0, division, contract, 1, 1];
                for (int i = 0; i < demand.Length; i++) Expect("Demand", demand[i], i);
                Expect("Frame", 5, 0);
                Expect("Frame", 0, 1);
                foreach (int offset in new[] { int.MinValue, -1, 2, int.MaxValue })
                    Expect("Frame", bounds, offset);

                foreach (int row in new[] { -1, 0, 1, 2 })
                {
                    int[] expected = row switch { -1 or 0 => [1, 2], 1 => [1, 8, 9], _ => [] };
                    for (int col = -1; col <= expected.Length; col++)
                        Expect("Matrix", col < 0 || col == expected.Length ? bounds : expected[col], row, col);
                }
                Expect("Recount", 7, 0, -1);
                Expect("Recount", 42, 0, 0);
                Expect("Recount", 5, 0, 1);
                Expect("Recount", 7, 1, -1);
                Expect("Recount", 3, 1, 0);
                Expect("Recount", 5, 1, 1);
                Expect("Recount", 8, 2, -1);
                Expect("Recount", bounds, 2, 0);
                Expect("Recount", bounds, 3, 0);
                for (int i = 0; i < 17; i++)
                {
                    Expect("ByKey", i, i * 105, 0);
                    Expect("ByKey", 72, i * 105, 1);
                    Expect("ByKey", i, i * 105, 2);
                }
                Expect("ByKey", contract, int.MinValue, 0);
                Expect("ByKey", 17, -1, 2);
                Expect("ByKey", contract, -1, 3);
                Expect("ByKey", 63, 9 * 105, 4);
                Expect("ByKey", contract, -1, 4);
                Expect("ByKey", contract, 0, 5);
                Expect("ByWord", 10, 0UL);
                Expect("ByWord", 20, 2147483647UL);
                Expect("ByWord", 30, ulong.MaxValue);
                Expect("ByWord", contract, 4294967294UL);
            }
        }
    }

    private static void Frontend()
    {
        var positions = Load("Positions");
        var lexer = Load("Lexer");
        var assemble = Load("Assemble");
        var parser = Load("Parser");
        var text = GiveModule.Create("Give.Text", [positions]);
        var scan = GiveModule.CreateWithImports("Frontend.Lexer", [lexer], [Stacks, text], new());
        var tokens = GiveModule.CreateWithImports("Frontend.Assemble", [assemble], [Stacks, text, scan], new());
        var parse = GiveModule.CreateWithImports("Frontend.Parser", [parser], [Stacks, text, scan, tokens], new());
        var package = Compile([Load("TokenHistory"), Load("Frontend")],
            [Stack, Sequences, Index, positions, lexer, assemble, parser],
            [Stacks, Lists, Indexes, text, scan, tokens, parse],
            ["Frontend.main", "TokenHistory.Occurrence", "TokenHistory.ParseEdit"]);
        var occurrence = Runner(package, "TokenHistory.Occurrence");
        var original = Runner(package, "Frontend.main");
        var edit = Runner(package, "TokenHistory.ParseEdit");
        const string source = "int main(){return 1 + 2;}";
        const string names = "int Aa(int BB){return Aa + BB + Aa;}";
        foreach (bool reference in new[] { true, false })
        {
            object Run(EntryRunner runner, params object[] args) =>
                reference ? runner.RunChecked(args) : runner.Run(args);
            // Aa and BB have the same full routing code. Each gets its own list.
            foreach (var (name, index, at) in new[] { ("Aa", 0, 1), ("Aa", 1, 8), ("Aa", 2, 12),
                         ("BB", 0, 4), ("BB", 1, 10) })
                Check(Run(occurrence, names, name, index).Equals(at), $"Wrong position for {name} #{index}");
            Throws<ContractException>(() => Run(occurrence, names, "aa", 0));
            Throws<ArgumentOutOfRangeException>(() => Run(occurrence, names, "BB", 2));
            var tree = (string)Run(original, source);
            Check(tree.Contains("\"Unit\"", StringComparison.Ordinal), "Expected a complete tree");
            Check(Run(edit, source, 8, 9, 0).Equals("""{"error":"atom","token":8,"start":23,"width":1}"""),
                "Expected the copied semicolon to supply the diagnostic");
            Check(Run(edit, source, 8, 9, 1).Equals(tree), "Previous revision changed");
            Throws<ArgumentOutOfRangeException>(() => Run(edit, source, 8, 9, 2));
            Throws<ArgumentOutOfRangeException>(() => Run(edit, source, 8, -1, 0));
        }
    }

    public static int Main(string[] args)
    {
        (string Name, Action Verify)[] groups =
            [("types", TypeChecks), ("ledger", Ledger), ("snapshots", Snapshots), ("frontend", Frontend)];
        if (args is ["--filter", var filter])
            groups = groups.Where(group => group.Name == filter).ToArray();
        if (groups.Length == 0 || args is not ([] or ["--filter", _]))
        {
            Console.Error.WriteLine("Usage: CollectionComposition [--filter types|ledger|snapshots|frontend]");
            return 2;
        }
        foreach (var (name, verify) in groups)
        {
            int start = count;
            verify();
            Console.WriteLine($"PASS {count - start} {name} checks");
        }
        Console.WriteLine($"PASS {count} total");
        return 0;
    }
}
