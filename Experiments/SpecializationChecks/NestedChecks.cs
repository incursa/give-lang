// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

public static class NestedChecks
{
    private const string Source = """
        namespace Depot;
        private record Lot { int serialNo; int[] codes; int price; int units; }
        private record Crate { int[] notes; Lot item; int fee; }
        private record Load { int spare; Crate box; int zone; }
        private record ReturnSlip { int head; Lot item; int credit; }

        private const Load Stock = Load(777, Crate(Append(int[](), 300),
            Lot(66, Append(Append(int[](), 11), 19), 20, 3), 5), 4);
        private Load Dynamic(int n) {
            return Load(1/0, Crate(ReplaceAt(int[](), 0, 1),
                Lot(1/0, Append(int[](), n), n, 9), 8), 2);
        }
        private Load Pass(Load x) { return x; }
        private int Compute(Load x, bool count) {
            return if (count) { x.box.item.units } else { x.box.item.price + x.box.fee + x.zone };
        }
        public int Quote(int n) { return Compute(Pass(if (n==0) { Stock } else { Dynamic(n) }), false); }
        public int Quantity(int n) {
            var slip = ReturnSlip(1/0, Stock.box.item, n);
            return Compute(Pass(Dynamic(n)), true) + slip.item.units + slip.credit;
        }
        public int Code(int n) { return Stock.box.item.codes[n]; }
        public int Inspect(int n) { return Dynamic(n).spare; }
        public int Choice(int n) { return Compute(Stock, n>0); }
        public int ListCodes(int n) {
            var total=n;
            for (var i=0; i<Count(Stock.box.item.codes); i++) {
                total=10*total+Stock.box.item.codes[i];
            }
            return total;
        }
        public int Invalid(int n) { return Count(Dynamic(n).box.notes); }
        public int CodeFrom(int n) { return Dynamic(n).box.item.codes[0]; }

        public record Line { int code; int units; }
        public record Bill { int number; Line line; int charge; }
        private Bill Receipt(int n) { return Bill(n,Line(11,3),Quote(n)); }
        public Bill Publish(int n) { return Receipt(n); }
        public int Charge(int n) { return Receipt(n).charge; }
        public int External(Bill x) { return x.number; }

        private record Seal { int mark; int spare; int value; requires Allowed; }
        private bool Allowed(int mark,int spare,int value) { return mark>0; }
        public int Gated(int n) { return Seal(n,1/0,42).value; }

        private record Info { int ignored; int live; }
        private int Pick(bool flag) { return if (flag) { 42 } else { 7 }; }
        public int Stable(int n) {
            var x = Info(Pick(false), Pick(true));
            return x.live;
        }
        """;

