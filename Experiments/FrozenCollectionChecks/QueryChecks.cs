// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Monad.Computation;
using Monad.Computation.Frozen;
using Schema = Monad.Computation.Frozen.FrozenCollectionSchema;

internal static class QueryChecks
{
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static byte[] Payload(Schema schema, FrozenItem item)
    {
        using var stream = new MemoryStream();
        var index = FrozenCollection.Create(stream, schema, [item]);
        stream.Position = 0;
        var table = FrozenTable.Load(stream, index.Pin, new());
        return table.Resolve(0, index.ReferenceAt(0)).ToArray();
    }

    private static FrozenTable Table(params (Schema Schema, byte[] Data)[] slots)
    {
        using var stream = new MemoryStream();
        var blobs = new Dictionary<string, byte[]>();
        var bindings = slots.Select(slot =>
        {
            var hash = Hash(slot.Data);
            blobs[hash] = slot.Data;
            return new FrozenBinding(new(slot.Data.Length, hash), slot.Schema.TypeId, 0, slot.Data.Length);
        }).ToArray();
        var index = FrozenTable.Create(stream, bindings, b => new MemoryStream(blobs[b.Sha256]), new());
        stream.Position = 0;
        return FrozenTable.Load(stream, index.Pin, new());
    }

    private static Activity Arg(string type) => new(1, Form.Argument, "Parameter", type, [], [], [], Literal: 0);
    private static Activity Call(int id, string op, string type, params int[] inputs) =>
        new(id, Form.Apply, op, type, [.. inputs], [], []);
    private static EntryPackage Reader(Plan plan) => new([new("Report.Run", plan)], ["Report.Run"]);

