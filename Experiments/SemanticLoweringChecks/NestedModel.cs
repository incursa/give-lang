// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text;
using Monad.Computation;
using Monad.MapExecution;
using Monad.ModelLanguage;

internal static partial class Program
{
    // The same computation as the imported Make, Pick and Relay calls,
    // constructed directly from typed operations without a source tree.
    private static void NestedModel()
    {
        const string entry = "Receiver.main";
        const ModelProfile profile = ModelProfile.OwnedEntries;
        static Activity Const(int id, int n) => new(id, Form.Constant, "Const", "int", [], [], [], Literal: n);
        static Activity Op(int id, string name, string type, params ImmutableArray<int> inputs) =>
            new(id, Form.Apply, name, type, inputs, [], []);
        ImmutableArray<Activity> body = [
            new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
            Const(2, 1), Op(3, "Add", "int", 1, 2),
            Const(4, 90), Const(5, 91), Op(6, "Record", Cell, 4, 5),
            Const(7, 42), Const(8, 99), Op(9, "Record", Cell, 3, 8),
            Op(10, "Record", Tray, 6, 7, 9),
            Op(11, "Field.3", Cell, 10), Op(12, "Field.0", "int", 11)
        ];
        EntryPackage Package(ImmutableArray<Activity> steps, EntryPackage? previous = null) =>
            new([new(entry, Plan.Create(steps, steps.Length))], [entry], previous);
        var original = Package(body);
        var model = Reopen(original, profile);
        Expect(model, entry, (7, 8), (-3, -2), (int.MaxValue, ScalarFailure.Overflow));
        var layout = RecordLayout.Ports(Tray).First().Layout;
        Check(layout.Fields is [{ Offset: 0, Port: Cell }, { Offset: 2, Port: "int" }, { Offset: 3, Port: Cell }] &&
            Enumerable.Range(0, layout.Leaves.Length).Select(layout.LeafPath)
                .SequenceEqual(["left.count", "left.code", "label", "right.count", "right.code"]), "Wrong leaf order");

        var left = body.SetItem(10, body[10] with { Name = "Field.0" });
        var changed = Package(left, model);
        Check(changed.Write().SequenceEqual(Package(left).Write()), "Stale projection after a model edit");
        Expect(Reopen(changed, profile), entry, (int.MaxValue, 90), (7, 90));
        Expect(model, entry, (int.MaxValue, ScalarFailure.Overflow), (7, 8));

        // The ordinal 2 points at the scalar label. Offsets 1 and 4 are
        // inside child products. None can serve as a direct Cell projection.
        foreach (var mutation in new[]
        {
            body[10] with { Name = "Field.1" }, body[10] with { Name = "Field.2" },
            body[10] with { Name = "Field.4" }, body[10] with { Name = "Field.5" },
            body[10] with { Name = "Field.03" }, body[10] with { Type = "int" },
            body[10] with { Type = Cell.Replace("Supply", "Elsewhere") },
            body[10] with { Type = Cell.Replace("Cell", "Twin") },
            body[8] with { Type = Cell.Replace("Cell", "Twin") },
            body[8] with { Type = Cell.Replace("Supply", "Elsewhere") },
            body[9] with { Inputs = [6, 9, 7] },
            body[9] with { Type = Tray.Replace("right.(Cell.count.int.code.int)", "right.(Cell.count.int.code.long)") },
            body[9] with { Type = Tray.Replace("right.", "left.") },
            body[9] with { Type = Tray.Replace("right.(Cell.count.int.code.int)", "right.(Cell.count.int.code.int:Supply)") }
        })
        {
            var invalid = body.SetItem(mutation.Id - 1, mutation);
            RejectModel(() => Package(invalid), mutation.Name + " on a new model");
            RejectModel(() => Package(invalid, model), mutation.Name + " on an edited model");
        }

        var verified = new CheckedModel(model, profile);
        var wire = Encoding.UTF8.GetString(model.Write()).Replace("Field.3", "Field.1");
        RejectModel(() => EntryPackage.Read(Encoding.UTF8.GetBytes(wire)), "interior offset in package");
        var listing = Encoding.UTF8.GetString(ModelText.Write(verified)).Replace("right: Supply.Cell", "right: i32");
        RejectModel(() => ModelText.Read(Encoding.UTF8.GetBytes(listing), profile), "scalar in place of nested assembly field");

        // This small compact type table uses one byte per field type.
        // Substitute the adjacent label's scalar type, keeping framing intact.
        var compact = CompactModel.Write(verified);
        int label = compact.AsSpan().IndexOf("label"u8);
        int right = compact.AsSpan().IndexOf("right"u8);
        Check(label >= 0 && right == label + 7 && compact[label + 5] != compact[right + 5], "Unexpected type table");
        compact[right + 5] = compact[label + 5];
        RejectModel(() => CompactModel.Read(compact, profile), "scalar in place of nested compact field");
    }

    private static void RejectModel(Action read, string reason)
    {
        try { read(); }
        catch (InvalidDataException) { checks++; return; }
        throw new Exception("Accepted " + reason);
    }
}
