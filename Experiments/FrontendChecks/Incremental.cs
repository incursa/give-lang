// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

internal static partial class FrontendChecks
{
    private static string ManyFunctions() =>
        "namespace Demo;\r\n// 𝄞\n" + string.Concat(Enumerable.Range(0, 99).Select(i =>
            $"{(i % 3 == 0 ? "private " : i % 3 == 1 ? "internal " : "")}int M{i}(int n) {{ return n + {i}; }}\r\n")) +
        "public int main(int n) { return M50(n) + M90(n); }\n// tail 🪴";

    private static int Shared(SyntaxTree first, SyntaxTree second) =>
        first.RootOccurrence.Children().Zip(second.RootOccurrence.Children(), (a, b) => a.IsIncrementallyIdenticalTo(b))
            .Count(shared => shared);

    private static void IncrementalParsing()
    {
        var source = ManyFunctions();
        var first = Read(source, "Many.gv");
        Check(first.Diagnostics.IsEmpty && first.Root.Functions.Length == 100, "100 functions");
        int start = source.IndexOf("50;", StringComparison.Ordinal);
        var edit = new TextChange(new(start, 2), "50000");
        var updated = first.WithChanges([edit]);
        var expected = source.Remove(start, 2).Insert(start, edit.NewText);
        var full = first.WithChanges([new(new(0, source.Length), expected)]);
        var fresh = Read(expected, "Many.gv");
        SameSyntax(updated, fresh);
        SameSyntax(full, fresh);
        Check(Shared(first, updated) == 99 && Shared(first, full) == 0 && Shared(fresh, updated) == 0,
            "Expected only the affected function to be reparsed");
        Check(!first.RootOccurrence.IsIncrementallyIdenticalTo(updated.RootOccurrence), "Shared changed root");
        Check(first.Root.Functions[90].Name.Span.Start + 3 == updated.Root.Functions[90].Name.Span.Start &&
            first.ToFullString() == source, "Incorrect delta after an expanding edit");
        Check(ReferenceEquals(first.Root.Functions[20].Name, updated.Root.Functions[20].Name) &&
            !ReferenceEquals(first.Root.Functions[90].Name, updated.Root.Functions[90].Name), "Positioned token sharing");
        foreach (var (oldFunction, newFunction) in first.Root.Functions.Zip(updated.Root.Functions))
        {
            Check(!ReferenceEquals(oldFunction, newFunction) &&
                ReferenceEquals(updated.FindToken(newFunction.Name.Span.Start), newFunction.Name), "Stale positioned function");
            var oldSlot = first.FindOccurrence(oldFunction.Name.Span.Start);
            var newSlot = updated.FindOccurrence(newFunction.Name.Span.Start);
            Check(oldSlot.IsIncrementallyIdenticalTo(newSlot) == (oldFunction.Name.Text != "M50") && !oldSlot.Equals(newSlot),
                "Confused structural reuse with identity");
        }
        var original = new GiveCompilation([first]);
        var warm = new GiveCompilation([updated], previous: original);
        var oldCall = Use(first, "M90");
        var moved = Use(updated, "M90");
        Check(oldCall.Name.Span.Start + 3 == moved.Name.Span.Start &&
            first.FindOccurrence(oldCall.Name.Span.Start).IsIncrementallyIdenticalTo(updated.FindOccurrence(moved.Name.Span.Start)),
            "Caller subtree was not shared");
        Check(ReferenceEquals(warm.GetSemanticModel(updated).GetCall(moved)?.Symbol?.Declaration, updated.Root.Functions[90]) &&
            warm.GetSemanticModel(updated).GetCall(oldCall) == null &&
            warm.GetSemanticModel(updated).GetDeclaredSymbol(first.Root.Functions[0]) == null, "Foreign reference after reuse");
        var model = Execute(warm, 50104);
        Check(Execute(new([fresh]), 50104).SequenceEqual(model) && Execute(new([full]), 50104).SequenceEqual(model),
            "Cold versus incremental model");
        Execute(original, 154);
        var undo = updated.WithChanges([new(new(start, 5), "50")]);
        SameSyntax(undo, first);
        Check(Shared(undo, updated) == 99 && Shared(undo, first) == 99, "Lost multi-generation sharing");
        Execute(new([undo], previous: warm), 154);

        int firstGap = source.IndexOf("n + 0", StringComparison.Ordinal);
        var batch = first.WithChanges([new(new(firstGap, 0), "/*🪺*/"), new(new(firstGap, 0), "\r\n "),
            new(new(start, 2), "(3 + 4) * 5")]);
        SameSyntax(batch, Read(source.Replace("n + 50;", "n + (3 + 4) * 5;").Insert(firstGap, "/*🪺*/\r\n "), "Many.gv"));
        Check(Shared(batch, first) == 98, "Two edited bodies");
        var duplicate = first.WithChanges([]);
        Check(!ReferenceEquals(duplicate, first) && !ReferenceEquals(duplicate.SourceText, first.SourceText) &&
            Shared(duplicate, first) == 100, "Empty batch must create a snapshot");
        Reject<ArgumentException>(() => first.WithChanges([edit, edit]), "Overlapping edits");
        Reject<ArgumentOutOfRangeException>(() => first.WithChanges([new(new(source.Length + 1, 0), "x")]), "Invalid edit");
        using var cancellation = new CancellationTokenSource();
        int runs = 0;
        IEnumerable<TextChange> Changes()
        {
            runs++;
            yield return edit;
            cancellation.Cancel();
        }
        Reject<OperationCanceledException>(() => first.WithChanges(Changes(), cancellation.Token), "Canceled batch");
        Check(runs == 1 && first.ToFullString() == source, "Replayed or partially published changes");

        const string small = "namespace Test;\r\n" +
            "int A(int n){return n+11;} // 🕵️\r\n" +
            "private int B(int a, int b){return (a-b)*a;}\n" +
            "internal int C(int n){return B(A(n),-n);}\n" +
            "int D(int n){return n.items[^1].Value(n, 2);}\r\n" +
            "int E(int n){return n.parts[1..^2][0];}\r\n" +
            "int F(int n){return n;}\r\n" +
            "string G(){return \"// \\\" 🪴\";}\r\n";
        var sample = Read(small);
        Check(sample.Diagnostics.IsEmpty, string.Join(" ", sample.Diagnostics));
        int literal = small.IndexOf("11", StringComparison.Ordinal);
        var bigger = sample.WithChanges([new(new(literal, 2), "100000")]);
        SameSyntax(bigger, Read(small.Replace("11", "100000")));
        Check(Shared(sample, bigger) == 6, "Index, argument or member projection");
        Inspect.Verify(bigger);

        foreach (string replacement in new[] { "1/* gap */+2", " 1\r\n ", "(n)", "n.F(4)", "12*3", "3>>>1", "1- -2" })
        {
            var changed = sample.WithChanges([new(new(literal, 2), replacement)]);
            SameSyntax(changed, Read(small.Replace("11", replacement)));
            Check(Shared(sample, changed) == 6, $"Failed local edit {replacement}");
        }
        foreach (string replacement in new[] { "/*", "//", "2;", "\"", "\"\"\"", "?", "0; } int New(){return 1", "1/*🪴", "(", "F(1, ", "" })
        {
            string broken = small.Replace("11", replacement);
            var changed = sample.WithChanges([new(new(literal, 2), replacement)]);
            SameSyntax(changed, Read(broken));
            Check(Shared(sample, changed) == 0, "Reused damaged or changed context");
            SameSyntax(changed.WithChanges([new(new(literal, replacement.Length), "11")]), sample);
        }
        foreach (var (before, after) in new[] { ("Test", "A.B"), ("A(int", "Read(int"), ("private", "public"), ("n+11;}", "n+11;") })
        {
            var change = new TextChange(new(small.IndexOf(before, StringComparison.Ordinal), before.Length), after);
            var changed = sample.WithChanges([change]);
            SameSyntax(changed, Read(small.Remove(change.Span.Start, before.Length).Insert(change.Span.Start, after)));
            Check(Shared(sample, changed) == 0, "Reused across declaration boundary");
        }
        var generic = Read(Demo);
        var genericEdit = generic.WithChanges([new(new(Demo.IndexOf("+ 1", StringComparison.Ordinal) + 2, 1), "2")]);
        SameSyntax(genericEdit, Read(Demo.Replace("+ 1", "+ 2")));
        Check(Shared(generic, genericEdit) == 0, "Generic context bypassed full parsing");
        DifferentialEdits();
    }

