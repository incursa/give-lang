// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Computation;
using Monad.MapExecution;
using Monad.ModelLanguage;

namespace ModelLanguageChecks;

internal static partial class Program
{
    private static void CheckFormat(string path, string output)
    {
        const ModelProfile profile = ModelProfile.FormatEntries;
        static CheckedModel Parse(string source) => ModelText.Read(Encoding.UTF8.GetBytes(source), profile);
        static void Invalid(Action read, string why)
        {
            try { read(); }
            catch (InvalidDataException) { return; }
            throw new Exception("Accepted " + why);
        }

        var balance = RoundTrip(path, output, profile);
        string source = File.ReadAllText(path);
        Require(ListingOf(balance) == source && balance.Package.Version == EntryPackage.FormatSchema,
            "Expected the exact authored i64.format listing.");
        byte[] bytes = CompactModel.Write(balance);
        Require(bytes[4] == 5 && bytes.Contains((byte)79), "Unexpected format profile or opcode.");
        foreach (var old in new[] { ModelProfile.CheckedEntries, ModelProfile.OwnedEntries,
            ModelProfile.LinkedEntries, ModelProfile.TextEntries })
        {
            Invalid(() => CompactModel.Read(bytes, old), "format bytes by old profile");
            Invalid(() => ModelText.Read(ModelText.Write(balance), old), "format listing by old profile");
            Invalid(() => new CheckedModel(balance.Package, old), "format graph by old profile");
        }

        byte[] relabeled = [.. bytes];
        relabeled[4] = (byte)ModelProfile.TextEntries;
        Invalid(() => CompactModel.Read(relabeled, ModelProfile.TextEntries), "format opcode in text profile");
        Invalid(() => ModelText.Read(Encoding.UTF8.GetBytes(source.Replace("checked.format.1", "checked.text.1")),
            ModelProfile.TextEntries), "format in text vocabulary");
        Invalid(() => Parse(source.Replace("i64.format", "i32.format")), "mistyped input");
        Invalid(() => Parse(source.Replace("%3: text", "%3: i64")), "mistyped result");
        Invalid(() => Parse(source.Replace("i64.format(%1)", "i64.format()")), "wrong arity");
        Invalid(() => Parse(source.Replace("i64", "i32")), "unnecessary format profile");

        const string linked = """
            give.model.0 checked.format.1
            part Print
              main(%1: i64) -> text
                %2: text = i64.format(%1)
                result %2
              end
            end
            route Ledger.Show(Print)
            export Ledger.Balance(%1: i64) -> text
              %2: text = use Ledger.Show(%1)
              result %2
            end
            """;
        foreach (var (model, prefix) in new[] { (balance, "Balance: "), (Parse(linked), "") })
        foreach (var restored in new[] { CompactModel.Read(CompactModel.Write(model), profile),
            ModelText.Read(ModelText.Write(model), profile) })
        {
            Require(restored.Package.Write().SequenceEqual(model.Package.Write()), "Format round trip changed bytes.");
            var runner = new EntryRunner(restored.Package.Link(["Ledger.Balance"], [])["Ledger.Balance"],
                (_, _) => throw new Exception("Unexpected provider"));
            foreach (long n in new[] { long.MinValue, -1, 0, 1, 9_007_199_254_740_993, long.MaxValue })
            {
                string wanted = prefix + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
                Require(runner.RunChecked([n]).Equals(wanted) && runner.Run([n]).Equals(wanted), "i64.format");
            }
        }
        var (truncated, invalid, valid) = Mutations(profile, bytes);
        Console.WriteLine($"PASS format model, {truncated} proper prefixes, {invalid} rejected and {valid} canonical single-bit edits");
    }
}