    public static int Run()
    {
        int checks = 0;
        void Check(bool ok, string why)
        {
            if (!ok) throw new Exception(why);
            checks++;
        }

        var source = new SourceText(Source, "Depot.gv");
        static string Name(string name) => "Depot." + name;
        (EntryPackage Original, EntryPackage Reduced) Build(string[] entries, bool publish = false)
        {
            var bytes = new GivePackage([source], entries: [.. entries.Select(Name)],
                recordEntries: publish ? ["Depot.Publish"] : []).Model.Write();
            var original = EntryPackage.Read(bytes);
            var result = GiveSpecialization.Apply(original).Write();
            var reduced = EntryPackage.Read(result);
            Check(bytes.SequenceEqual(original.Write()), "Source package changed");
            Check(result.SequenceEqual(reduced.Write()), "Unstable model encoding");
            Check(result.SequenceEqual(GiveSpecialization.Apply(reduced).Write()),
                "Second specialization changed " + string.Join(", ", reduced.Exports));
            Check(original.Exports.SequenceEqual(reduced.Exports), "Export set changed");
            foreach (string name in original.Exports)
            {
                var before = original.Analyze(name);
                var after = reduced.Analyze(name);
                Check(before.Output == after.Output && before.Inputs.SequenceEqual(after.Inputs) &&
                    after.Requirements.IsEmpty, "Changed contract " + name);
            }
            return (original, reduced);
        }

        void Expect((EntryPackage Original, EntryPackage Reduced) pair, string entry,
            params (int Input, object Expected)[] cases)
        {
            string name = Name(entry);
            foreach (var model in new[] { pair.Original, pair.Reduced })
            {
                var runner = new EntryRunner(model.Link([name], [])[name], (_, _) => throw new Exception("Unexpected host"));
                foreach (var (input, expected) in cases)
                foreach (bool prepared in new[] { false, true })
                {
                    object actual;
                    try { actual = prepared ? runner.Run([input]) : runner.RunChecked([input]); }
                    catch (Exception e) when (ScalarRunner.Classify(e) != null) { actual = e.GetType(); }
                    if (actual is PublishedRecord bill)
                    {
                        Check(bill.Type == "Bill" && bill.Fields.Keys.SequenceEqual(["number","line","charge"]),
                            "Changed public Bill");
                        var line = (PublishedRecord)bill.Fields["line"];
                        Check(line.Type == "Line" && line.Fields.Keys.SequenceEqual(["code","units"]),
                            "Changed nested Line");
                        actual = ((int)bill.Fields["number"], (int)line.Fields["code"],
                            (int)line.Fields["units"], (int)bill.Fields["charge"]);
                    }
                    Check(expected.Equals(actual), $"{name}({input}), prepared={prepared}, " +
                        $"specialized={model == pair.Reduced}, expected {expected}, got {actual}");
                }
            }
        }

        // Check the flattened offsets used on the wire, including child widths.
        void Layout(EntryPackage model, string type, params string[] expected)
        {
            var ports = model.Definitions.SelectMany(d => d.Plan.Steps).Select(s => s.Activity.Type)
                .Where(t => t.StartsWith($"record.{type}.", StringComparison.Ordinal)).Distinct().ToArray();
            Check(ports.Length == 1, $"Expected one physical {type} layout");
            var layout = RecordLayout.Ports(ports.Single()).First();
            Check(layout.Origin == "@unit.Depot" &&
                  layout.Layout.Fields.Select(f => $"{f.Name}@{f.Offset}").SequenceEqual(expected), ports.Single());
        }

        var overflow = typeof(OverflowException);
        var bounds = typeof(ArgumentOutOfRangeException);
        var quote = Build(["Quote"]);
        Layout(quote.Original, "Load", "spare@0", "box@1", "zone@7");
        Layout(quote.Reduced, "Load", "box@0", "zone@2");
        Layout(quote.Reduced, "Crate", "item@0", "fee@1");
        Layout(quote.Reduced, "Lot", "price@0");
        Check(quote.Original.ConstantBytes > 0 && quote.Reduced.ConstantBytes == 0 &&
              !quote.Reduced.UsesColumns, "Dropped arrays kept an initializer or access");
        Expect(quote, "Quote", (0,29), (3,13), (-10,0), (int.MinValue,int.MinValue+10), (int.MaxValue,overflow));

        // The two callers pass different flags to Compute. The same Lot is
        // also carried by a differently shaped ReturnSlip.
        var joined = Build(["Quantity","Quote"]);
        Layout(joined.Reduced, "Lot", "price@0", "units@1");
        Layout(joined.Reduced, "ReturnSlip", "item@0", "credit@2");
        Layout(joined.Reduced, "Load", "box@0", "zone@3");
        Expect(joined, "Quantity", (0,12), (-1,11), (int.MaxValue,overflow));
        Expect(joined, "Quote", (0,29), (-5,5));
        var reverse = Build(["Quote","Quantity"]);
        Check(joined.Reduced.Write().SequenceEqual(reverse.Reduced.Write()), "Root order changed the union");

        // A run-time flag has no constant fact. Retain both choices even
        // without conflicting constant callers.
        var dynamic = Build(["Choice","Gated"]);
        Expect(dynamic, "Choice", (-1,29), (0,29), (1,3));
        Expect(dynamic, "Gated", (0,typeof(ContractException)), (1,42));

        var mixed = Build(["Quote","Quantity","Inspect","Invalid","Choice","Code","CodeFrom","ListCodes"]);
        Layout(mixed.Reduced, "Lot", "codes@0", "price@1", "units@2");
        Expect(mixed, "Quote", (0,29), (5,15));
        Expect(mixed, "Quantity", (0,12), (5,17));
        Expect(mixed, "Choice", (0,29), (1,3));
        Expect(mixed, "Code", (-1,bounds), (0,11), (1,19), (2,bounds));
        Expect(mixed, "CodeFrom", (int.MinValue,int.MinValue), (int.MaxValue,int.MaxValue));
        Expect(mixed, "ListCodes", (0,129), (1,229), (int.MaxValue,overflow));
        Expect(mixed, "Inspect", (0,typeof(DivideByZeroException)));
        Expect(mixed, "Invalid", (0,bounds));

        // A record used privately may shrink. Publishing its full result
        // preserves the nested signature and every value in declaration order.
        var charge = Build(["Charge"]);
        Layout(charge.Reduced, "Bill", "charge@0");
        Expect(charge, "Charge", (0,29), (5,15));
        var published = Build(["Charge"], true);
        Layout(published.Reduced, "Bill", "number@0", "line@1", "charge@3");
        Layout(published.Reduced, "Line", "code@0", "units@1");
        Expect(published, "Charge", (0,29), (5,15));
        Expect(published, "Publish", (0,(0,11,3,29)), (5,(5,11,3,15)), (int.MaxValue,overflow));

        // Dropping the ignored field removes the only false caller. Running
        // branch simplification only before layout pruning leaves a second
        // specialization able to change Pick again.
        var stable = Build(["Stable"]);
        Layout(stable.Reduced, "Info", "live@0");
        Expect(stable, "Stable", (0,42), (int.MaxValue,42));

        // A callable record parameter does not create public ingress.
        try { _ = new GivePackage([source], entries: ["Depot.External"]); }
        catch (InvalidDataException e) when (e.Message.Contains("Depot.External", StringComparison.Ordinal))
        {
            checks++;
            return checks;
        }
        throw new Exception("Published a record parameter as a scalar entry");
    }
}
