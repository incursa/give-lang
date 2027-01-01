// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using Bcl = Monad.Runtime.Library;

internal static class TextBuildChecks
{
    internal static void Run()
    {
        int checks = 0;
        void Check(bool ok, string label)
        {
            if (!ok) throw new Exception("Text construction: " + label);
            checks++;
        }
        T Throws<T>(Action use) where T : Exception
        {
            try { use(); }
            catch (T error) { checks++; return error; }
            throw new Exception($"Text construction: expected {typeof(T).Name}");
        }
        ScalarPlan Plan(SourceText file)
        {
            var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(file));
            if (result.Scalar is not { } scalar) throw new Exception(file.Text + "\n" + string.Join("\n", result.Diagnostics));
            return ScalarPlan.Read(Encoding.UTF8.GetBytes(scalar.Write()));
        }

        // Retain bookmarks, branch and prepend. Materializing a deeply skewed
        // tree must not use one native stack frame per append.
        object prefix = "";
        var work = new TextConstruction();
        var marks = new List<(object Value, int Count)>();
        for (int i = 0; i < Bcl.MaxUnits; ++i)
        {
            if (i % 65537 == 0) marks.Add((prefix, i));
            prefix = TextPieces.Join(prefix, "a", work);
        }
        string Flatten(object value) => value is string s ? s : ((TextPieces)value).Flatten();
        Check(work.PackedUnits <= TextPieces.LeafUnits * work.Joins && work.Finishes == 0,
            "constant tail work per append");
        Check(Flatten(prefix) == new string('a', Bcl.MaxUnits), "exact output limit");
        Check(ReferenceEquals(prefix, TextPieces.Join(prefix, "", work)), "empty suffix at limit");
        Throws<InvalidDataException>(() => TextPieces.Join(prefix, "b", work));
        foreach (var (value, count) in marks)
        {
            string expected = new('a', count);
            Check(Flatten(TextPieces.Join(value, "🍎", null)) == expected + "🍎" &&
                Flatten(TextPieces.Join("b", value, null)) == "b" + expected &&
                Flatten(value) == expected, "snapshot isolation");
        }
        object backwards = "";
        for (int i = 0; i < 65536; i++) backwards = TextPieces.Join((i & 1) == 0 ? "æ" : "🎸", backwards, null);
        Check(Flatten(backwards) == string.Concat(Enumerable.Repeat("🎸æ", 32768)), "prepend order");
        object doubled = "xy";
        for (int i = 0; i < 19; i++) doubled = TextPieces.Join(doubled, doubled, null);
        Check(Flatten(doubled) == string.Concat(Enumerable.Repeat("xy", 1 << 19)), "shared subtrees");
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Check(Throws<OperationCanceledException>(() => ((TextPieces)prefix).Flatten(stop.Token))
            .CancellationToken == stop.Token, "cancellation");

