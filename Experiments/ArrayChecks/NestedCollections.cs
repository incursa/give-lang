// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class NestedCollections
{
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static (ReadOnlyMemory<byte>, string) Saved(byte[] bytes) => (bytes, Hash(bytes));
    private static string Example(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "trivia", name + ".gv"));
    private static byte[] Alter(byte[] data, string from, string to) =>
        Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(data).Replace(from, to));

    public static async Task Run()
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
            checks++;
        }
        void Reject(Action action, string reason)
        {
            try { action(); }
            catch (InvalidDataException e) when (e.Message.Contains(reason, StringComparison.Ordinal))
            {
                checks++;
                return;
            }
            throw new Exception("Expected rejection " + reason);
        }

        var text = Example("Tokens");
        var consumer = Example("Highlights");
        var client = Example("Layout");
        SourceText Tokens(string source) => new(source, "Tokens.gv");
        SourceText Layout(string source) => new(source, "Layout.gv");
        var library = Tokens(text);
        var reader = new SourceText(consumer, "Highlights.gv");
        var caller = Layout(client);
        var probe = new SourceText("""
            namespace Inspect;
            import Tokens;
            import Highlights;
            public int Positions(int n) {
                var a = Sample(n).tokens;
                return Count(a[0].leading) * 100 + Count(a[1].leading) * 10 + Count(a[2].leading);
            }
            public int Last(int n) { return Sample(n).tokens[1].leading[^1].start; }
            public int Tail(int n) { return TrimPlus(Sample(n)).tokens[2].leading[0].start; }
            public int Updated(int n) {
                var result = Sample(n);
                var rows = result.tokens;
                var plus = rows[1];
                var parts = ReplaceAt(plus.leading, 0, Trivia(40, "📐"));
                var changed = ReplaceAt(rows, 1, Token(plus.text, parts));
                return Width(LexResult(changed)) - Width(result) + changed[1].leading[0].start - plus.leading[0].start;
            }
            public int At(int n) { return Count(Sample(2).tokens[n].leading); }
            public int Forward(int n) { return Width(Sample(n)); }
            """, "Inspect.gv");
        string[] entries = ["Layout.main", "Inspect.Positions", "Inspect.Last", "Inspect.Tail",
            "Inspect.Updated", "Inspect.At", "Inspect.Forward"];
        Task Verify(EntryPackage model, params (int, int, object)[] cases) =>
            BatchRecords.VerifyCases(model, entries, Check, cases);

        byte[] tokens = GiveModule.Create("Tokens", [library]).Write();
        var first = GiveModule.Read(tokens, Hash(tokens));
        byte[] highlights = GiveModule.CreateWithImports("Highlights", [reader], [first], new()).Write();
        var pair = GiveModule.ReadMany([Saved(highlights), Saved(tokens)], new());
        Check(Encoding.UTF8.GetString(tokens).Contains("give.module.v47") &&
            Encoding.UTF8.GetString(highlights).Contains("give.module.v48"), "Missing nested module profile");
        var fromSource = new GivePackage([probe, library, caller, reader], entries: [.. entries]);
        var mixed = new GivePackage([reader, caller, probe], modules: [first], entries: [.. entries]);
        var pinned = new GivePackage([caller, probe], modules: pair, entries: [.. entries]);
        var bytes = pinned.Model.Write();
        Check(fromSource.Model.Write().SequenceEqual(bytes) && mixed.Model.Write().SequenceEqual(bytes),
            "Changing library order or packing changed the model");
        var steps = pinned.Model.Definitions.Single(d => d.Name == "Layout.main").Plan.Steps.Select(s => s.Activity).ToArray();
        var original = steps.Single(s => s.Name == "call.Tokens.Sample");
        var changed = steps.Single(s => s.Name == "call.Highlights.TrimPlus");
        Check(original.Type.StartsWith("record.LexResult.tokens.(Array_Token.", StringComparison.Ordinal) &&
            original.Type.EndsWith("@unit.Tokens", StringComparison.Ordinal) &&
            original.Type == changed.Type && changed.Inputs.Single() == original.Id &&
            steps.Where(s => s.Name == "call.Highlights.Width").Select(s => s.Inputs.Single())
                .Order().SequenceEqual(new[] { original.Id, changed.Id }.Order()), "Expected direct typed call operands");

        foreach (int n in new[] { 0, 1, 2, 7, 31, 32, 33, 129 })
            await Verify(pinned.Model, (0, n, n), (1, n, n * 10 + 1), (2, n, n == 0 ? "Bounds" : n),
                (3, n, n + 2), (4, n, n == 0 ? "Bounds" : 40), (6, n, n + 8));
        await Verify(pinned.Model, (0, -1, "Contract"), (5, -1, "Bounds"), (5, 0, 0), (5, 1, 2),
            (5, 2, 1), (5, 3, "Bounds"));

        var stricter = Tokens(text.Replace("start >= 0", "start > 1"));
        var warm = new GivePackage([caller, probe, reader, stricter], fromSource, entries: [.. entries]);
        var updated = GiveModule.Create("Tokens", [stricter]).Write();
        Reject(() => GiveModule.ReadMany([Saved(highlights), Saved(updated)], new()), "Stale pin");
        var next = GiveModule.Read(updated, Hash(updated));
        var repacked = GiveModule.CreateWithImports("Highlights", [reader], [next], new()).Write();
        var rebuilt = new GivePackage([caller, probe], modules: GiveModule.ReadMany([Saved(updated), Saved(repacked)], new()),
            entries: [.. entries]);
        Check(warm.Model.Write().SequenceEqual(rebuilt.Model.Write()), "Warm validator change and rebuilt pins differ");
        await Verify(rebuilt.Model, (0, 0, 0), (0, 2, "Contract"), (1, 1, "Contract"));
        await Verify(fromSource.Model, (0, 2, 2));

        // A dormant payload failure does not affect a token count or a
        // trivia position. A demanded validator still gates the inner count.
        var failing = Tokens(text + """
            public Token[] Delayed(int n) {
                var part = Trivia(n, FormatInt(1 / n));
                return Append(Token[](), Token("x", Append(Trivia[](), part)));
            }
            """);
        var use = Layout("""
            namespace Layout;
            import Tokens;
            public int main(int n) { return Count(Delayed(n)); }
            public int Inner(int n) { return Count(Delayed(n)[0].leading); }
            public int Position(int n) { return Delayed(n)[0].leading[0].start; }
            public int TextSize(int n) { return Length(Delayed(n)[0].leading[0].text); }
            public int RecoverText(int n) { return Recover(TextSize(n), 70); }
            public int OuterFirst(int n) { return Count(Delayed(n)[1].leading) + TextSize(n); }
            public int InnerFirst(int n) { return TextSize(n) + Count(Delayed(n)[1].leading); }
            """);
        string[] selection = ["Layout.main", "Layout.Inner", "Layout.Position", "Layout.TextSize",
            "Layout.RecoverText", "Layout.OuterFirst", "Layout.InnerFirst"];
        var direct = GiveModule.Create("Tokens", [failing]).Write();
        var exposed = new GivePackage([use], modules: [GiveModule.Read(direct, Hash(direct))], entries: [.. selection]);
        Check(exposed.Model.Write().SequenceEqual(new GivePackage([use, failing], entries: [.. selection]).Model.Write()),
            "Bare token array differed from its pin");
        await BatchRecords.VerifyCases(exposed.Model, selection, Check,
            (0, -1, 1), (1, -1, "Contract"), (0, 0, 1), (1, 0, 1), (2, 0, 0),
            (3, 0, "DivisionByZero"), (4, 0, 70), (5, 0, "Bounds"), (6, 0, "DivisionByZero"));

        // Both loop trip counts vary. A row's position weights every
        // child so pooling, dropping or swapping trivia lists is observable.
        var rows = Tokens(text + """
            public LexResult Many(int n) {
                var result = Token[]();
                for (var i = 0; i < n; i++) {
                    var size = (5 * i + 3) % 7;
                    var parts = Trivia[]();
                    for (var j = 0; j < size; j++) {
                        parts = Append(parts, Trivia(10 * i + j, "📐"));
                    }
                    result = Append(result, Token("t", parts));
                }
                return LexResult(result);
            }
            """);
        var sum = new SourceText("""
            namespace Highlights;
            import Tokens;
            public int Score(LexResult input) {
                var score = 0;
                var position = 0;
                foreach (var word in input.tokens) {
                    position = position + 1;
                    score = score + position * Count(word.leading);
                    foreach (var part in word.leading) {
                        score = score + position * (part.start + Length(part.text));
                    }
                }
                return score;
            }
            """, "Highlights.gv");
        var many = Layout("namespace Layout; import Tokens; import Highlights; public int main(int n){return Score(Many(n));}");
        var rowBytes = GiveModule.Create("Tokens", [rows]).Write();
        var sumBytes = GiveModule.CreateWithImports("Highlights", [sum], [GiveModule.Read(rowBytes, Hash(rowBytes))], new()).Write();
        var grouped = new GivePackage([many], modules: GiveModule.ReadMany([Saved(sumBytes), Saved(rowBytes)], new()),
            entries: ["Layout.main"]);
        Check(grouped.Model.Write().SequenceEqual(new GivePackage([many, rows, sum], entries: ["Layout.main"]).Model.Write()),
            "Loop-produced rows changed across modules");
        static int Expected(int n) => Enumerable.Range(0, n).Sum(i =>
            (i + 1) * Enumerable.Range(0, (5 * i + 3) % 7).Sum(j => 10 * i + j + 3));
        await Verify(grouped.Model, new[] { 0, 1, 2, 6, 7, 8, 31, 32, 33, 65 }
            .Select(n => (0, n, (object)Expected(n))).ToArray());

        // One child column without a separate record length.
        var bucket = Tokens("""
            namespace Tokens;
            public record Bucket { int[] readings; }
            public record Storage { Bucket[] bins; }
            public Storage Fill(int n) {
                var xs = Append(int[](), n);
                return Storage(Append(Append(Bucket[](), Bucket(xs)), Bucket(Append(xs, 9))));
            }
            """);
        var counts = Layout("""
            namespace Layout;
            import Tokens;
            public int main(int n) {
                var bins = Fill(n).bins;
                return Count(bins[0].readings) * 100 + Count(bins[1].readings) * 10 +
                    bins[0].readings[0] + bins[1].readings[1];
            }
            """);
        var scalarBytes = GiveModule.Create("Tokens", [bucket]).Write();
        var bins = new GivePackage([counts], modules: [GiveModule.Read(scalarBytes, Hash(scalarBytes))], entries: ["Layout.main"]);
        await Verify(bins.Model, (0, 5, 134), (0, -4, 125));

        var old = Alter(tokens, "give.module.v47", "give.module.v45");
        Reject(() => GiveModule.Read(old, Hash(old)), "GV4011");
        var legacy = Alter(highlights, "give.module.v48", "give.module.v46");
        Reject(() => GiveModule.ReadMany([Saved(legacy), Saved(tokens)], new()), "GV2130");
        var fake = Alter(tokens, "\"type\":\"Trivia[]\"", "\"type\":\"Token[]\"");
        Reject(() => GiveModule.Read(fake, Hash(fake)), "metadata");
        Reject(() => new GivePackage([Layout(client.Replace("import Tokens;", ""))], modules: pair), "GV4011");
        Reject(() => new GivePackage([Layout(client.Replace("Width(original)", "Count(original.tokens[0].leading.c0)"))],
            modules: pair), "MS5100");
        Reject(() => GiveModule.Create("Tokens", [Tokens(text.Replace("public record Trivia", "private record Trivia"))]), "GV4011");
        Reject(() => GiveModule.Create("Tokens", [Tokens("namespace Tokens; public record Node { Node[] children; }")]), "GV2087");
        // A precomputed child layout cannot evade the collection depth
        // bound. Both declaration orders must reject the same long chain.
        var chain = Enumerable.Range(1, RecordLayout.MaxDepth + 1)
            .Select(i => $"public record Row{i} {{ Row{i - 1}[] cells; }}").ToArray();
        foreach (var order in new[] { chain, chain.Reverse().ToArray() })
            Reject(() => GiveModule.Create("Tokens", [Tokens("namespace Tokens; public record Row0 { int n; }" +
                string.Join("\n", order))]), "GV2087");
        Reject(() => new GivePackage([library], recordEntries: ["Tokens.Sample"]), "GV4011");
        Reject(() => new GivePackage([library, reader, Layout(client.Replace("public int main", "read int Fetch(int n); public int main"))]), "GV4011");
        Reject(() => GiveModule.Link(SyntaxTree.ParseGiveText(caller), pair), "GV2130");
        Console.WriteLine($"PASS {checks} variable-length collection checks");
    }
}