    public static void Test(FrozenShape price, FrozenRow row)
    {
        int checks = 0;
        void Check(bool ok, string why)
        {
            if (!ok) throw new Exception(why);
            checks++;
        }
        void Reject<T>(Action invalid) where T : Exception
        {
            try { invalid(); }
            catch (T) { checks++; return; }
            throw new Exception($"Expected {typeof(T).Name} at query check {checks+1}");
        }

        var intType = FrozenShape.Scalar("int");
        var text = FrozenShape.Scalar("text");
        var list = Schema.Array(intType);
        var map = Schema.Map(text, price);
        var set = Schema.Set(text);
        var a = Payload(list, new(3));
        var m = Payload(map, new("item", row));
        var s = Payload(set, new("item"));
        var table = Table((list, a), (map, m), (set, s), (list, a));
        ImmutableArray<Schema> schemas = [list, map, set, list];
        const string lookup = "host.Tables.C1.Get.amount.cents";
        const string output = "record.Reply.total.int@unit.Report";
        var plan = Plan.Create([
            Arg("text"), Call(2, lookup, "int", 1),
            Call(3, "host.Tables.C2.Contains", "bool", 1),
            Call(4, "host.Tables.C0.Count", "int"),
            Call(5, "host.Tables.C3.Get", "int", 4),
            Call(6, "host.Tables.C1.Contains", "bool", 1),
            Call(7, "Record", output, 2)
        ], 7);
        var package = new EntryPackage([new("Report.Run", plan)], ["Report.Run"], null, null,
            [new("Report.Run", ["text"], output)]);
        var query = FrozenQuery.Create(package, schemas, table.Index);
        byte[] bytes = query.Write();
        string canonical = Encoding.UTF8.GetString(bytes);
        Check(query.Pin == Hash(bytes) && !canonical.Contains("Pricing.Build", StringComparison.Ordinal), "Pin or deployed builder");
        var restored = FrozenQuery.Read(bytes, table.Index);
        Check(restored.Pin == query.Pin && restored.Write().SequenceEqual(bytes) &&
            restored.Entry == "Report.Run" && restored.Inputs is ["text"], "Query round trip");
        Check(restored.Schemas[1].MapValue!.TypeId == price.TypeId && restored.References[0] == restored.References[3],
            "Schema reconstruction");
        restored.Validate(table, query.Pin);
        var windows = restored.Open(table, query.Pin);
        Check(ReferenceEquals(windows[0], windows[3]) && (int)windows[0].At(0) == 3 &&
            windows[1].TryGet("item", out var found) && found is FrozenRow entry &&
            (int)((FrozenRow)entry["amount"])["cents"] == 375 && windows[2].Contains("item"), "Immutable alias");
        Reject<InvalidDataException>(() => restored.Package.Link([restored.Entry], []));
        Reject<InvalidDataException>(() => restored.Validate(table, Hash([])));
        Reject<InvalidDataException>(() => restored.Validate(table, query.Pin.ToUpperInvariant()));
        Reject<FrozenTableLimitException>(() => restored.Open(table, query.Pin, new(Count: 0)));
        Reject<OperationCanceledException>(() => restored.Open(table, query.Pin, cancellation: new(true)));
        Reject<InvalidDataException>(() => FrozenQuery.Create(package, [list], table.Index));
        Reject<InvalidDataException>(() => FrozenQuery.Create(package, [set, map, set, list], table.Index));

        // Mutable source and hostile access to each ImmutableArray backing store
        // must not change the approved program or future windows.
        ImmutableCollectionsMarshal.AsArray(schemas)![0] = map;
        ImmutableCollectionsMarshal.AsArray(query.Schemas)![0] = map;
        ImmutableCollectionsMarshal.AsArray(query.References)![0] = default;
        ImmutableCollectionsMarshal.AsArray(query.Inputs)![0] = "bad";
        ImmutableCollectionsMarshal.AsArray(query.Package.Exports)![0] = "Report.Bad";
        ImmutableCollectionsMarshal.AsArray(package.Exports)![0] = "Report.Bad";
        bytes.AsSpan().Clear();
        Check(query.Write().SequenceEqual(restored.Write()) && Hash(query.Write()) == restored.Pin &&
            query.Inputs is ["text"] && query.Package.Exports is ["Report.Run"] &&
            query.Schemas[0] == list && (int)query.Open(table, restored.Pin)[0].At(0) == 3, "Aliased query state");

        var scalar = Reader(Plan.Create([Arg("text"), Call(2, lookup, "int", 1)], 2));
        var only = FrozenQuery.Create(scalar, query.Schemas, table.Index);
        only.Validate(table, only.Pin);
        var damaged = m.ToArray();
        damaged[^1] = 0xff;
        var badTable = Table((list, a), (map, damaged), (set, s), (list, a));
        Reject<InvalidDataException>(() => only.Validate(badTable, only.Pin));
        Reject<InvalidDataException>(() => FrozenQuery.Read(only.Write(), badTable.Index));
        var dormant = Reader(Plan.Create([Arg("int")], 1));
        var repinned = FrozenQuery.Create(dormant, query.Schemas, badTable.Index);
        Reject<InvalidDataException>(() => repinned.Validate(badTable, repinned.Pin));

        var keyed = Schema.Map(intType, text);
        var lookupTable = Table((keyed, Payload(keyed, new(10, "east"))));
        var get = Reader(Plan.Create([Arg("int"), Call(2, "host.Tables.C0.Get", "text", 1)], 2));
        var keyedQuery = FrozenQuery.Create(get, [keyed], lookupTable.Index);
        var keyedSlot = FrozenQuery.Read(keyedQuery.Write(), lookupTable.Index).Open(lookupTable, keyedQuery.Pin)[0];
        Check(keyedSlot.TryGet(10, out var region) && (string)region == "east" &&
            !keyedSlot.TryGet(11, out _), "Scalar map lookup");
        var count = Reader(Plan.Create([Call(1, "host.Tables.C0.Count", "int")], 1));
        Check(FrozenQuery.Create(count, [keyed], lookupTable.Index).Inputs.IsEmpty, "Nullary count reader");

        var recordKeys = Schema.Set(price);
        var unsupported = Table((recordKeys, Payload(recordKeys, new(row))));
        Reject<InvalidDataException>(() => FrozenQuery.Create(scalar, [recordKeys], unsupported.Index));
        FrozenBlob blob = new(a.Length + 1, Hash([.. a, 0]));
        var overlap = FrozenIndex.Describe([new(blob, list.TypeId, 0, a.Length), new(blob, list.TypeId, 1, a.Length)], new());
        Reject<InvalidDataException>(() => FrozenQuery.Create(dormant, [list, list], overlap));

        // Two valid disjoint windows in one blob. Money is also nested inside Price.
        var money = price.Field("amount");
        var amounts = Schema.Array(money);
        var amount = Payload(amounts, new(row["amount"]));
        FrozenBlob pair = new(m.Length + amount.Length, Hash([.. m, .. amount]));
        FrozenIndex Pair(string typeId) => FrozenIndex.Describe(
            [new(pair, map.TypeId, 0, m.Length), new(pair, typeId, m.Length, amount.Length)], new());
        var good = Pair(amounts.TypeId);
        var two = FrozenQuery.Create(dormant, [map, amounts], good);
        Check(FrozenQuery.Read(two.Write(), good).Pin == two.Pin, "Consistent repeated nested layout");

        // Recompute both type hashes and the slot binding so stale hashes alone
        // cannot explain rejection of a second definition for the same Money.
        using var doc = JsonDocument.Parse(two.Write());
        string pin = doc.RootElement.GetProperty("slots")[1].GetProperty("item").GetProperty("producer").GetString()!;
        string ArrayId(string port)
        {
            static string Digest(params string[] fields) =>
                Hash(Encoding.UTF8.GetBytes("give.frozen.type.v1\0" + string.Join('\0', fields)));
            var shape = Digest("owned-tree-le.v1", "package." + pin, port);
            return Digest("collection-le.v1", "Array", shape, "");
        }
        Check(ArrayId(money.Port) == amounts.TypeId, "Independent type derivation");
        string conflict = money.Port.Replace("cents", "dollars");
        var forged = Pair(ArrayId(conflict));
        string wire = Encoding.UTF8.GetString(two.Write()).Replace(money.Port, conflict)
            .Replace(good.Pin, forged.Pin).Replace(amounts.TypeId, ArrayId(conflict))
            .Replace(good.ReferenceAt(1).Id, forged.ReferenceAt(1).Id);
        try { FrozenQuery.Read(Encoding.UTF8.GetBytes(wire), forged); throw new Exception("Conflicting nominal layout"); }
        catch (InvalidDataException e) when (e.Message.Contains("producer layouts", StringComparison.Ordinal)) { checks++; }

        void BadWire(string wire)
        {
            Check(wire != canonical, "Missing mutation");
            Reject<InvalidDataException>(() => FrozenQuery.Read(Encoding.UTF8.GetBytes(wire), table.Index));
        }
        BadWire(" " + canonical);
        BadWire(canonical[..^1]);
        BadWire(canonical.Replace("give.collections.v1", "give.collections.v2"));
        BadWire(canonical.Replace("\"slots\":", "\"unused\":0,\"slots\":"));
        BadWire(canonical.Replace("\"schema\":", "\"schema\":null,\"schema\":"));
        BadWire(canonical.Replace("\"kind\":\"Array\"", "\"kind\":\"Set\""));
        BadWire(canonical.Replace("Pricing", "Another"));
        BadWire(canonical.Replace("@unit.Pricing", "@unit.Bad..Owner"));
        BadWire(canonical.Replace("\"slots\":", "\"slots\":null,\"slots\":"));
        BadWire(canonical.Replace("\"producer\":\"", "\"producer\":\"a"));
        BadWire(canonical.Replace("\"producer\":", "\"producer\":null,\"old\":"));
        BadWire(canonical.Replace(query.References[1].Id, query.References[2].Id));
        BadWire(canonical.Replace("host.Tables.C1.Get.amount.cents", "host.Tables.C1.Get.amount.currency"));
        BadWire(canonical.Replace(lookup, "host.System.Execute"));
        BadWire(canonical.Replace("Report.Run", "Report..Bad"));
        Reject<InvalidDataException>(() => FrozenQuery.Read([0xff], table.Index));

        void Forbidden(EntryPackage invalid)
        {
            Reject<InvalidDataException>(() => FrozenQuery.Create(invalid, query.Schemas, table.Index));
            BadWire(canonical.Replace(Encoding.UTF8.GetString(restored.Package.Write()),
                Encoding.UTF8.GetString(invalid.Write()), StringComparison.Ordinal));
        }
        var constant = Plan.Create([Arg("int")], 1);
        Forbidden(new([new("Report.Run", constant), new("Report.Other", constant)], ["Report.Run", "Report.Other"]));
        var library = ScalarComposition.Create([new("Part.Id", new(constant))], [new("Lib.Id", ["Part.Id"])]);
        Forbidden(new([new("Report.Run", constant)], ["Report.Run"], library: library));
        foreach (string name in new[] { "host.Tables.C01.Get.amount.cents", "host.Tables.C4.Count",
            "host.Tables.C1.Get.amount", "host.Tables.C1.Get", "host.Tables.C1.Get.amount.Cents",
            "host.Tables.C1.Get.amount.cents.more", "host.Tables.C2.Get", "host.Tables.C1.Count",
            "host.Tables.C0.Get", "host.Tables.C1.Contains", "host.Private.Call" })
            Forbidden(Reader(Plan.Create([Arg("text"), Call(2, name, "int", 1)], 2)));
        Forbidden(Reader(Plan.Create([Arg("int"), Call(2, "host.Tables.C0.Contains", "bool", 1)], 2)));
        foreach (var bad in new[] {
            Call(2, "host.Unapproved.Call", "int", 1),
            Call(2, lookup, "int", 1) with { Effect = Effect.Read },
            Call(2, lookup, "int", 1) with { Effect = Effect.Ordered, Resource = "audit" },
            Call(2, lookup, "int", 1) with { Effect = Effect.Ordered, Resource = "audit", Groups = ["private"] } })
        {
            var hidden = Plan.Create([Arg("text"), bad], 1);
            Forbidden(Reader(hidden));
            Forbidden(new([new("Report.Run", constant), new("Report.Unused", hidden)], ["Report.Run"]));
        }
        Console.WriteLine($"PASS {checks} frozen query checks");
    }
}