        var report = new SourceText(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "text", "FieldLog.gv")),
            "FieldLog.gv");
        var plan = Plan(report);
        string Oracle(string input)
        {
            var log = new StringBuilder();
            int offset = 0;
            foreach (var rune in input.EnumerateRunes())
            {
                if (rune.Value != ' ') log.Append('[').Append(offset).Append("] ").Append(rune).Append('\n');
                offset += rune.Utf16SequenceLength;
            }
            return log.ToString();
        }
        void Runners(SourceText file, string name, params (object Input, object Expected)[] cases)
        {
            var scalar = Plan(file);
            var package = EntryPackage.Read(new GivePackage([file], entries: [name]).Model.Write());
            var link = package.Link([name], [])[name];
            var runner = new EntryRunner(link, (_, _) => throw new Exception("unexpected host"));
            var asyncRunner = new AsyncEntryRunner(link, (_, _, _) => throw new Exception("unexpected host"));
            foreach (var (input, expected) in cases)
            {
                void Verify(Func<object> call)
                {
                    object actual;
                    try { actual = call(); }
                    catch (Exception e) when (ScalarRunner.Classify(e) is { } failure) { actual = failure; }
                    Check(actual.Equals(expected), name + " expected " + expected.ToString()![..Math.Min(40, expected.ToString()!.Length)]);
                }
                Verify(() => ScalarRunner.Run(scalar, input));
                Verify(() => ScalarRunner.RunChecked(scalar, input));
                Verify(() => runner.Run([input]));
                Verify(() => runner.RunChecked([input]));
                Verify(() => asyncRunner.RunAsync([input]).GetAwaiter().GetResult());
                Verify(() => asyncRunner.RunCheckedAsync([input]).GetAwaiter().GetResult());
            }
        }
        foreach (int size in new[] { 0, 1, 16, 128, 1024, 4096 })
        {
            string input = string.Concat(Enumerable.Repeat("a📐 b", size));
            var counts = new TextConstruction();
            var session = new IterationSession(default, null) { Construction = counts };
            string value = (string)ScalarRunner.RunWithProof(plan, input, null, session);
            Check(value == Oracle(input), "field log oracle");
            Check(counts.PackedUnits <= TextPieces.LeafUnits * counts.Joins &&
                counts.Finishes == (value.Length > TextPieces.LeafUnits ? 1 : 0) &&
                counts.FinishedUnits <= value.Length, "finish once and never copy prefix");
            if (size is 1 or 4096)
                Console.WriteLine($"Field log: {size * 4} characters, {counts.Joins} joins, {counts.PackedUnits} short fragment units, {counts.Finishes} finishes, {counts.FinishedUnits} final units.");
        }
        string line = string.Concat(Enumerable.Repeat("a📐 b", 144));
        Runners(report, "FieldLog.main", ("", ""), ("  ", ""), (line, Oracle(line)));
        SourceText Body(string body) => new("namespace Build; public " + body, "Build.gv");
        string pad = new('z', 41);
        var trace = ScalarRunner.Trace(Plan(Body("string main(string s) { return s + s; }")), pad);
        Check(trace.Failure == null && trace.Events.Last(e => e.Operation == "Concat").Value == pad + pad &&
            trace.Events.All(e => !e.Value.Contains("TextPieces")), "trace shows real text");
        var repeat = Body("""
            string main(string seed) {
                var value = seed;
                for(var i = 0; i < 20; i++) { value = value + value; }
                return value;
            }
            """);
        Runners(repeat, "Build.main", ("", ""), ("x", new string('x', Bcl.MaxUnits)),
            ("🎸", ScalarFailure.InvalidValue));
        Runners(Body("""
            int main(string baseText) {
                var value = baseText;
                for (var i=0; i<40; i++) { value = value + 'x'; }
                return Length(value) + CodePointCount(value) + Length(value[2..4]);
            }
            """), "Build.main", ("a🎸", 87), ("", 82));
        Runners(Body("""
            string main(string s) {
                var left = s + "first";
                var changed = left + "second";
                var notes = Append(string[](), left);
                notes = Append(notes, changed);
                notes = ReplaceAt(notes, 1, notes[1] + "!");
                return notes[1] + ":" + notes[0];
            }
            """), "Build.main", (pad, pad + "firstsecond!:" + pad + "first"));
        Runners(Body("""
            string main(string s) {
                var full = s + "🎸";
                var output = "";
                foreach (var c in full) { output = output + c; }
                if (full != output) { return "wrong"; }
                return DecodeUtf8(Utf8(output));
            }
            """), "Build.main", (pad, pad + "🎸"));
        var length = Body("int main(string s) { return Length(s + s); }");
        string half = new('q', Bcl.MaxUnits / 2);
        Runners(length, "Build.main", (half, Bcl.MaxUnits), (half + "a", ScalarFailure.InvalidValue));
        Runners(Body("""int main(string s) { return Recover(Length(s + s), 91); }"""),
            "Build.main", (half, Bcl.MaxUnits), (half + "a", 91));
        var justSize = new TextConstruction();
        var checkLength = new IterationSession(default, null) { Construction = justSize };
        Check(ScalarRunner.RunWithProof(Plan(length), pad, null, checkLength).Equals(82) &&
            justSize.Finishes == 0 && justSize.Joins == 1, "length observes no characters");
        var meter = new CheckedWorkMeter(new(long.MaxValue, long.MaxValue, 246));
        var sessionWithMeter = new IterationSession(default, null) { Construction = new(), Meter = meter };
        Check(ScalarRunner.RunWithProof(Plan(length), pad, null, sessionWithMeter).Equals(82) &&
            meter.Used.DataBytes == 246 && sessionWithMeter.Construction.Joins == 0,
            "full cost and no optimized joins in metered execution");
        var quota = new IterationOptions(2);
        Throws<IterationLimitException>(() => ScalarRunner.RunChecked(plan, "abc", default, quota));
        var read = new SourceText("""
            namespace Printer;
            read string Inspect(string line);
            public string main(string line) { return Inspect(line + "abc") + "!"; }
            """, "Printer.gv");
        var grant = new HostBinding(new("host.Printer.Inspect", ["text"], "text", Effect.Read));
        var linked = new GivePackage([read]).Model.Link(["Printer.main"], [grant])["Printer.main"];
        int attempts = 0;
        object Read(HostBinding binding, object[] input)
        {
            attempts++;
            Check(binding.Contract.Name == grant.Contract.Name && input is [string s] && s == pad + "abc",
                "ordinary callback input");
            return input[0];
        }
        var printer = new EntryRunner(linked, Read);
        var waiting = new AsyncEntryRunner(linked, (binding, input, _) => Task.FromResult(Read(binding, input)));
        Check(printer.Run([pad]).Equals(pad + "abc!") && printer.RunChecked([pad]).Equals(pad + "abc!") &&
            waiting.RunAsync([pad]).GetAwaiter().GetResult().Equals(pad + "abc!") &&
            waiting.RunCheckedAsync([pad]).GetAwaiter().GetResult().Equals(pad + "abc!") &&
            attempts == 4, "no duplicate calls");
        Console.WriteLine($"Managed text construction: {checks} checks.");
    }
}
