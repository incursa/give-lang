// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Computation;
using Monad.MapExecution;
using Monad.ModelLanguage;

namespace ModelLanguageChecks;

internal static partial class Program
{
    private static object Adversaries(CheckedModel quote, CheckedModel direct, string input)
    {
        int rejected = 0;
        void Reject(string label, Action check)
        {
            try { check(); }
            catch (InvalidDataException) { rejected++; return; }
            throw new InvalidOperationException($"Accepted invalid {label}.");
        }
        static string Listing(CheckedModel model) => Encoding.UTF8.GetString(ModelText.Write(model));
        string text = Listing(quote);
        void BadText(string before, string after, string? source = null)
        {
            string original = source ?? text;
            string changed = original.Replace(before, after, StringComparison.Ordinal);
            Require(original != changed, $"Missing mutation point '{before}'.");
            Reject(before, () => ModelText.Read(Encoding.UTF8.GetBytes(changed)));
        }
        BadText("give.model.0", "give.model.1");
        BadText("checked.entries.1", "wrapping.entries.1");
        BadText("add.checked", "add.wrapping");
        BadText("add.checked", "divide");
        BadText("add.checked(%1, %3)", "add.checked(%1)");
        BadText("add.checked(%1, %3)", "add.checked(%1, %3) proven");
        BadText("i32 = add", "i64 = add");
        BadText("i32 = const 5", "u32 = const 5");
        BadText("const 5", "const 2147483648");
        BadText("const -1", "const -2147483649");
        BadText("Publish(i32)", "Publish(i64)");
        BadText("when (+%2) previous", "previous");
        BadText("when (+%2) previous", "when (-%2) previous");
        BadText("complete (%5)", "complete (%2)");
        BadText("complete (%5)", "");
        BadText("result %7", "result %4");
        BadText("previous %2", "previous %3");
        BadText("previous %2", "");
        BadText("const 5", "const 5 after (%4)");
        BadText("call Pricing.Quote", "call Pricing.Missing");
        BadText("call Pricing.Quote", "call Api.Live");
        BadText("select(%2, %4, %6)", "select(%2, %7, %6)");
        BadText("export Api.Live", "export Api.Fixed");
        BadText("host.Header() -> i32 read", "host.Header() -> i32 read\nimport host.Header() -> i32 read");
        BadText("import host.Header", "import host.Unused() -> i32 pure\nimport host.Header");
        BadText("%4: i32 = add", "%3: i32 = add");
        BadText("const 5", "const 5 after (" + string.Join(",", Enumerable.Repeat("%1", 65)) + ")");
        BadText("Pricing.Quote", "Pricing." + new string('x', 200));
        BadText("join (%2, %3)", "join (%3)", Listing(direct));
        BadText("join (%2, %3)", "join (%3, %2)", Listing(direct));
        BadText("join ()", "", Listing(direct));
        BadText("ledger(left, right)", "ledger(left, left)", Listing(direct));
        BadText("when (-%1)", "when (%1)", Listing(direct));
        Reject("invalid UTF-8", () => ModelText.Read([.. ModelText.Write(quote), (byte)'#', 0xff]));
        var oversized = new byte[(16 << 20) + 1];
        Reject("large malformed text", () => ModelText.Read(oversized));
        Reject("large malformed binary", () => CompactModel.Read(oversized));

        // A compact model is canonical. A different valid program can be
        // accepted, but there must be no alternate encoding of the same fields.
        var helper = ReadFile(Path.Combine(input, "authored.gmb"));
        void BadByte(int index, byte value, string label)
        {
            byte[] bytes = [.. helper];
            Require(bytes[index] != value, label);
            bytes[index] = value;
            Reject(label, () => CompactModel.Read(bytes));
        }
        BadByte(3, 1, "version");
        BadByte(4, 2, "arithmetic profile");
        BadByte(7, 201, "name length");
        BadByte(8, 255, "non-ASCII name");
        BadByte(21, 2, "visibility");
        BadByte(22, 65, "parameter count");
        BadByte(23, 1, "mixed input widths");
        BadByte(23, 3, "type tag");
        BadByte(27, 31, "opcode");
        BadByte(29, 0x65, "unknown width on add");
        BadByte(32, 4, "self-reference");
        BadByte(33, 5, "unknown result");
        Reject("trailing byte", () => CompactModel.Read([.. helper, 0]));
        Reject("nonminimal varint", () => CompactModel.Read([.. helper[..5], 0x80, 0, .. helper[6..]]));
        Reject("overflowing varint", () => CompactModel.Read([.. helper[..5], 255, 255, 255, 255, 16]));
        Reject("missing group predecessor", () =>
        {
            var bytes = CompactModel.Write(direct);
            int index = bytes.AsSpan().IndexOf(new byte[] { 8, 2, 2, 3 });
            Require(index >= 0, "Missing join mutation point.");
            bytes[index + 3] = 2;
            CompactModel.Read(bytes);
        });