    private static void DifferentialEdits()
    {
        const string source = "namespace Demo;\nint Before(int n){return n;}\r\n" +
            "private int F(int n){ return n + (25 - 1) * Before(n); }\n" +
            "public int main(int n){return F(n);}\r// end";
        string[] pieces = ["", "1", "+", "-", "!", "*", "(", ")", ">>", ">", "/", "/*", "*/", "//", "n", " \t",
            "\r", "\r\n", "\n// 🎈\n", "/* x */", "?", ";", "false", "\"", "$\"", "n + n", "\ud800", "}", "{", "0x1"];
        int lo = source.IndexOf("{ return", StringComparison.Ordinal) + 1;
        int hi = source.IndexOf(" }\n", StringComparison.Ordinal) + 1;
        var original = Read(source);
        var random = new Random(731);
        int reused = 0;
        for (int i = 0; i < 240; i++)
        {
            int pos = random.Next(lo, hi + 1);
            int count = random.Next(Math.Min(5, hi - pos) + 1);
            string insert = pieces[random.Next(pieces.Length)];
            var next = original.WithChanges([new(new(pos, count), insert)]);
            var expected = Read(source.Remove(pos, count).Insert(pos, insert));
            SameSyntax(next, expected);
            if (Shared(next, original) == 2) reused++;
            if (i % 8 == 0) SameSyntax(next.WithChanges([new(new(pos, insert.Length), source.Substring(pos, count))]), original);
        }
        Check(reused is > 0 and < 240, "Differential edits missed reuse or fallback");
        var preserve = Read(source);
        var siblings = new SyntaxTree[16];
        Parallel.For(0, siblings.Length, i =>
            siblings[i] = preserve.WithChanges([new(new(source.IndexOf("25", StringComparison.Ordinal), 2), i.ToString())]));
        for (int i = 0; i < siblings.Length; i++)
        {
            SameSyntax(siblings[i], Read(source.Replace("25", i.ToString())));
            Check(Shared(siblings[i], preserve) == 2 && Shared(siblings[i], siblings[(i + 1) % siblings.Length]) == 2,
                "Concurrent edits disagreed about shared structure");
        }
    }
}
