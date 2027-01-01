// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.MapExecution;

internal static class TypedAlternatives
{
    [GiveRecord("Lexemes.Trivia")]
    private sealed record Trivia(int Start, string Text);
    [GiveRecord("Lexemes.Token")]
    private sealed record Token(PublishedCase Kind, Trivia[] Leading);
    [GiveRecord("Lexemes.Stream")]
    private sealed record Stream(Token[] Tokens);

    private static SourceText Source(string name) =>
        new(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "alternatives", name + ".gv")), name + ".gv");

    private static (ReadOnlyMemory<byte>, string) Pin(GiveModule module)
    {
        var wire = module.Write();
        return (wire, Convert.ToHexStringLower(SHA256.HashData(wire)));
    }

    internal static void Run()
    {
        int checks = 0;
        void Check(bool valid, string reason)
        {
            if (!valid) throw new Exception("Alternative: " + reason);
            checks++;
        }
        void Refuse(Action action, string reason)
        {
            try { action(); }
            catch (InvalidDataException e) when (e.Message.Contains(reason)) { checks++; return; }
            throw new Exception("Missing refusal: " + reason);
        }

        var lex = Source("Lexemes");
        var client = Source("Reader");
        var main = Source("Analyze");
        var library = GiveModule.Create("Lexemes", [lex]);
        var reader = GiveModule.CreateWithImports("Reader", [client], [library], new());
        var pins = GiveModule.ReadMany([Pin(reader), Pin(library)], new());
        var source = new GivePackage([main, client, lex], entries: ["Analyze.main"]);
        var pinned = new GivePackage([main], modules: pins, entries: ["Analyze.main"]);
        Check(source.Model.Write().SequenceEqual(pinned.Model.Write()), "source and pinned plans");
        var sample = GivePackage.BindComponent<int, Stream>("Lexemes.Sample", [lex]);
        var change = GivePackage.BindComponent<Stream, Stream>("Reader.Change", [client], [library]);
        var total = GivePackage.BindComponent<Stream, int>("Reader.Total", [client, lex]);
        var analyze = GivePackage.BindComponent<int, int>("Analyze.main", [main], pins);
        var kind = sample.Output.Fields.Single().Type.Element!.Fields[0].Type;
        Check(kind.IsUnion && !kind.Scalar && kind.DataType == typeof(PublishedCase) &&
            kind.Name == "Lexemes.Kind" && kind.Fields.IsEmpty &&
            kind.Cases.Select(c => c.Name).SequenceEqual(["Name", "Integer", "Plus", "End"]) &&
            kind.Cases[1].Fields is [("value", { Name: "int" })], "named cases only");
        var invalid = new Trivia(-1, " ");
        foreach (bool reference in new[] { false, true })
        {
            foreach (int n in new[] { int.MinValue, int.MinValue + 7, -1, 0, 7, 26, int.MaxValue - 1, int.MaxValue })
            {
                var input = reference ? sample.RunChecked(n) : sample.Run(n);
                Check(input.Tokens.Select(t => t.Kind.Case).SequenceEqual(["Name", "Plus", "Integer", "End"]) &&
                    input.Tokens.Select(t => t.Leading.Length).SequenceEqual([0,1,2,0]) &&
                    input.Tokens[2].Kind.Fields["value"].Equals(n) &&
                    input.Tokens[3].Kind.Fields.Count == 0, "case and variable-length trivia");
                var changed = reference ? change.RunChecked(input) : change.Run(input);
                Check(changed.Tokens[2].Kind is { Case: "Name", Fields.Count: 1 } name &&
                    Equals(name.Fields["text"], "updated") && total.Run(changed) == 8 &&
                    input.Tokens[2].Kind.Case == "Integer", "independent changed payload");
                changed.Tokens[2].Leading[1] = invalid;
                Check(input.Tokens[2].Leading[1] == new Trivia(2, "/*ok*/") &&
                    total.TryRun(changed, reference) is ScalarResult<int>.Failure { Kind: ScalarFailure.Contract },
                    "validation and snapshot isolation");
                var direct = analyze.TryRun(n, reference);
                Check(n == int.MaxValue || (long)n - 7 < int.MinValue
                    ? direct is ScalarResult<int>.Failure { Kind: ScalarFailure.Overflow }
                    : direct is ScalarResult<int>.Success ok && ok.Value == n - 7, "composed outcome");
            }
            Stream With(PublishedCase option) => new([new(option, [])]);
            var valid = new PublishedCase("Lexemes.Kind", "Name",
                new Dictionary<string, object> { ["text"] = "🦊" });
            Check(total.TryRun(With(valid), reference) is ScalarResult<int>.Success { Value: 2 }, "UTF-16");
            foreach (var wrong in new[]
            {
                valid with { Type = "Lookalike.Kind" }, valid with { Case = "name" },
                valid with { Case = "End" }, valid with { Case = "caseIndex" },
                valid with { Fields = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase) { ["Text"] = "a" } },
                valid with { Fields = new Dictionary<string, object> { ["text"] = 4 } },
                valid with { Fields = new Dictionary<string, object> { ["text"] = "a", ["value"] = 7 } }
            })
                Refuse(() => total.TryRun(With(wrong), reference), "Expected");
        }

        SourceText echo = new("""
            namespace Echo;
            public union Selection { Number(int n); Pair(long n, bool success); Absent(); }
            public Selection[] RoundTrip(Selection[] values) { return values; }
            """, "Echo.gv");
        var rows = GivePackage.BindComponent<PublishedCase[], PublishedCase[]>("Echo.RoundTrip", [echo]);
        Check(rows.Reduction == null && !rows.RequiresRowBounds && rows.Input.Element!.IsUnion, "no raw integer columns");
        PublishedCase[] request = [
            new("Echo.Selection", "Pair", new Dictionary<string, object> { ["success"] = true, ["n"] = long.MaxValue }),
            new("Echo.Selection", "Absent", new Dictionary<string, object>()),
            new("Echo.Selection", "Number", new Dictionary<string, object> { ["n"] = int.MinValue })
        ];
        foreach (var reply in new[] { rows.RunChecked(request), rows.Run(request) })
        {
            Check(reply[0].Fields["n"].Equals(long.MaxValue) && Equals(reply[0].Fields["success"], true) &&
                reply[1].Fields.Count == 0 && reply[2].Fields["n"].Equals(int.MinValue), "ordinary union array");
            Check(!ReferenceEquals(reply, request) && !ReferenceEquals(reply[1].Fields, request[1].Fields), "detached results");
        }
        Refuse(() => GivePackage.BindComponent<PublishedRecord[], PublishedRecord[]>("Echo.RoundTrip", [echo]),
            "Expected CLR type");
        Console.WriteLine($"PASS {checks} typed alternative checks");
    }
}