        // The JSON reader remains unchanged. A raw body cannot enter either
        // checked reader and a linked library cannot lose its identity pins.
        Reject("bare plan", () => Load(Path.Combine(input, "legacy-plan.json")));
        var constant = Plan.Create([new(1, Form.Constant, "Const", "int", [], [], [], Literal: 5)], 1);
        var library = ScalarComposition.Create([new("K", new(constant))], [new("Lib.Value", ["K"])]);
        var package = quote.Package;
        Reject("linked library", () => new CheckedModel(new(package.Definitions, package.Exports, library: library)));
        var div = Plan.Create([constant.Steps[0].Activity, new(2, Form.Apply, "Div", "int", [1, 1], [], [])], 2);
        Reject("unsupported checked intrinsic", () => new CheckedModel(new([new("Api.Div", div)], ["Api.Div"])));

        // Bind gates separately from model decoding. Even a dormant input
        // requires the approved signature. Count any callback as a hard failure.
        var bindings = QuoteBindings();
        int callbacks = 0;
        void Run(LinkedEntry link) => new EntryRunner(link, (_, _) => ++callbacks).Run([]);
        Reject("private helper", () => package.Link(["Pricing.Quote"], bindings));
        Reject("unbound dormant import", () => Run(package.Link(["Api.Fixed"], bindings.RemoveAt(1))["Api.Fixed"]));
        Reject("wrong binding width", () => Run(package.Link(["Api.Fixed"],
            bindings.SetItem(1, new(new("host.Header", [], "long", Effect.Read))))["Api.Fixed"]));
        Reject("wrong receiver", () => Run(package.Link(["Api.Fixed"],
            bindings.SetItem(2, bindings[2] with { Scope = "other" }))["Api.Fixed"]));
        var links = package.Link(package.Exports, bindings);
        Reject("forged authority", () => Run(links["Api.Fixed"] with { Bindings = links["Api.Fixed"].Bindings.Remove("host.Header") }));
        Reject("wrong caller width", () => new EntryRunner(links["Api.Live"], (_, _) => ++callbacks).Run([42L]));
        Require(callbacks == 0, "Preflight invoked a callback.");

        var (truncated, invalid, valid) = Mutations(ModelProfile.CheckedEntries, helper,
            CompactModel.Write(quote), CompactModel.Write(direct));
        Console.WriteLine($"PASS {rejected} rejections, {truncated} truncations, {invalid} invalid and {valid} valid single-bit mutations");
        return new { rejected, truncated, invalid, valid, callbacks };
    }

    private static (int Truncated, int Invalid, int Valid) Mutations(ModelProfile profile, params byte[][] originals)
    {
        int truncated = 0, invalid = 0, valid = 0;
        foreach (var original in originals)
        {
            for (int i = 0; i < original.Length; i++)
            {
                try { CompactModel.Read(original.AsSpan(0, i), profile); }
                catch (InvalidDataException) { truncated++; continue; }
                throw new InvalidOperationException($"Accepted truncated binary at byte {i}.");
            }
            byte[] bytes = [.. original];
            for (int i = 0; i < bytes.Length; i++)
            for (int bit = 1; bit <= 128; bit <<= 1)
            {
                bytes[i] ^= (byte)bit;
                CheckedModel model;
                try { model = CompactModel.Read(bytes, profile); }
                catch (InvalidDataException) { invalid++; continue; }
                finally { bytes[i] = original[i]; }
                var encoded = CompactModel.Write(ModelText.Read(ModelText.Write(model), profile));
                Require(encoded.Length == original.Length && encoded[i] == (original[i] ^ bit) &&
                    encoded.AsSpan(0, i).SequenceEqual(original.AsSpan(0, i)) &&
                    encoded.AsSpan(i + 1).SequenceEqual(original.AsSpan(i + 1)), "Noncanonical accepted mutation.");
                valid++;
            }
        }
        return (truncated, invalid, valid);
    }
}
