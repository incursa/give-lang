// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Monad.Computation;
using Monad.MapExecution;
using Monad.ModelLanguage;

namespace ModelLanguageChecks;

internal static partial class Program
{
    private const ModelProfile OwnedProfile = ModelProfile.OwnedEntries;
    private static CheckedModel Assemble(string listing) => ModelText.Read(Encoding.UTF8.GetBytes(listing), OwnedProfile);
    private static string ListingOf(CheckedModel model) => Encoding.UTF8.GetString(ModelText.Write(model));

    // Run both decodings independently. Check the names, actual edges and ownership
    // through the existing verifier and runner, without using source information.
    private static IEnumerable<CheckedModel> OwnedForms(CheckedModel model)
    {
        yield return ModelText.Read(ModelText.Write(model), OwnedProfile);
        yield return CompactModel.Read(CompactModel.Write(model), OwnedProfile);
    }

    private static void CheckOwned(string input, string examples, string output)
    {
        CheckedModel From(string path) => RoundTrip(path, output, OwnedProfile);
        CheckedModel Source(string name) => From(Path.Combine(input, name + ".json"));
        var guests = From(Path.Combine(examples, "learn", "GuestList.gasm"));
        var python = From(Path.Combine(input, "invitations.gmb"));
        var compiled = Source("guests-source");
        foreach (var model in new[] { python, compiled })
            Require(CompactModel.Write(guests).SequenceEqual(CompactModel.Write(model)) &&
                ModelText.Write(guests).SequenceEqual(ModelText.Write(model)) &&
                guests.Package.Write().SequenceEqual(model.Package.Write()), "Guest list differs by author.");
        var send = From(Path.Combine(examples, "invoice", "Send.gasm"));
        var rules = Load(Path.Combine(examples, "invoice", "Line.gasm"));
        foreach (var app in OwnedForms(Source("invoice"))) Invoice(rules, app.Package);

        int cases = 0;
        void Saved(string sample, CheckedModel model, string entry, bool numeric = false)
        {
            using var doc = JsonDocument.Parse(ReadFile(Path.Combine(examples, sample + ".gv.tests.json")));
            foreach (var decoded in OwnedForms(model))
            {
                var runner = Pure(decoded, entry);
                object Value(string s) => numeric ? int.Parse(s, CultureInfo.InvariantCulture) : s;
                foreach (var test in doc.RootElement.GetProperty("cases").EnumerateArray())
                {
                    object arg = Value(test.GetProperty("input").GetString()!);
                    var expected = test.TryGetProperty("value", out var value)
                        ? new Outcome(Value(value.GetString()!))
                        : new Outcome(null, test.GetProperty("failure").GetString()!.ToLowerInvariant());
                    foreach (bool guided in new[] { false, true })
                        Require(Execute(runner, [arg], guided) == expected, $"Unexpected result in {sample} for '{arg}'.");
                    cases++;
                }
            }
        }
        Saved("learn/GuestList", guests, "Invitations.main");
        Saved("learn/LastScalar", Source("last-scalar"), "Messages.main");
        Saved("receivers/First", Source("first"), "Example.main", true);
        Saved("receivers/Checked", Source("checked"), "Example.main", true);
        var reordered = Assemble(ListingOf(guests).Replace("lines.trim(%1)", "lines.nonempty(%1)")
            .Replace("lines.nonempty(%2)", "lines.trim(%2)"));
        foreach (var decoded in OwnedForms(reordered))
        foreach (bool guided in new[] { false, true })
            Require(Execute(Pure(decoded, "Invitations.main"), ["   \nAda"], guided) == new Outcome("\nAda"),
                "The edited order of filtering and trimming was lost.");

        CheckSend(send, false);
        var strict = Assemble(ListingOf(send).Replace("call Store.Price(%11)", "call Store.Price(%11) after (%11)"));
        CheckSend(strict, true);
        CheckSnapshots();
        CheckInstructions();
        OwnedAdversaries(guests, send, rules, input);
        Console.WriteLine($"PASS owned models, Python/assembly/Give identity, {cases} decoded lessons × 2 modes, edits, validation, effects and full demand");
    }

