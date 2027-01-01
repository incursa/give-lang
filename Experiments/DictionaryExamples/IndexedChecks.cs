// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class IndexedChecks
{
    [GiveRecord("Inventory.BinId")] private readonly record struct BinId(int Number);
    [GiveRecord("Inventory.Movement")] private readonly record struct Movement(BinId Bin, int Change);
    [GiveRecord("Inventory.Balance")] private readonly record struct Balance(BinId Bin, int Quantity);
    private static int count;
    private static void Check(bool ok, string context)
    {
        if (!ok) throw new Exception(context);
        count++;
    }

    private static void Throws<T>(Action action, string reason = "") where T : Exception
    {
        try { action(); }
        catch (T error) when (error.Message.Contains(reason, StringComparison.Ordinal)) { count++; return; }
        throw new Exception($"Expected {typeof(T).Name} {reason}");
    }

    private static SourceText Load(string file) => new(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, file)), file);
    private static string Pin(byte[] wire) => Convert.ToHexStringLower(SHA256.HashData(wire));
    private static byte[] Edit(byte[] wire, Action<JsonNode> edit)
    {
        var doc = JsonNode.Parse(wire)!;
        edit(doc);
        return JsonSerializer.SerializeToUtf8Bytes(doc);
    }

    public static void Run(bool large)
    {
        var index = Load("IndexedDictionary.gv");
        var wire = GiveModule.Create("Indexes", [index]).Write();
        var library = GiveModule.Read(wire, Pin(wire));
        Check(library.Write().SequenceEqual(wire), "Template replay");
        var inventory = Load("Inventory.gv");
        var restock = Load("Restock.gv");
        var stock = GiveModule.CreateWithImports("Inventory", [inventory], [library], new()).Write();
        var pins = GiveModule.ReadMany([(stock, Pin(stock)), (wire, Pin(wire))], new());
        Check(pins[0].Write().SequenceEqual(stock), "Key declaration round trip");
        var part = JsonElement.Parse(stock);
        Check(part.GetProperty("profile").GetString() == "give.module.v46" &&
              part.GetProperty("features").EnumerateArray().Single().GetString() == "collectionKeys",
            "Require both nested elements and declared keys.");
        foreach (var bad in new[]
        {
            Edit(stock, root => root["features"]![0] = "privateTemplates"),
            Edit(stock, root => root["profile"] = "give.module.v44"),
            Edit(stock, root => root["types"]![0]!["ordinal"] = "other"),
            Edit(stock, root => root["types"]![0]!.AsObject().Remove("equality")),
            Edit(stock, root => root["exports"]![0]!["result"] = "Movement[]"),
            Edit(stock, root => { root["schema"] = "give.module.v46"; root.AsObject().Remove("profile"); root.AsObject().Remove("features"); })
        }) Throws<InvalidDataException>(() => GiveModule.ReadMany([(bad, Pin(bad)), (wire, Pin(wire))], new()));
        var changed = GiveModule.Create("Indexes", [new(index.Text + "\n", index.Path)]).Write();
        Throws<InvalidDataException>(() => GiveModule.ReadMany([(changed, Pin(changed)), (stock, Pin(stock))], new()));
        Throws<InvalidDataException>(() => GiveModule.ReadMany([(wire, Pin(wire)), (stock, Pin(changed))], new()));
        CheckKeyProfiles();
        CheckRebinding(index, library, inventory, restock, pins);
        CheckChains(index, library);
        CheckTextIndex(index, library, large);
        CheckWordKeys(index, library);
        CheckPositionEdits(index, library);
        CheckEntryEdits(index, library);
        CheckShipments(index, library);
        CheckBalances(index, library, inventory, large);
        Console.WriteLine($"PASS {count} growing index, lookup, version, quota and typed balance checks");
    }

    // Storage depth and dependency closure choose the underlying profile.
    // Key declarations stay local even when the owner has several sources.
    private static void CheckKeyProfiles()
    {
        const string root = "Shop.Read";
        var helper = LoadPin("Scaler", new("namespace Scaler; public int Raw(int n){return n;}", "Pass.gv"));
        foreach (bool dependency in new[] { false, true })
        foreach (bool ordinal in new[] { false, true })
        foreach (var (profile, extra, row, value, read) in new[]
        {
            (43, "", "Lot", "key", "item"),
            (45, "public record Row { Lot key; }", "Row", "Row(key)", "item.key"),
            (47, "public record Row { Lot[] keys; }", "Row", "Row(Append(Lot[](),key))", "item.keys[0]")
        })
        {
            var key = new SourceText("namespace Depot; public record Lot{int number; equality(number);" +
                (ordinal ? "ordinal(number);" : "") + "}", "Lot.gv");
            var body = new SourceText("namespace Depot; " + (dependency ? "import Scaler; " : "") +
                extra + " public " + row + "[] Order(int n){ var key = Lot(" +
                (dependency ? "Raw(n)" : "n") + ");return Append(" + row + "[](), " + value + ");}", "Order.gv");
            var app = new SourceText("namespace Shop; import Depot; public int Read(int n){ var item=Order(n)[0];" +
                "return if (" + read + " == Lot(17)) { 3 } else { " +
                (ordinal ? "(int)" + read : read + ".number") + " };}", "Shop.gv");
            var module = dependency
                ? GiveModule.CreateWithImports("Depot", [key, body], [helper], new())
                : GiveModule.Create("Depot", [key, body]);
            var bytes = module.Write();
            var payload = JsonElement.Parse(bytes);
            var format = "give.module.v" + (profile + (dependency ? 1 : 0));
            Check(payload.GetProperty("schema").GetString() == "give.module.v49" &&
                payload.GetProperty("profile").GetString() == format &&
                payload.GetProperty("features").EnumerateArray().Single().GetString() == "collectionKeys",
                "Expected a key owner and " + format);
            var aux = helper.Write();
            System.Collections.Immutable.ImmutableArray<GiveModule> modules = dependency
                ? GiveModule.ReadMany([(bytes, Pin(bytes)), (aux, Pin(aux))], new())
                : [GiveModule.Read(bytes, Pin(bytes))];
            var linked = new GivePackage([app], modules: modules, entries: [root]);
            var source = new GivePackage([app, body, key], modules: dependency ? [helper] : [], entries: [root]);
            Check(linked.Model.Write().SequenceEqual(source.Model.Write()), "Structural depth changed the key binding");
            var run = new EntryRunner(linked.Model.Link([root], [])[root], (_, _) => throw new Exception());
            foreach (int n in new[] { int.MinValue, 0, 1, 17, int.MaxValue })
                Check(run.RunChecked([n]).Equals(n == 17 ? 3 : n) && run.Run([n]).Equals(n == 17 ? 3 : n),
                    format + " lost key or equality");
            foreach (var tampered in new[]
            {
                Edit(bytes, node => node["features"] = new JsonArray()),
                Edit(bytes, node => node["features"]!.AsArray().Add("collectionKeys")),
                Edit(bytes, node => node["profile"] = "give.module.v" + (ordinal ? 41 : 39)),
                Edit(bytes, node => node["profile"] = "give.module.v" + ((profile == 43 ? 45 : 43) + (dependency ? 1 : 0)))
            })
                Throws<InvalidDataException>(() =>
                {
                    if (dependency) GiveModule.ReadMany([(tampered, Pin(tampered)), (aux, Pin(aux))], new());
                    else GiveModule.Read(tampered, Pin(tampered));
                });
        }
        static GiveModule LoadPin(string name, SourceText source)
        {
            var bytes = GiveModule.Create(name, [source]).Write();
            return GiveModule.Read(bytes, Pin(bytes));
        }
    }

    private static void CheckRebinding(SourceText index, GiveModule library, SourceText inventory, SourceText restock,
        System.Collections.Immutable.ImmutableArray<GiveModule> pins)
    {
        const string entry = "Restock.main";
        var first = new GivePackage([index, inventory, restock], entries: [entry]);
        var second = new GivePackage([restock, inventory], modules: [library], entries: [entry]);
        var third = new GivePackage([restock], modules: pins, entries: [entry]);
        var image = first.Model.Write();
        foreach (var binding in new[] { first, second, third })
        {
            Check(binding.Model.Write().SequenceEqual(image), "Different model for same stock calculation");
            var names = binding.VisibleFrom(restock.Path).Select(p => p.Declaration).OfType<FunctionSyntax>()
                .Select(f => f.Name.Text);
            Check(names.SequenceEqual(["CountStock"]), "Private or transitive functions leaked");
        }
        foreach (var m in new[] { first.Model, GiveSpecialization.Apply(first.Model) })
        {
            var model = EntryPackage.Read(m.Write());
            var linked = model.Link([entry], [])[entry];
            var runner = new EntryRunner(linked, (_, _) => throw new Exception("Unexpected host"));
            var suspended = new AsyncEntryRunner(linked, (_, _, _) => throw new Exception("Unexpected host"));
            foreach (int topUp in new[] { -1, 0, 1, 2, 3, 4, 5, 6, int.MaxValue })
            foreach (var execute in new Func<object>[]
            {
                () => runner.Run([topUp]), () => runner.RunChecked([topUp]),
                () => suspended.RunAsync([topUp]).GetAwaiter().GetResult(),
                () => suspended.RunCheckedAsync([topUp]).GetAwaiter().GetResult()
            })
            {
                if (topUp < 0) Throws<ContractException>(() => execute());
                else Check(execute().Equals(topUp < 3 ? 7 : topUp < 5 ? 1 : 0), "Shortage order");
            }
        }
        var wrong = new SourceText(restock.Text.Replace("Movement(BinId(7), 2)", "Movement(7, 2)"), restock.Path);
        Throws<InvalidDataException>(() => new GivePackage([wrong], third, modules: pins, entries: [entry]), "MS5108");
        var noCode = new SourceText(inventory.Text.Replace("ordinal(number);", ""), inventory.Path);
        Throws<InvalidDataException>(() => new GivePackage([restock, noCode], second, modules: [library], entries: [entry]), "GV2091");
        var other = new SourceText(inventory.Text.Replace("public record Balance", """
            private record ShelfId { int number; equality(number); ordinal(number); }
            public record Balance
            """).Replace("var bin = movement.bin;", "var bin = ShelfId(movement.bin.number);")
                .Replace("GetIndexedOr(stock", "GetIndexedOr<BinId, int>(stock")
                .Replace("SetIndexed(stock", "SetIndexed<BinId, int>(stock"), inventory.Path);
        Throws<InvalidDataException>(() => new GivePackage([restock, other], first, modules: [library], entries: [entry]), "MS3058");
    }

    private static void CheckChains(SourceText index, GiveModule library)
    {
        // The first seven keys collide in the last of seven buckets.
        // Resizing to 15 separates them. The eighth collides anew.
        var app = new SourceText("""
            namespace Counters;
            import Indexes;
            private IndexedDictionary<int,int> Load() {
                var d=EmptyIndex<int,int>();
                for(var i=0;i<7;i++){d=AddIndexed(d,i*7-1,i);}
                return d;
            }
            private const IndexedDictionary<int,int> Seven=Load();
            private const IndexedDictionary<int,int> Eight=AddIndexed(Seven,14,70);
            public int Before(int k){return GetIndexedOr(Seven,k,1/0);}
            public int After(int k){return IndexFind(Eight,k);}
            public int Read(int i){return IndexedKeyAt(Eight,i);}
            public int Price(int i){return IndexedValueAt(Eight,i);}
            public int Duplicate(int k){return IndexSize(AddIndexed(Eight,k,90));}
            public int Missing(int k){return IndexSize(ReplaceIndexed(Eight,k,90));}
            public int Snapshots(int k) {
                var newer = ReplaceIndexed(Eight,k,100);
                var newest = SetIndexed(newer,k,0);
                return GetIndexedOr(Eight,k,1/0) + GetIndexedOr(newer,k,1/0)
                    + GetIndexedOr(newest,k,1/0) + IndexFind(newest,k);
            }
            public int Minimum(int k){
                var d=AddIndexed(EmptyIndex<int,int>(),-2147483648,0);
                d=SetIndexed(d,2147483647,64);
                return GetIndexedOr(d,k,-1);
            }
            public int Sparse(int k){
                var d=EmptyIndex<int,int>();
                for(var i=0;i<1024;i++){d=SetIndexed(d,i*17,i);}
                return GetIndexedOr(d,k,-1);
            }
            public int Empty(int k){return GetIndexedOr(EmptyIndex<int,int>(),1/k,42);}
            public int Late(int k){
                var d=SetIndexed(EmptyIndex<int,int>(),0,123);
                d=SetIndexed(d,1,1/k);
                return IndexFind(d,1);
            }
            """, "Counters.gv");
        var active = new GivePackage([index, app]);
        var pinned = new GivePackage([app], modules: [library]);
        Check(active.Model.Write().SequenceEqual(pinned.Model.Write()), "Static index changed between source and pin");
        foreach (var original in new[] { active.Model, GiveSpecialization.Apply(pinned.Model) })
        {
            var model = EntryPackage.Read(original.Write());
            var runners = model.Link(model.Exports, []).ToDictionary(e => e.Key, e =>
                new EntryRunner(e.Value, (_, _) => throw new Exception("Unexpected host")));
            foreach (bool reference in new[] { false, true })
            {
                object Invoke(string name, int n, IterationOptions? options = null)
                {
                    var r = runners["Counters." + name];
                    return reference ? r.RunChecked([n], default, options) : r.Run([n], default, options);
                }
                void Expect(string name, int n, int answer, int? quota = null)
                {
                    var visits = 0;
                    var result = Invoke(name, n, new(quota, e => { if (e.Phase == IterationPhase.Visit) visits++; }));
                    Check(result.Equals(answer), $"{name}({n}) got {result} instead of {answer}");
                    if (quota != null) Check(visits == quota, $"{name}({n}) made {visits} visits");
                }

                int[] keys = [-1, 6, 13, 20, 27, 34, 41, 14];
                for (int i = 0; i < keys.Length; i++)
                {
                    int k = keys[i], value = i == 7 ? 70 : i;
                    if (i < 7) Expect("Before", k, i, 7-i);
                    Expect("After", k, i, i == 0 ? 2 : 1);
                    Expect("Read", i, k);
                    Expect("Price", i, value);
                    Expect("Snapshots", k, value + 100 + i);
                    Throws<ContractException>(() => Invoke("Duplicate", k));
                }
                Expect("After", -16, -1, 3);
                Expect("After", 0, -1, 1);
                Throws<DivideByZeroException>(() => Invoke("Before", 14));
                Throws<ContractException>(() => Invoke("Missing", 123));
                Throws<ArgumentOutOfRangeException>(() => Invoke("Read", 8));
                Throws<IterationLimitException>(() => Invoke("Before", -1, new(6)));
                Expect("Minimum", int.MinValue, 0);
                Expect("Minimum", int.MaxValue, 64);
                Expect("Minimum", -1, -1);
                Expect("Empty", 0, 42, 0);
                Expect("Late", 0, 1);
                Expect("Sparse", 1000 * 17, 1000);
                Expect("Sparse", 1, -1);
            }
        }
    }

    private static void CheckBalances(SourceText index, GiveModule library, SourceText inventory, bool large)
    {
        const string entry = "Inventory.CountStock";
        var source = GivePackage.BindComponent<Movement[], Balance[]>(entry, [inventory, index]);
        var pinned = GivePackage.BindComponent<Movement[], Balance[]>(entry, [inventory], [library]);
        var rng = new Random(8717);
        foreach (var size in new[] { 0, 1, 6, 7, 8, 15, 16, 31, 32, 64, 127, 128, 255, 256, 257, 513, 1024 })
        {
            var input = Enumerable.Range(0, size)
                .Select(i => new Movement(new(i * 17 + 1), i % 13 - 6)).ToList();
            // Another pass uses already stored keys in a different order.
            for (int i = 0; i < size / 2; i++)
                input.Add(new(input[rng.Next(size)].Bin, rng.Next(-4, 5)));
            var rows = input.ToArray();
            var totals = rows.GroupBy(m => m.Bin).Select(g => new Balance(g.Key, g.Sum(m => m.Change))).ToArray();
            long? baseline = null;
            foreach (var app in new[] { source, pinned })
            foreach (bool reference in new[] { false, true })
            {
                long visits = 0;
                Balance[] Execute(IterationOptions options) => reference
                    ? app.RunChecked(rows, iterations: options)
                    : app.RunPrepared(rows, iterations: options);
                var saved = Execute(new(64 * rows.Length + 8, e =>
                {
                    if (e.Phase == IterationPhase.Visit) visits++;
                }));
                baseline ??= visits;
                Check(visits == baseline && saved.SequenceEqual(totals), $"Order or cost changed for {size} bins");
                if (size == 257)
                {
                    var unchanged = rows[0];
                    rows[0] = new(new(1), 73);
                    var updated = Execute(new(visits));
                    Check(saved.SequenceEqual(totals) && updated[0].Quantity == totals[0].Quantity + 73 - unchanged.Change,
                        "A later request changed a detached result");
                    rows[0] = unchanged;
                    Throws<IterationLimitException>(() => Execute(new(visits - 1)));
                    Throws<EntryCallLimitException>(() => app.TryRun(rows, reference, callLimit: 1));
                    using var cancel = new CancellationTokenSource();
                    try
                    {
                        app.TryRun(rows, reference, cancel.Token, new(observe: e =>
                        {
                            if (e.Phase == IterationPhase.Visit && e.Visits == 128) cancel.Cancel();
                        }));
                        throw new Exception("Expected cancellation");
                    }
                    catch (OperationCanceledException e) { Check(e.CancellationToken == cancel.Token, "Wrong token"); }
                    Check(Execute(new(visits)).SequenceEqual(totals), "Failed request changed the next count");
                }
            }
        }
        foreach (bool reference in new[] { false, true })
        {
            void Error(Movement[] rows, ScalarFailure expected) =>
                Check(pinned.TryRun(rows, reference) is ScalarResult<Balance[]>.Failure f && f.Kind == expected, "Wrong failure");
            Error([new(new(1), int.MaxValue), new(new(1), 1)], ScalarFailure.Overflow);
            Error([new(new(0), 1)], ScalarFailure.Contract);
            Error([new(new(1), int.MaxValue), new(new(1), 1), new(new(-1), 5)], ScalarFailure.Contract);
        }
        if (!large) return;
        const int n = 32768;
        var many = Enumerable.Range(0, n).Select(i => new Movement(new(i * 17 + 1), i % 13 - 6)).ToArray();
        foreach (bool reference in new[] { true, false })
        {
            var result = pinned.TryRun(many, reference, iterations: new(64 * n), callLimit: 64 * n);
            Check(result is ScalarResult<Balance[]>.Success ok &&
                  ok.Value.SequenceEqual(many.Select(m => new Balance(m.Bin, m.Change))), "Large index regression");
        }
        Console.WriteLine($"PASS {n} distinct typed bins in both modes");
    }
}
