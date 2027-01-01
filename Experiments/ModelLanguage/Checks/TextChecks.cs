// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Computation;
using Monad.MapExecution;
using Monad.ModelLanguage;

namespace ModelLanguageChecks;

internal static partial class Program
{
    private static void CheckText(string path, string output)
    {
        const ModelProfile profile = ModelProfile.TextEntries;
        static CheckedModel Parse(string text) => ModelText.Read(Encoding.UTF8.GetBytes(text), profile);
        static void Invalid(Action read, string why)
        {
            try { read(); }
            catch (InvalidDataException) { return; }
            throw new Exception("Accepted " + why);
        }

        var original = RoundTrip(path, output, profile);
        byte[] bytes = CompactModel.Write(original);
        string source = Encoding.UTF8.GetString(ModelText.Write(original));
        Require(source == File.ReadAllText(path), "Words listing changed.");
        foreach (var prior in new[] { ModelProfile.CheckedEntries, ModelProfile.OwnedEntries, ModelProfile.LinkedEntries })
        {
            Invalid(() => CompactModel.Read(bytes, prior), "text by old binary profile");
            Invalid(() => ModelText.Read(ModelText.Write(original), prior), "text by old source profile");
            Invalid(() => new CheckedModel(original.Package, prior), "text by old builder");
        }
        var provider = new HostBinding(original.Imports.Single(), "stdout");
        foreach (string value in new[] { "Hi, 💡!", "", " #\0\"\\\b\r\n\t", "é", "e\u0301", "\ufeff\u2029\U0010ffff",
            new string('λ', 64), new string('a', 16384), new string('\0', 65537) })
        {
            var model = Parse(source.Replace("\"Hi, 💡!\"", System.Text.Json.JsonSerializer.Serialize(value)));
            var restored = Parse(Encoding.UTF8.GetString(ModelText.Write(CompactModel.Read(CompactModel.Write(model), profile))));
            Require(model.Package.Write().SequenceEqual(restored.Package.Write()), "String identity changed.");
            foreach (bool guided in new[] { false, true })
            {
                List<string> writes = [];
                var linked = restored.Package.Link(["Words.main"], [provider])["Words.main"];
                var runner = new EntryRunner(linked, (_, args) => { writes.Add((string)args[0]); return 0; });
                var status = guided ? runner.Run([]) : runner.RunChecked([]);
                Require(status.Equals(0) && writes.SequenceEqual([value]), "Literal or write order changed.");
            }
        }

        const string linkedText = """
            give.model.0 checked.text.1
            part Message
              main() -> text
                %1: text = text "from the library"
                result %1
              end
            end
            route Letters.Greet(Message)
            export Words.Show() -> text
              %1: text = use Letters.Greet()
              result %1
            end
            """;
        var library = Parse(linkedText);
        foreach (var m in new[] { CompactModel.Read(CompactModel.Write(library), profile),
            ModelText.Read(ModelText.Write(library), profile) })
        {
            var run = new EntryRunner(m.Package.Link(["Words.Show"], [])["Words.Show"], (_, _) => throw new Exception());
            Require(m.Package.Write().SequenceEqual(library.Package.Write()) &&
                run.Run([]).Equals("from the library") && run.RunChecked([]).Equals("from the library"), "Lost library.");
        }
        foreach (var token in new[] { "null", "123", "\"\\ud800\"", "\"\\udc00\"", "\"a\nb\"", "\"\\q\"", "\"" })
            Invalid(() => Parse(source.Replace("\"Hi, 💡!\"", token)), "bad string " + token);
        Invalid(() => Parse(source.Replace("  complete (%2)\n", "")), "missing write root");
        Invalid(() => Parse(source.Replace("%1: text", "%1: i32")), "wrong literal type");
        int at = bytes.AsSpan().IndexOf("Hi, 💡!"u8);
        Require(at > 0 && bytes[at - 1] == 9 && bytes[at - 3] == 78, "Expected opcode and UTF-8 length.");
        foreach (byte[] bad in new byte[][] { [0xC0, 0x80], [0xed, 0xa0, 0x80], [0xf4, 0x90, 0x80, 0x80] })
        {
            var candidate = bytes.ToArray();
            bad.CopyTo(candidate, at);
            Invalid(() => CompactModel.Read(candidate, profile), "invalid Unicode");
        }
        Invalid(() => CompactModel.Read([.. bytes[..(at - 1)], 0x89, 0, .. bytes[at..]], profile), "nonminimal length");
        Invalid(() => CompactModel.Read([.. bytes[..(at - 1)], 0x81, 0x80, 0x40], profile), "excessive length");
        var (truncated, invalid, valid) = Mutations(profile, bytes);
        Console.WriteLine($"PASS text model, {truncated} proper prefixes, {invalid} rejected and {valid} canonical single-bit edits");
    }
}