    private static void CheckSend(CheckedModel model, bool strict)
    {
        ImmutableArray<HostBinding> bindings =
        [
            new(new("host.Note", [], "text", Effect.Read)),
            new(new("host.Attachment", [], "bytes", Effect.Read)),
            new(new("host.Audit", ["int"], "int", Effect.Ordered, "receipts"), "journal"),
            new(new("host.Print", ["text"], "int", Effect.Ordered, "receipts"), "journal")
        ];
        foreach (var decoded in OwnedForms(model))
        {
            const string name = "Store.Send";
            try
            {
                decoded.Package.Link([name], bindings.RemoveAt(1));
                throw new InvalidOperationException("Missing binding for the attachment was accepted.");
            }
            catch (InvalidDataException) { }

            var linked = decoded.Package.Link([name], bindings)[name];
            Require(linked.Entry.Plan.Roots.SequenceEqual([12, 18]), "Lost receipt completion.");
            var calls = new List<string>();
            string? fail = null, published = null;
            int? audited = null;
            var runner = new EntryRunner(linked, (binding, input) =>
            {
                string host = binding.Contract.Name[5..];
                calls.Add(host);
                if (host == fail) throw new IOException(host);
                switch (host)
                {
                    case "Note": return " cents";
                    case "Attachment": return new byte[] { 1, 2, 3 };
                    case "Audit": audited = (int)input[0]; return -1;
                    case "Print": published = (string)input[0]; return -2;
                    default: throw new InvalidOperationException(host);
                }
            });

            void Scenario(int n, int flag, Outcome expected, string? receipt,
                bool note, bool attachment, string? failure = null, bool canceled = false)
            {
                foreach (bool guided in new[] { false, true })
                {
                    calls.Clear();
                    published = null;
                    audited = null;
                    fail = failure;
                    var result = Execute(runner, [n, flag], guided, new CancellationToken(canceled));
                    int Count(string h) => calls.Count(call => call == h);
                    // Assert only the causal order. A data read may precede or follow the independent audit.
                    bool print = receipt != null || failure == "Print";
                    Require(result == expected && published == receipt && audited == (canceled || fail == "Audit" ? null : n) &&
                        Count("Audit") == (canceled ? 0 : 1) && Count("Print") == (print ? 1 : 0) &&
                        Count("Note") == (note ? 1 : 0) && Count("Attachment") == (attachment ? 1 : 0) &&
                        (!print || calls[^1] == "Print"),
                        $"Send({n},{flag}), strict={strict}, fail={fail}: {result}, {string.Join(',', calls)}, '{published}'.");
                }
            }
            Scenario(3, 0, new(375), "375", strict, strict);
            Scenario(0, -1, new(0), "0 cents", true, strict);
            Scenario(3, 1, new(375), "375 cents", true, strict);
            Scenario(-1, 1, new(null, "contract"), null, false, false);
            Scenario(int.MaxValue, 1, new(null, "overflow"), null, strict, strict);
            Scenario(3, 1, new(null, "Note"), null, true, strict, "Note");
            Scenario(3, 0, new(null, "Audit"), null, strict, strict, "Audit");
            Scenario(3, 0, new(null, "Print"), null, strict, strict, "Print");
            Scenario(3, 0, new(null, "canceled"), null, false, false, canceled: true);
            Scenario(3, 0, strict ? new(null, "Attachment") : new(375), strict ? null : "375",
                strict, strict, "Attachment");
        }
    }

    private static void CheckSnapshots()
    {
        var identity = Assemble("""
            give.model.0 checked.owned.1
            export Echo.Bytes(%1: bytes) -> bytes result %1 end
            export Echo.Lines(%1: lines) -> lines result %1 end
            """);
        foreach (var model in OwnedForms(identity))
        foreach (bool guided in new[] { false, true })
        {
            byte[] bytes = [0, 0xff];
            string[] lines = ["a", "b"];
            var copy = (byte[])Execute(Pure(model, "Echo.Bytes"), [bytes], guided).Value!;
            var text = (string[])Execute(Pure(model, "Echo.Lines"), [lines], guided).Value!;
            bytes[0] = 3;
            lines[0] = "changed";
            Require(copy is [0, 0xff] && text is ["a", "b"], "Owned input escaped by reference.");
        }
    }
}
