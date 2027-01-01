// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Computation;
using Monad.MapExecution;
using Monad.ModelLanguage;

namespace ModelLanguageChecks;

internal static partial class Program
{
    private static void CheckViews(string path, string output)
    {
        const ModelProfile profile = ModelProfile.ViewEntries;
        static CheckedModel Parse(string code) => ModelText.Read(Encoding.UTF8.GetBytes(code), profile);
        static void Invalid(Action read, string why)
        {
            try { read(); }
            catch (InvalidDataException) { return; }
            throw new Exception("Accepted " + why);
        }

        var window = RoundTrip(path, output, profile);
        string source = File.ReadAllText(path);
        Require(ListingOf(window) == source && window.Package.Version == EntryPackage.ViewSchema,
            "Expected the exact authored local view listing.");
        var bytes = CompactModel.Write(window);
        Require(bytes[4] == 6, "Wrong profile.");
        foreach (var earlier in Enum.GetValues<ModelProfile>().Where(p => p < profile))
        {
            Invalid(() => new CheckedModel(window.Package, earlier), "view body in earlier profile");
            Invalid(() => CompactModel.Read(bytes, earlier), "views as old bytes");
            Invalid(() => ModelText.Read(Encoding.UTF8.GetBytes(source), earlier), "views as old text");
            byte[] relabeled = [.. bytes];
            relabeled[4] = (byte)earlier;
            Invalid(() => CompactModel.Read(relabeled, earlier), "view body in relabeled bytes");
        }
        Invalid(() => ModelText.Read(Encoding.UTF8.GetBytes(source.Replace("checked.views", "checked.format")),
            ModelProfile.FormatEntries), "relabeled view body");
        Invalid(() => Parse(source.Replace("type t0 = \"view\"", "")), "missing descriptor");
        Invalid(() => Parse(source.Replace("\"view\"", "\"bytes\"")), "duplicate primitive");
        Invalid(() => Parse(source.Replace(" -> bytes", " -> t0").Replace("result %5", "result %4")), "view result");
        Invalid(() => Parse(source.Replace("%1: bytes", "%1: t0")), "view input");
        Invalid(() => Parse(source.Replace("retain(%4)", "retain(%1)")), "retain of owned bytes");
        Invalid(() => Parse(source.Replace("slice(%1, %2, %3)", "slice(%1, %2)")), "missing length");
        Invalid(() => Parse(source.Replace("slice(%1, %2, %3)", "slice(%1, %1, %3)")), "non-integer offset");
        Invalid(() => Parse(source.Replace("type t0 = \"view\"\n", "").Replace("  %4: t0 = slice(%1, %2, %3)\n", "")
            .Replace("%5: bytes = retain(%4)", "%4: bytes = copy(%1)").Replace("result %5", "result %4")),
            "unnecessary profile");

        const string linked = """
            give.model.0 checked.views.1
            type Window = "view"
            part Printer
              main(%1: i64) -> text
                %2: text = i64.format(%1)
                result %2
              end
            end
            route Buffers.Format(Printer)
            export Buffers.Size(%1: i64) -> i32
              %2: text = use Buffers.Format(%1)
              %3: bytes = utf8(%2)
              %4: i32 = const 0
              %5: i32 = byte.count(%3)
              %6: Window = slice(%3, %4, %5)
              %7: i32 = byte.count(%6)
              result %7
            end
            """;
        var mixed = Parse(linked);
        foreach (var model in new[] { window, mixed })
        foreach (var restored in new[] { CompactModel.Read(CompactModel.Write(model), profile),
            ModelText.Read(ModelText.Write(model), profile) })
        {
            var app = restored.Package;
            Require(app.Write().SequenceEqual(model.Package.Write()), "Views round trip changed package.");
            var name = app.Exports.Single();
            var runner = new EntryRunner(app.Link([name], [])[name], (_, _) => throw new Exception("Unexpected host"));
            foreach (bool guided in new[] { false, true })
            {
                object Run(params object[] args) => guided ? runner.Run(args) : runner.RunChecked(args);
                if (app.Library != null)
                {
                    Require(Run(long.MinValue).Equals(20), "linked i64.format and local view");
                    continue;
                }
                byte[] data = [1, 2, 3, 4];
                var selected = (byte[])Run(data, 1, 2);
                Require(selected.AsSpan().SequenceEqual(data.AsSpan(1, 2)), "wrong range");
                Array.Clear(selected);
                Require(data[1] == 2 && ((byte[])Run(data, 4, 0)).Length == 0, "ownership or empty end");
                foreach (var (i, count) in new[] { (-1, 0), (5, 0), (4, 1), (0, -1), (1, int.MaxValue) })
                {
                    try { Run(data, i, count); }
                    catch (Exception error) when (ScalarRunner.Classify(error) == ScalarFailure.Bounds) { continue; }
                    throw new Exception("Accepted invalid range");
                }
            }
        }
        var (truncated, invalid, valid) = Mutations(profile, bytes);
        Console.WriteLine($"PASS views model, {truncated} proper prefixes, {invalid} rejected and {valid} canonical single-bit edits");
    }
}
