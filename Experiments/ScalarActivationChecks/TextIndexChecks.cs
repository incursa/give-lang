// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class TextIndexChecks
{
    internal static void Run()
    {
        int checks = 0;
        void Check(bool result, string label)
        {
            if (!result) throw new Exception($"Scalar indexing: {label}");
            checks++;
        }
        T Throws<T>(Action work) where T : Exception
        {
            try { work(); }
            catch (T error) { checks++; return error; }
            throw new Exception("Expected " + typeof(T).Name);
        }

        // Scalar position 63 is a two-unit rune. It crosses both a checkpoint
        // and a boundary where byte, UTF-16 and scalar positions all differ.
        string pattern = new string('a', 59) + "€𝄞e\u0301📐";
        string text = string.Concat(Enumerable.Repeat(pattern, 513)) + "𐀀";
        var symbols = text.EnumerateRunes().ToArray();
        int[] boundaries = new int[symbols.Length + 1];
        for (int i = 0; i < symbols.Length; i++)
            boundaries[i + 1] = boundaries[i] + symbols[i].Utf16SequenceLength;
        var index = new TextIndex(text);
        Check(index.Slice(0, 0, default) == "" && index.Scanned == 0, "empty prefix");
        Check(index.At(0, default) == 'a' && index.Scanned == 1, "first character alone");
        for (int i = 0; i < symbols.Length; i++)
        {
            int next = index.At(i, default);
            Check(next == symbols[i].Value && next == index.At(i, default), "peek then read");
        }
        Check(index.Scanned == symbols.Length && index.Count(default) == symbols.Length &&
            index.Scanned == symbols.Length && index.Pages == symbols.Length / 64, "one forward traversal");
        var random = new Random(2751);
        for (int i = 0; i < 30000; i++)
        {
            int first = random.Next(boundaries.Length), end = Math.Min(symbols.Length, first + random.Next(193));
            long old = index.Scanned;
            Check(index.Slice(first, end, default) == text[boundaries[first]..boundaries[end]] &&
                index.Scanned - old < 128, "bounded random lookup");
        }
        var small = new TextIndex("a📐");
        Throws<ArgumentOutOfRangeException>(() => small.At(-1, default));
        Throws<ArgumentOutOfRangeException>(() => small.At(2, default));
        Throws<ArgumentOutOfRangeException>(() => small.Slice(2, 1, default));
        Throws<ArgumentOutOfRangeException>(() => small.Slice(0, 3, default));
        Check(small.At(1, default) == 0x1f4d0 && small.Slice(2, 2, default) == "", "reuse after failure");
        var big = new TextIndex(new('x', 1 << 20));
        Check(big.Count(default) == (1 << 20) && big.Pages == 16384, "maximum directory");
        Check(big.At(0, default) == 'x' && big.At((1 << 20) - 1, default) == 'x' &&
            big.Scanned <= (1 << 20) + 65, "jump across source");
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Check(Throws<OperationCanceledException>(() => big.Count(cancel.Token)).CancellationToken == cancel.Token &&
            Throws<OperationCanceledException>(() => small.At(1, cancel.Token)).CancellationToken == cancel.Token &&
            Throws<OperationCanceledException>(() => small.Slice(0, 0, cancel.Token)).CancellationToken == cancel.Token,
            "cancellation on cache hits");
        var firstSession = new IterationSession(default, null);
        var original = firstSession.Text(text);
        string equal = new(text.ToCharArray());
        var duplicate = firstSession.Text(equal);
        firstSession.Text("third");
        firstSession.Text("fourth");
        Check(original == firstSession.Text(text) && original != duplicate, "reference identity");
        firstSession.Text("fifth");
        Check(original == firstSession.Text(text) && duplicate != firstSession.Text(equal) &&
            new IterationSession(default, null).Text(text) != original, "bounded working set per execution");

        var source = new SourceText("""
            namespace Indexing;
            public int main(string s) {
                var n = 0;
                var end = CodePointCount(s);
                for (var i = 0; i < end; i++) {
                    if ((int)s[i] >= 65536) { n += 1; }
                }
                return n;
            }
            """, "Indexing.gv");
        var analysis = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(source));
        var plan = analysis.Scalar ?? throw new Exception(string.Join("\n", analysis.Diagnostics));
        var entry = new GivePackage([source]).Model.Link(["Indexing.main"], [])["Indexing.main"];
        var runner = new EntryRunner(entry, (_, _) => throw new Exception("Unexpected host"));
        var asyncRunner = new AsyncEntryRunner(entry, (_, _, _) => throw new Exception("Unexpected host"));
        var visits = 0;
        var countSteps = new IterationOptions(observe: e => { if (e.Phase == IterationPhase.Visit) ++visits; });
        foreach (bool proof in new[] { false, true })
        {
            var session = new IterationSession(default, countSteps);
            visits = 0;
            int value = (int)ScalarRunner.RunWithProof(plan, text, proof ? plan.Proof : null, session);
            Check(value == text.Length - symbols.Length && visits == symbols.Length &&
                session.Text(text).Scanned == 2 * symbols.Length, "count and scan over a real Give loop");
            object Run(string s) => proof ? runner.Run([s]) : runner.RunChecked([s]);
            object Async(string s) => (proof ? asyncRunner.RunAsync([s]) :
                asyncRunner.RunCheckedAsync([s])).GetAwaiter().GetResult();
            foreach (string input in new[] { "", "🎸", pattern, pattern + pattern, text[..45] })
            {
                int width = input.Length - input.EnumerateRunes().Count();
                Check(Equals(Run(input), width) && Equals(Async(input), width), "matching entry runners");
            }
            foreach (string invalid in new[] { "\ud800", "a\udc00", new string('a', (1 << 20) + 1) })
            {
                Throws<InvalidDataException>(() => ScalarRunner.RunWithProof(plan, invalid, proof ? plan.Proof : null));
                Throws<InvalidDataException>(() => Run(invalid));
                Throws<InvalidDataException>(() => Async(invalid));
            }
        }
        // The checked budget charges the model's logical full scan even when
        // the index has already seen the input. A denied visit spends nothing.
        long bytes = Encoding.UTF8.GetByteCount(pattern);
        long cost = 65 * bytes;
        CheckedWorkMeter Meter(long limit) => new(new(long.MaxValue, long.MaxValue, limit));
        var exact = Meter(cost);
        Check(Equals(runner.RunChecked([pattern], default, new(64), exact), 2) &&
            exact.Used.DataBytes == cost, "checked reads still pay the same data budget");
        var tooSmall = Meter(cost - 1);
        Throws<CheckedWorkLimitException>(() => runner.RunChecked([pattern], default, new(64), tooSmall));
        var visitsShort = Meter(cost);
        Throws<IterationLimitException>(() => runner.RunChecked([pattern], default, new(63), visitsShort));
        Check(visitsShort.Used.DataBytes == 64 * bytes && tooSmall.Used.DataBytes == 64 * bytes,
            "failure preserves checked cost");
        SourceText Example(string file) => new(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "text", file)), file);
        var cursorSource = Example("Cursor.gv");
        var library = GiveModule.Create("Give.Text", [cursorSource]);
        var caller = Example("FirstField.gv");
        var field = GiveModule.Link(SyntaxTree.ParseGiveText(caller), [library]).Plan();
        var scan = field.Scalar ?? throw new Exception(string.Join("\n", field.Diagnostics));
        foreach (string input in new[] { "", "x", "|", "𝄞", "a|||x", "a||||", "\r\n|", pattern + "|" + text })
        {
            int pos = 0;
            while (pos < input.Length)
            {
                if (input[pos] != '|') { ++pos; continue; }
                if (pos + 1 == input.Length || input[pos + 1] != '|') break;
                pos += 2;
            }
            foreach (var proof in new ScalarProof?[] { null, scan.Proof })
            {
                var session = new IterationSession(default, null);
                Check(Equals(ScalarRunner.RunWithProof(scan, input, proof, session), pos), "field boundary");
                var measured = session.Text(input);
                Check(measured.Measured > 0 && measured.Scanned < 256L * (pos + 2), "bounded active prefix");
            }
        }
        var measuredSource = SyntaxTree.ParseGiveText(new SourceText("""
            namespace Width;
            public int main(string s) { return Length(s[1..3]); }
            """, "Width.gv"));
        var measuredPlan = DataCompiler.AnalyzeGive(measuredSource);
        var widthPlan = measuredPlan.Scalar ?? throw new Exception(string.Join("\n", measuredPlan.Diagnostics));
        string sample = "x𝄞éz";
        var smallSession = new IterationSession(default, null);
        Check(Equals(ScalarRunner.RunWithProof(widthPlan, sample, null, smallSession), 3) &&
            smallSession.Text(sample).Measured == 1, "width-only materialization");
        var captured = ScalarRunner.Trace(widthPlan, sample);
        Check(captured.Events.Single(t => t.Operation == "CodePointRange").Value == "𝄞é",
            "a replay still contains the ordinary slice");
        var widthMeter = Meter(10000);
        var metered = new IterationSession(default, null) { Meter = widthMeter };
        Check(Equals(ScalarRunner.RunWithProof(widthPlan, sample, null, metered), 3) &&
            metered.Text(sample).Measured == 0 && widthMeter.Used.DataBytes == 8 + 6 * 2, "slice cost");
        var shared = widthPlan.Body.Steps.Select(s => s.Activity).ToArray();
        var range = shared.Single(a => a.Name == "CodePointRange");
        var echo = Plan.Create([.. shared], range.Id);
        Check(!TextWidth.OnlyLength(echo, range.Id) && TextWidth.OnlyLength(widthPlan.Body, range.Id),
            "identical activity with a different consumer");
        var usedTwice = Plan.Create([.. shared, new Activity(shared.Length + 1, Form.Apply,
            "Copy", "text", [range.Id], [], [])], shared.Length + 1);
        Check(!TextWidth.OnlyLength(usedTwice, range.Id), "second non-length use");
        Throws<ArgumentOutOfRangeException>(() => ScalarRunner.Run(widthPlan, "a𝄞"));

        Console.WriteLine($"Scalar text index: {checks} checks. {symbols.Length} peek/read pairs in one forward pass.");
    }
}
