// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class IndexedChecks
{
    private static void CheckEntryEdits(SourceText index, GiveModule library)
    {
        // The three orders exercise a collision at a hit, a miss into a
        // nonempty chain and a second independent edit of an old snapshot.
        const string source = """
            namespace Ticket;
            import Indexes;
            public int Update(int mode, int denominator) {
                var book = EmptyIndex<string,int>();
                book = AddName(book, "Aa", 0);
                book = AddName(book, "BB", 7);
                var key = if (mode == 0) { "Aa" } else {
                    if (mode == 1) { "BB" } else { "new" }
                };
                var slot = OpenName(book, key);
                var price = EntryOr(slot, 20 / denominator);
                var after = SetEntry(slot, price + 3);
                var sibling = SetEntry(slot, 21);
                var row = if (mode == 0) { 0 } else { if (mode == 1) { 1 } else { 2 } };
                if (mode == 3) { return IndexSize(after); }
                if (mode == 4) { return IndexedValueAt(sibling, 2); }
                return IndexedValueAt(after, row) * 1000
                    + IndexedValueAt(sibling, row) * 10
                    + IndexSize(book) + (if (EntryHasValue(slot)) { 1 } else { 0 });
            }
            """;
        // A caller cannot forge a location or change the searched key.
        foreach (string body in new[] {
            "return slot.row;",
            "return slot.code;",
            "return IndexSize<string,int>(slot.owner);",
            "return Length(slot.key);",
            "return EntryOr<string,int>(IndexEntry<string,int>(book, key, 0, 0), 1);"
        })
        {
            var invalid = new SourceText(source[..source.IndexOf("var price", StringComparison.Ordinal)] + body + "}", "Invalid.gv");
            Throws<InvalidDataException>(() => new GivePackage([index, invalid], entries: ["Ticket.Update"]), "GV2090");
            Throws<InvalidDataException>(() => new GivePackage([invalid], modules: [library], entries: ["Ticket.Update"]), "GV2090");
        }
        foreach (bool spelled in new[] { false, true })
        {
            var text = spelled ? source.Replace("OpenName(", "OpenName<int>(")
                .Replace("SetEntry(", "SetEntry<string,int>(")
                .Replace("EntryOr(", "EntryOr<string,int>(")
                .Replace("EntryHasValue(", "EntryHasValue<string,int>(") : source;
            foreach (var model in Variants(text))
            {
                var runner = new EntryRunner(model.Link(["Ticket.Update"], [])["Ticket.Update"],
                    (_, _) => throw new Exception("No provider expected"));
                var emitted = CompiledColumns.Compile(model);
                foreach (var invoke in new Func<int,int,object>[]
                {
                    (m,d) => runner.RunChecked([m,d]), (m,d) => runner.Run([m,d]),
                    (m,d) => emitted.Run([m,d])
                })
                {
                    Check(invoke(0,0).Equals(3213), "zero was treated as missing");
                    Check(invoke(1,0).Equals(10213), "colliding key changed");
                    Check(invoke(2,2).Equals(13212), "missing key or old snapshot");
                    Throws<DivideByZeroException>(() => invoke(2,0));
                    Check(invoke(3,0).Equals(3) && invoke(4,0).Equals(21), "unused fallback was forced");
                }
            }
        }

        // A full-width key, a signed ordinal and an ordinary int can each
        // share a bucket with another key without changing equality.
        const string identity = """
            namespace Ticket;
            import Indexes;
            private record Bin { int number; equality(number); ordinal(number); }
            public int Update(int value) {
                var book = EmptyIndex<Bin,int>();
                book = SetEntry(OpenIndexed(book, Bin(1)), 4);
                book = SetEntry(OpenIndexed(book, Bin(8)), 9);
                var selected = OpenIndexed(book, Bin(value));
                var next = SetEntry(selected, EntryOr(selected, 10) + 3);
                return IndexSize(next) * 100 + GetIndexedOr(next, Bin(value), 0);
            }
            """;
        var numbers = identity.Replace("Bin,int", "int,int").Replace("Bin(1)", "1")
            .Replace("Bin(8)", "8").Replace("Bin(value)", "value");
        var wide = numbers.Replace("EmptyIndex<int,int>", "EmptyIndex<ulong,int>")
            .Replace("OpenIndexed(book, 1)", "OpenWord(book, 9007199254740993UL)")
            .Replace("OpenIndexed(book, 8)", "OpenWord(book, 9007201402224640UL)")
            .Replace("public int Update", """
                private ulong Id(int value) {
                    if (value == 1) { return 9007199254740993UL; }
                    if (value == 8) { return 9007201402224640UL; }
                    return 9007199254740992UL;
                }
                public int Update
                """)
            .Replace("OpenIndexed(book, value)", "OpenWord(book, Id(value))")
            .Replace("GetIndexedOr(next, value, 0)", "GetWordOr(next, Id(value), 0)");
        foreach (var text in new[] {identity, numbers, wide})
        foreach (var saved in Variants(text))
        {
            var link = saved.Link(["Ticket.Update"], [])["Ticket.Update"];
            var r = new EntryRunner(link, (_, _) => throw new Exception("Unexpected host"));
            var suspended = new AsyncEntryRunner(link, (_, _, _) => throw new Exception("Unexpected host"));
            var compiled = CompiledColumns.Compile(saved);
            foreach (int v in new[] { int.MinValue, -6, 0, 1, 8, 15, int.MaxValue })
            foreach (object answer in new[] {r.Run([v]), r.RunChecked([v]), compiled.Run([v]),
                suspended.RunAsync([v]).GetAwaiter().GetResult(), suspended.RunCheckedAsync([v]).GetAwaiter().GetResult()})
                Check(answer.Equals(v switch { 1 => 207, 8 => 212, _ => 313 }), "Key identity or insertion failed");
        }
        const string once = """
            namespace Ticket;
            import Indexes;
            public int Update(int start) {
                var book = EmptyIndex<string,int>();
                book = AddName(book, "Aa", start);
                book = AddName(book, "BB", 7);
                var slot = OpenName(book, "Aa");
                var next = SetEntry(slot, EntryOr(slot, 0) + 3);
                return IndexedValueAt(next, 0);
            }
            """;
        var twice = once.Replace("var slot = OpenName(book, \"Aa\");", "")
            .Replace("SetEntry(slot, EntryOr(slot, 0)", "SetName(book, \"Aa\", GetNameOr(book, \"Aa\", 0)");
        foreach (var (one,two) in Variants(once).Zip(Variants(twice)))
        {
            long shortCost = CountVisits(one), longCost = CountVisits(two);
            // Two text scalars in Aa, then BB and Aa in its bucket.
            Check(longCost == shortCost + 4, $"Single lookup took {shortCost} visits, double lookup {longCost}");
        }

        long CountVisits(EntryPackage saved)
        {
            var runner = new EntryRunner(saved.Link(["Ticket.Update"], [])["Ticket.Update"],
                (_, _) => throw new Exception("No provider expected"));
            long visits = 0;
            Check(runner.RunChecked([8], default, new(observe: e =>
            {
                if (e.Phase == IterationPhase.Visit) visits++;
            })).Equals(11), "visit result");
            var emitted = CompiledColumns.Compile(saved);
            foreach (var invoke in new Func<IterationOptions, object>[]
            {
                options => runner.Run([8], default, options),
                options => runner.RunChecked([8], default, options),
                options => emitted.Run([8], iterations: options)
            })
            {
                Check(invoke(new(visits)).Equals(11), "entry edit exceeded measured visits");
                Throws<IterationLimitException>(() => invoke(new(visits - 1)));
            }
            return visits;
        }

        IEnumerable<EntryPackage> Variants(string text)
        {
            var app = new SourceText(text, "Ticket.gv");
            var direct = new GivePackage([index, app], entries:["Ticket.Update"]).Model;
            var sealedModel = new GivePackage([app], modules:[library], entries:["Ticket.Update"]).Model;
            Check(direct.Write().SequenceEqual(sealedModel.Write()), "Lookup changed across a pin");
            foreach (var model in new[] {direct, GiveSpecialization.Apply(sealedModel)})
                yield return EntryPackage.Read(model.Write());
        }
    }
}
