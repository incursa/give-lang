// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Json;
using Monad.Computation;
using Monad.MapExecution;

// Construct the ports and slots without a compiler. Every negative must be
// detected by the consumer, including in a body with no path from the export.
internal static class PrivateFieldChecks
{
    private const string Root = "Stock.main";
    private const string Inches = "record.Inches.amount.int@unit.Length";
    private const string Local = "record.Inches.amount.int@unit.Stock";
    private const string Other = "record.Millimetres.amount.int@unit.Length";
    private const string Box = "record.Offcut.length.(Inches.amount.int:Length)@unit.Stock";
    private const string Version = "give.entries.v19";

    private static Activity Arg(int id = 1, string type = "int") =>
        new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);
    private static Activity Op(int id, string name, string type, params int[] inputs) =>
        new(id, Form.Apply, name, type, [.. inputs], [], []);
    private static Activity Record(int id, string type, params int[] inputs) =>
        Op(id, "Record", type, inputs);

    internal static void Test()
    {
        int checks = 0;
        void Check(bool condition, string reason)
        {
            if (!condition) throw new Exception(reason);
            checks++;
        }
        void Refuse(string reason, Action build)
        {
            try { build(); }
            catch (InvalidDataException) { checks++; return; }
            throw new Exception("Accepted " + reason);
        }
        void Relabel(EntryPackage model, string version)
        {
            var json = Encoding.UTF8.GetString(model.Write());
            Refuse("relabel " + model.Version + " to " + version,
                () => EntryPackage.Read(Encoding.UTF8.GetBytes(json.Replace(model.Version, version))));
        }

        var convert = new NamedPlan("Length.ToTenths", Plan.Create([
            Arg(1, Inches), Op(2, "Field.0", "int", 1),
            new(3, Form.Constant, "Const", "int", [], [], [], Literal: 254), Op(4, "Mul", "int", 2, 3)
        ], 4));
        EntryPackage Package(Plan body, params NamedPlan[] extra) =>
            new([convert, new(Root, body), .. extra], [Root]);
        Plan Route(string item = Inches, string projected = Inches, string outer = Box) => Plan.Create([
            Arg(), Record(2, item, 1), Record(3, outer, 2), Op(4, "Field.0", projected, 3),
            Op(5, "call.Length.ToTenths", "int", 4)
        ], 5);
        void Verify(EntryPackage package, int expected)
        {
            var wire = package.Write();
            var restored = EntryPackage.Read(wire);
            Check(restored.Write().SequenceEqual(wire) && restored.Version == Version &&
                restored.UsesForeignFields, "Lost the record profile on reload.");
            var runner = new EntryRunner(restored.Link([Root], [])[Root], (_, _) => throw new Exception("Host call."));
            Check(runner.RunChecked([12]).Equals(expected) && runner.Run([12]).Equals(expected),
                "Wrong field or owner.");
        }

        var model = Package(Route());
        Verify(model, 3048);
        Check(model.OperationsVersion == "give.entries.v3", "A layout changed the operations.");
        Refuse("different constructor owner", () => Package(Route(Local)));
        Refuse("different projection owner", () => Package(Route(Inches, Local)));
        Refuse("different constructor name", () => Package(Route(Other)));
        Refuse("different projection name", () => Package(Route(Inches, Other)));
        Refuse("wrong name at conversion", () => Package(Route(Other, Other, Box.Replace("Inches", "Millimetres"))));
        Refuse("wrong unit at conversion", () => Package(Route(Local, Local, Box.Replace(":Length", ""))));

        // Re-root every projection. In the second case the grandchild belongs
        // to Stock again and its qualifier must survive the first projection.
        foreach (bool back in new[] { false, true })
        {
            string child = back ? Local : Inches;
            string part = "Reel.value.(Inches.amount.int" + (back ? ":Stock" : "") + ")";
            string middle = "record." + part + "@unit.Length";
            string top = "record.Shelf.item.(" + part + ":Length)@unit.Stock";
            var ports = RecordLayout.Ports(top).ToArray();
            Check(ports.Length == 3 && ports[1].Port == middle && ports[2].Port == child &&
                ports[1].Layout.Fields.Single().Port == child, "Incorrect owner inheritance.");
            Verify(Package(Plan.Create([
                Arg(), Record(2, child, 1), Record(3, middle, 2), Record(4, top, 3),
                Op(5, "Field.0", middle, 4), Op(6, "Field.0", child, 5),
                Op(7, back ? "Field.0" : "call.Length.ToTenths", "int", 6)
            ], 7)), back ? 12 : 3048);
        }

        string descriptor = Box.Split('@')[0];
        Refuse("anonymous", () => RecordLayout.Parse(descriptor));
        Refuse("digest origin", () => RecordLayout.Ports(descriptor + "@" + new string('a', 64)).ToArray());
        foreach (string owner in new[] { "", "Stock", "9foo", "Other.", "Length..A", "_a:_b",
                     "Length@unit.Stock", "_a/_b", new string('A', 201) })
            Refuse("unit " + owner, () => RecordLayout.Ports(Box.Replace(":Length", ":" + owner)).ToArray());
        foreach (string bad in new[]
        {
            "record.Shelf.a.(Reel.x.(Inches.amount.int:Length):Length)@unit.Stock",
            "record.Shelf.a.(Length.x.int:A).b.(Length.y.int:A)@unit.B",
            "record.Shelf.a.(Length.x.(X.a.int:C):A).b.(Length.x.(X.a.int:D):A)@unit.B"
        }) Refuse(bad, () => RecordLayout.Ports(bad).ToArray());
        Check(RecordLayout.Ports("record.Shelf.a.(Length.x.int:A).b.(Length.y.int:B)@unit.C").Count() == 3,
            "Combined two owners of the same name.");
        Refuse("conflicting dormant layout", () => Package(Route(), new NamedPlan("X.Hidden",
            Plan.Create([Arg(), Record(2, "record.Inches.height.int@unit.Length", 1)], 2))));

        var product = new NamedPlan(Root, Plan.Create([Arg(), Record(2, Inches, 1), Record(3, Box, 2)], 3));
        Refuse("published result", () => new EntryPackage([product], [Root], null, null, [new(Root, ["int"], Box)]));
        var review = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = "give.effects.v1", export = Root, inputs = new[] { "int" }, output = Box, operations = Array.Empty<int>()
        });
        Refuse("effect signature", () => EntryEffectContract.Read(review));
        Refuse("host argument", () => Package(Plan.Create([
            Arg(), Record(2, Inches, 1), Record(3, Box, 2), Op(4, "host.Use", "int", 3) with { Effect = Effect.Read }
        ], 4)));

        for (int i = 1; i <= 18; i++) Relabel(model, "give.entries.v" + i);
        Relabel(model, EntryPackage.WideSchema);
        var scalar = new NamedPlan("Stock.Identity", Plan.Create([Arg()], 1));
        Relabel(new EntryPackage([scalar], [scalar.Name]), Version);
        var dormant = new EntryPackage([.. model.Definitions, scalar], [scalar.Name]);
        Check(EntryPackage.Read(dormant.Write()).Version == Version, "Missed dormant profile.");
        Relabel(dormant, "give.entries.v3");

        string wide = "record.Wide" + string.Concat(Enumerable.Range(0, 65).Select(i => ".f" + i + ".int")) + "@unit.Shelf";
        var large = new NamedPlan("Wide.Make", Plan.Create([Arg(), Record(2, wide, Enumerable.Repeat(1, 65).ToArray())], 2));
        var plus = new NamedPlan("Sum.Step", Plan.Create([Arg(), Arg(2), Op(3, "Add", "int", 1, 2)], 3));
        var fold = new NamedPlan("Sum.Use", Plan.Create([Arg(), Arg(2), Op(3, "Fold.Sum.Step", "int", 1, 2)], 3));
        foreach (var more in new[] { new[] { large }, new[] { plus, fold }, new[] { large, plus, fold } })
        {
            var mixed = Package(Route(), more);
            Verify(mixed, 3048);
            Relabel(mixed, EntryPackage.WideSchema);
            Relabel(mixed, EntryPackage.FoldSchema);
        }
        Console.WriteLine($"PASS {checks} private field owner checks");
    }
}
