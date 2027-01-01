// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Monad.Computation;
using Monad.ModelLanguage;

namespace ModelLanguageChecks;

internal static partial class Program
{
    private static void Require(bool condition, string detail)
    {
        if (!condition) throw new InvalidOperationException(detail);
    }

    private static byte[] ReadFile(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > CheckedModel.MaxBytes) throw new InvalidDataException("Model exceeds the host byte array capacity.");
        byte[] data = new byte[stream.Length];
        stream.ReadExactly(data);
        return data;
    }

    private static CheckedModel Load(string path, ModelProfile profile = ModelProfile.CheckedEntries) =>
        Path.GetExtension(path) switch
    {
        ".json" => new(EntryPackage.Read(ReadFile(path)), profile),
        ".gasm" => ModelText.Read(ReadFile(path), profile),
        ".gmb" => CompactModel.Read(ReadFile(path), profile),
        _ => throw new InvalidDataException("Expected .json, .gasm or .gmb.")
    };

    // Compare the existing normalized package, not a new codec's opinion of equality.
    private static CheckedModel RoundTrip(string path, string output, ModelProfile profile = ModelProfile.CheckedEntries)
    {
        var original = Load(path, profile);
        byte[] json = original.Package.Write();
        byte[] text = ModelText.Write(original);
        byte[] compact = CompactModel.Write(original);
        var fromText = ModelText.Read(text, profile);
        var fromBytes = CompactModel.Read(compact, profile);
        var throughBytes = CompactModel.Read(CompactModel.Write(fromText), profile);
        var throughText = ModelText.Read(ModelText.Write(fromBytes), profile);
        foreach (var model in new[] { fromText, fromBytes, throughBytes, throughText })
        {
            Require(json.SequenceEqual(model.Package.Write()), $"Changed normalized model: {path}");
            Require(text.SequenceEqual(ModelText.Write(model)), $"Unstable text: {path}");
            Require(compact.SequenceEqual(CompactModel.Write(model)), $"Unstable compact model: {path}");
        }
        if (Path.GetDirectoryName(Path.GetFullPath(path)) == Path.TrimEndingDirectorySeparator(Path.GetFullPath(output)))
            throw new InvalidDataException("Use a separate output directory to preserve the original artifact.");
        Directory.CreateDirectory(output);
        string prefix = Path.Combine(output, Path.GetFileNameWithoutExtension(path));
        File.WriteAllBytes(prefix + ".gasm", text);
        File.WriteAllBytes(prefix + ".gmb", compact);
        File.WriteAllBytes(prefix + ".json", json);
        Console.WriteLine($"PASS {Path.GetFileName(path)} both round trips, JSON {json.Length}, text {text.Length}, compact {compact.Length} B");
        return throughBytes;
    }

    private static void Check(string input, string examples, string output)
    {
        var facts = new List<object>();
        int comparisons = 0;
        var files = new[] { "constant", "header", "matching-constant", "matching-header", "give", "give-edit",
            "helper", "helper-edit", "periods", "periods-edit", "shared", "shared-edit" };
        foreach (string name in files) RoundTrip(Path.Combine(input, name + ".json"), output);
        var direct = RoundTrip(Path.Combine(examples, "Direct.gasm"), output);
        var authored = RoundTrip(Path.Combine(input, "authored.gmb"), output);
        var quote = RoundTrip(Path.Combine(examples, "Quote.gasm"), output);
        static void Equal(string a, string b) =>
            Require(ReadFile(a).SequenceEqual(ReadFile(b)), $"Artifact mismatch: {a} and {b}");
        string Saved(string name) => Path.Combine(output, name);
        Equal(Saved("constant.gasm"), Path.Combine(examples, "Quote.gasm"));
        Equal(Saved("constant.gmb"), Path.Combine(examples, "Quote.gmb"));
        Equal(Saved("helper.gmb"), Path.Combine(input, "authored.gmb"));
        foreach (var ext in new[] { ".json", ".gasm", ".gmb" })
        {
            Equal(Saved("give" + ext), Saved("matching-constant" + ext));
            Equal(Saved("give-edit" + ext), Saved("matching-header" + ext));
            foreach (bool edited in new[] { false, true })
            {
                string suffix = edited ? "-edit" : "";
                comparisons += CheckQuote(Load(Saved((edited ? "header" : "constant") + ext)), edited,
                    false, ext == ".gmb" ? facts : null);
                comparisons += CheckQuote(Load(Saved("give" + suffix + ext)), edited, true, null);
                comparisons += CheckHelper(Load(Saved("helper" + suffix + ext)), edited);
                comparisons += CheckPeriods(Load(Saved("periods" + suffix + ext)), edited);
                comparisons += CheckShared(Load(Saved("shared" + suffix + ext)), edited);
            }
            comparisons += CheckDirect(Load(Saved("Direct" + ext)));
        }
        comparisons += CheckHelper(authored, false);
        Console.WriteLine($"PASS Python and Give exact normalized matches, {comparisons} scenario comparisons × 2 paths");
        var controls = Adversaries(quote, direct, input);
        File.WriteAllBytes(Saved("checks.json"), JsonSerializer.SerializeToUtf8Bytes(new
        {
            comparisons, modes = new[] { "checked", "proof-guided" }, controls, facts
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
    }

    public static int Main(string[] args)
    {
        try
        {
            if (args is ["check-loops", var tally, var loopsOutput])
            {
                CheckLoops(tally, loopsOutput);
                return 0;
            }
            if (args is ["check-views", var window, var viewsOutput])
            {
                CheckViews(window, viewsOutput);
                return 0;
            }
            if (args is ["check-format", var balance, var formatOutput])
            {
                CheckFormat(balance, formatOutput);
                return 0;
            }
            if (args is ["check-text", var words, var textOutput])
            {
                CheckText(words, textOutput);
                return 0;
            }
            if (args is ["check-linked", var quota, var python, var destination])
            {
                CheckLinked(quota, python, destination);
                return 0;
            }
            if (args is ["roundtrip" or "roundtrip-owned" or "roundtrip-linked" or "roundtrip-text" or "roundtrip-format" or "roundtrip-views" or "roundtrip-loops", var output, _, ..])
            {
                var profile = args[0] switch
                {
                    "roundtrip-loops" => ModelProfile.LoopEntries,
                    "roundtrip-views" => ModelProfile.ViewEntries,
                    "roundtrip-format" => ModelProfile.FormatEntries,
                    "roundtrip-text" => ModelProfile.TextEntries,
                    "roundtrip-linked" => ModelProfile.LinkedEntries,
                    "roundtrip-owned" => ModelProfile.OwnedEntries,
                    _ => ModelProfile.CheckedEntries
                };
                foreach (string file in args[2..]) RoundTrip(file, output, profile);
                return 0;
            }
            if (args is ["replay", var model, var route, var approval, var amount, var header])
            {
                Replay(model, route, approval, amount, header);
                return 0;
            }
            if (args is ["check", var input, var examples, var artifacts])
            {
                Check(input, examples, artifacts);
                return 0;
            }
            if (args is ["check-owned", var inputs, var fixtures, var directoryName])
            {
                CheckOwned(inputs, fixtures, directoryName);
                return 0;
            }
            if (args is ["invoice", var rules, var program])
            {
                Invoice(Load(rules), EntryPackage.Read(ReadFile(program)));
                return 0;
            }
            if (args is ["measure", var directory, var report])
            {
                Measure(directory, report);
                return 0;
            }
            Console.Error.WriteLine("Usage: roundtrip|roundtrip-owned|roundtrip-linked|roundtrip-text|roundtrip-format|roundtrip-views OUTPUT-DIR MODEL... | check-linked LISTING BYTES OUTPUT | check-text|check-format|check-views LISTING OUTPUT | replay MODEL ENTRY APPROVAL AMOUNT|- HEADER|fail | check|check-owned INPUT EXAMPLES OUTPUT | invoice RULES PROGRAM | measure INPUT REPORT");
            return 2;
        }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }
}
