// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Computation;
using Monad.ModelLanguage;

namespace ModelLanguageChecks;

internal static partial class Program
{
    private static void OwnedAdversaries(CheckedModel guests, CheckedModel send, CheckedModel numeric, string input)
    {
        int errors = 0;
        void Reject(string label, Action action)
        {
            try { action(); }
            catch (InvalidDataException) { errors++; return; }
            throw new InvalidOperationException($"Accepted invalid {label}.");
        }
        // The v19 wire preserves units on nested fields. No current assembler
        // profile has a spelling for that edge, even on unused records.
        const string child = "record.Inches.amount.int@unit.Length";
        const string outer = "record.Cut.item.(Inches.amount.int:Length)@unit.Stock";
        var body = Plan.Create([
            new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
            new(2, Form.Apply, "Record", child, [1], [], []),
            new(3, Form.Apply, "Record", outer, [2], [], [])
        ], 1);
        var package = new EntryPackage([new("Stock.main", body)], ["Stock.main"]);
        Require(package.UsesForeignFields, "Missing private field owner.");
        foreach (var profile in Enum.GetValues<ModelProfile>())
            Reject("foreign field in " + profile, () => new CheckedModel(package, profile));

        string listing = ListingOf(send);
        void Invalid(string before, string after)
        {
            string changed = listing.Replace(before, after);
            Require(listing != changed, $"Expected '{before}' in receipt model.");
            Reject(before, () => Assemble(changed));
        }
        Reject("numeric reading owned text", () => ModelText.Read(ModelText.Write(send)));
        Reject("numeric reading owned bytes", () => CompactModel.Read(CompactModel.Write(send)));
        Reject("owned reading numeric text", () => Assemble(ListingOf(numeric)));
        Reject("owned reading numeric bytes", () => CompactModel.Read(CompactModel.Write(numeric), OwnedProfile));
        Reject("unknown profile", () => new CheckedModel(guests.Package, (ModelProfile)byte.MaxValue));
        Reject("legacy plan", () => Load(Path.Combine(input, "legacy-plan.json"), OwnedProfile));
        Reject("owned op in numeric profile", () => ModelText.Read("""
            give.model.0 checked.entries.1
            export A.F(%1: i32) -> i32 %2: i32 = div.checked(%1, %1) result %2 end
            """u8));
        var constant = Plan.Create([new(1, Form.Constant, "Const", "int", [], [], [], Literal: 5)], 1);
        var library = ScalarComposition.Create([new("K", new(constant))], [new("Lib.Value", ["K"])]);
        Reject("library pins", () => new CheckedModel(
            new(send.Package.Definitions, send.Package.Exports, library: library), OwnedProfile));
        Invalid("checked.owned.1", "wrapping.owned.1");
        Invalid("record Store.Line", "record Store.Unused(X: i32)\nrecord Store.Line");
        Invalid("record Store.Line", "record Store.Line(X: i32)\nrecord Store.Line");
        Invalid("record Store.Line", "record Line");
        Invalid("record Store.Line", "record Store..Line");
        Invalid("record Store.Line", "record Store.1Line");
        Invalid("Quantity: i32", "UnitPrice: i32");
        Invalid("Quantity: i32", "Bad.Key: i32");
        Invalid("Item: Store.Line", "Item: Store.Invoice");
        Invalid("Store.Invoice", "Other.Invoice");
        Invalid("field Note", "field Missing");
        Invalid("field Note", "field Attachment");
        Invalid("field Item(%1)", "field Item(%2)");
        Invalid("field Note(%11)", "field Note(%10)");
        Invalid("field Note(%11)", "field Note(%11, %10)");
        Invalid("make(%8, %9, %10)", "make(%8, %10, %9)");
        Invalid("invoke host.Attachment()", "invoke host.Note()");
        Invalid("host.Attachment() -> bytes", "host.Attachment() -> Store.Invoice");
        Invalid("private Store.Price", "export Store.Price");
        Invalid("mul.checked", "mul.wrapping");
        Invalid("complete (%18)", "");
        Invalid("previous %17", "previous %16");
        Invalid("after (%6)", "after (%11)");
        Invalid("Store.Price(%11)", "Store.Price(%8)");
        const string header = "give.model.0 checked.owned.1\n";
        string Body(string type, string key) =>
            $"private X.Read(%1: {type}) -> i32 %2: i32 = field {key}(%1) result %2 end\n" +
            "export X.Id(%1: i32) -> i32 result %1 end\n";
        string one = new('A', 200), two = new('B', 200), key = new('C', 200);
        string LongName(string owner, string record, string field) =>
            $"{header}record {owner}.{record}({field}: i32)\n" + Body(owner + "." + record, field);
        void Stable(string text)
        {
            var model = Assemble(text);
            foreach (var decoded in OwnedForms(model))
                Require(decoded.Package.Write().SequenceEqual(model.Package.Write()), "Changed a boundary model.");
        }
        Stable(LongName(one, two, key));
        Reject("owner length", () => Assemble(LongName(one + "a", "B", "C")));
        Reject("type length", () => Assemble(LongName("A", two + "b", "C")));
        Reject("field length", () => Assemble(LongName("A", "B", key + "c")));
        string Wide(int count) => header + "record X.Wide(" +
            string.Join(", ", Enumerable.Range(1, count).Select(i => $"f{i}: i32")) + ")\n" + Body("X.Wide", $"f{count}");
        Stable(Wide(64));
        Stable(Wide(65));
        Stable(Wide(256));
        Stable(Wide(257));
        string Nested(int depth)
        {
            var result = new StringBuilder(header).Append("record X.R1(X: i32)\n");
            for (int i = 2; i <= depth; i++) result.Append($"record X.R{i}(X: X.R{i - 1})\n");
            return result.Append($"private X.Id(%1: X.R{depth}) -> X.R{depth} result %1 end\n")
                .Append("export X.Main(%1: i32) -> i32 result %1 end\n").ToString();
        }
        Stable(Nested(16));
        Stable(Nested(32));
        Reject("record depth 33", () => Assemble(Nested(33)));
        Stable(Nested(2).Replace("record X.R1(X: i32)",
            "record X.R1(" + string.Join(", ", Enumerable.Range(1, 129).Select(i => $"x{i}: i32")) + ")")
            .Replace("X: X.R1)", "X: X.R1, Y: X.R1)"));
        // Independent record declarations can be reordered. The binary table is
        // canonical and must encode type codes above 127 as minimal varints.
        string[] names = [.. Enumerable.Range(0, 128).Select(i => $"X.R{i:D3}")];
        string Many(IEnumerable<string> order) => header +
            string.Concat(order.Select(n => $"record {n}(X: i32)\n")) +
            string.Concat(names.Select(n => $"private {n}Id(%1: {n}) -> {n} result %1 end\n")) +
            "export X.Main(%1: i32) -> i32 result %1 end\n";
        Stable(Many(names));
        byte[] sorted = CompactModel.Write(Assemble(Many(names)));
        Require(sorted.SequenceEqual(CompactModel.Write(Assemble(Many(names.Reverse())))), "Unstable declaration order.");
        int a = sorted.AsSpan().IndexOf("R000"u8), b = sorted.AsSpan().IndexOf("R001"u8);
        Require(a > 0 && b > a, "Missing record names.");
        (sorted[a + 3], sorted[b + 3]) = (sorted[b + 3], sorted[a + 3]);
        Reject("out-of-order records", () => CompactModel.Read(sorted, OwnedProfile));

        var bytes = CompactModel.Write(send);
        Reject("trailing data", () => CompactModel.Read([.. bytes, 0], OwnedProfile));
        Reject("overlong count", () => CompactModel.Read([.. bytes[..5], 0x82, 0, .. bytes[6..]], OwnedProfile));
        var (truncated, invalid, valid) = Mutations(OwnedProfile, bytes, CompactModel.Write(guests));
        Console.WriteLine($"PASS owned controls, {errors} rejected, {truncated} truncations, {invalid} invalid and {valid} valid single-bit mutations");
    }
}
