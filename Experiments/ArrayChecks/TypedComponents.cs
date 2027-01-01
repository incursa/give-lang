// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.MapExecution;

internal static class TypedComponents
{
    [GiveRecord("Tokens.Trivia")]
    private readonly record struct Trivia(int Start, string Text);
    [GiveRecord("Tokens.Token")]
    private sealed record Token(string Text, Trivia[] Leading);
    [GiveRecord("Tokens.LexResult")]
    private sealed record LexResult(Token[] Tokens);

    [GiveRecord("Station.Window")]
    private readonly record struct Window(int Start, int End);
    [GiveRecord("Station.Reading")]
    private sealed record Reading(Window Period, int Value);
    [GiveRecord("Station.Warning")]
    private sealed record Warning(int Row, string Message);
    [GiveRecord("Station.Batch")]
    private sealed record Batch(Reading[] Rows, Warning[] Warnings);
    [GiveRecord("Station.Report")]
    private sealed record Report(int Revision, Batch Batch);

    private static SourceText Source(string folder, string name) =>
        new(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, folder, name + ".gv")), name + ".gv");
    private static GiveModule Pin(string name, SourceText source)
    {
        var bytes = GiveModule.Create(name, [source]).Write();
        return GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    internal static void Run()
    {
        int checks = 0;
        void Check(bool result, string reason)
        {
            if (!result) throw new Exception(reason);
            checks++;
        }
        void Reject<T>(Action run) where T : Exception
        {
            try { run(); }
            catch (T) { checks++; return; }
            throw new Exception("Expected " + typeof(T).Name);
        }

        var tokens = Source("trivia", "Tokens");
        var highlights = Source("trivia", "Highlights");
        var sample = GivePackage.BindComponent<int, LexResult>("Tokens.Sample", [tokens]);
        var pin = Pin("Tokens", tokens);
        var trim = GivePackage.BindComponent<LexResult, LexResult>("Highlights.TrimPlus", [highlights], [pin]);
        var width = GivePackage.BindComponent<LexResult, int>("Highlights.Width", [highlights, tokens]);
        Check(width.Input.Name == "Tokens.LexResult" && width.Output.Name == "int", "Logical type names");
        foreach (var n in new[] { 0, 1, 2, 31, 32, 33, 257 })
        foreach (bool reference in new[] { false, true })
        {
            var original = reference ? sample.RunChecked(n) : sample.Run(n);
            var changed = reference ? trim.RunChecked(original) : trim.Run(original);
            Check(original.Tokens.Length == 3 && original.Tokens[0].Leading.Length == 0 &&
                original.Tokens[1].Leading.SequenceEqual(Enumerable.Range(1, n).Select(i => new Trivia(i, " "))) &&
                original.Tokens[2].Leading is [var note] && note == new Trivia(n + 2, "/*note*/"), "Nested token rows");
            Check(changed.Tokens[1].Leading.Length == 0 && changed.Tokens[2].Text == "y" &&
                width.Run(original) == 8 + n && width.RunChecked(changed) == 8, "Whole typed round trip");
            changed.Tokens[2].Leading[0] = new(2, "📐");
            Check(width.Run(changed) == 2 && width.Run(original) == 8 + n, "Detached input and output");
        }
        var bad = new LexResult([new("x", []), new("+", [new(-1, " ")]), new("y", [])]);
        Reject<ContractException>(() => trim.Run(bad));
        Reject<ContractException>(() => trim.RunChecked(bad));
        Reject<InvalidDataException>(() => trim.Run(new([new("x", null!)])));
        Reject<InvalidDataException>(() => width.Run(new([new("x", [new(2, "\ud800")])])));
        Reject<InvalidDataException>(() => GivePackage.BindComponent<int, Token[]>("Tokens.Sample", [tokens]));
        Reject<InvalidDataException>(() => GivePackage.BindComponent<LexResult, int>("Tokens.Located", [tokens]));
        Reject<InvalidDataException>(() => new GivePackage([tokens], recordEntries: ["Tokens.Sample"]));
        var publish = GivePackage.BindComponent<int, PublishedRecord>("Tokens.Sample", [tokens]);
        var consume = GivePackage.BindComponent<PublishedRecord, int>("Highlights.Width", [highlights], [pin]);
        var root = publish.Run(2);
        var children = (PublishedRecord[])root.Fields["tokens"];
        var leading = (PublishedRecord[])children[1].Fields["leading"];
        Check(publish.Output.Fields[0].Type.Element!.Name == "Tokens.Token" &&
            publish.Output.Fields[0].Type.Element!.Fields[1].Type.Element!.Name == "Tokens.Trivia" &&
            publish.Output.Fields[0].Type.Capacity > 0 && consume.Run(root) == 10 &&
            consume.RunChecked(root) == 10 && leading[1].Type == "Tokens.Trivia", "Named product boundary");
        Reject<InvalidDataException>(() => consume.Run(root with { Type = "Other.LexResult" }));
        Reject<InvalidDataException>(() => consume.Run(root with { Fields =
            new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase) { ["Tokens"] = children } }));
        Reject<InvalidDataException>(() => consume.Run(root with { Fields =
            new Dictionary<string, object> { ["tokens"] = children, ["other"] = 0 } }));
        Reject<InvalidDataException>(() => consume.Run(root with { Fields =
            new Dictionary<string, object> { ["tokens"] = Array.Empty<Token>() } }));
        var data = GivePackage.BindDataComponent("Tokens.Sample", tokens);
        var sizes = GivePackage.BindDataComponent("Highlights.Width", highlights, modules: [pin]);
        var trimming = GivePackage.BindDataComponent("Highlights.TrimPlus", highlights, [tokens]);
        Reject<InvalidDataException>(() => GivePackage.BindDataComponent("Highlights.Width", tokens, [highlights]));
        Check(data.Input.DataType == typeof(int) && data.Output.DataType == typeof(PublishedRecord) &&
            sizes.Input.Fields.Single().Type.DataType == typeof(PublishedRecord[]), "Source-directed types");
        foreach (bool checkedMode in new[] { true, false })
        {
            Check(data.TryRun(2, checkedMode, outputLimit: 33) is ScalarResult<object>.Success { Value: PublishedRecord value }
                && sizes.TryRun(value, checkedMode) is ScalarResult<object>.Success { Value: 10 }
                && trimming.TryRun(value, checkedMode) is ScalarResult<object>.Success { Value: PublishedRecord copy }
                && sizes.Run(copy).Equals(8), "Source-directed nested typed transfer");
            Reject<InvalidDataException>(() => data.TryRun(2L, checkedMode));
            Reject<InvalidDataException>(() => data.TryRun(2, checkedMode, outputLimit: 32));
            Reject<ArgumentOutOfRangeException>(() => data.TryRun(2, checkedMode, outputLimit: -1));
            Reject<InvalidDataException>(() => sizes.TryRun(root, checkedMode, outputLimit: 0));
            Reject<EntryCallLimitException>(() => sizes.TryRun(root, checkedMode, callLimit: 2));
            Reject<IterationLimitException>(() => sizes.TryRun(root, checkedMode, iterations: new(5)));
            Reject<OperationCanceledException>(() => sizes.TryRun(root, checkedMode, new CancellationToken(true)));
            var thrown = new InvalidDataException("Observer failed while visiting a token.");
            try
            {
                sizes.TryRun(root, checkedMode, iterations: new(observe: _ => throw thrown));
                throw new Exception("An observer fault matched a Give result.");
            }
            catch (InvalidDataException error) { Check(ReferenceEquals(thrown, error), "Observer identity"); }
            Check(trim.TryRun(bad, checkedMode) is ScalarResult<LexResult>.Failure { Kind: ScalarFailure.Contract } &&
                data.TryRun(-1, checkedMode) is ScalarResult<object>.Failure { Kind: ScalarFailure.Contract },
                "Validator and computation failures have the same named contract outcome");
        }
        var saved = leading[1];
        leading[1] = saved with { Type = "Foreign.Trivia" };
        Reject<InvalidDataException>(() => consume.Run(root));
        leading[1] = saved with { Fields = new Dictionary<string,object> { ["start"] = 1L, ["text"] = " " } };
        Reject<InvalidDataException>(() => consume.Run(root));
        leading[1] = saved with { Fields = new Dictionary<string,object> { ["start"] = -1, ["text"] = " " } };
        Reject<ContractException>(() => consume.Run(root));
        foreach (bool check in new[] { true, false })
        {
            leading[1] = saved;
            var observer = new IterationOptions(observe: _ => leading[1] = null!);
            Check((check ? consume.RunChecked(root, iterations: observer) : consume.Run(root, iterations: observer)) == 10 &&
                leading[1] == null, "Observer cannot change the detached snapshot");
            Reject<InvalidDataException>(() => consume.Run(root));
            leading[1] = saved;
            Reject<EntryCallLimitException>(() =>
            {
                if (check) consume.RunChecked(root, callLimit: 2);
                else consume.Run(root, callLimit: 2);
            });
            Reject<IterationLimitException>(() =>
            {
                if (check) consume.RunChecked(root, iterations: new(5));
                else consume.Run(root, iterations: new(5));
            });
        }
        var station = Source("batches", "Station");
        var review = Source("batches", "Review");
        var readings = GivePackage.BindComponent<int, Report>("Station.Sample", [station]);
        var correct = GivePackage.BindComponent<Report, Report>("Review.Correct", [review], [Pin("Station", station)]);
        var first = GivePackage.BindComponent<Report, int>("Review.First", [station, review]);
        foreach (var reference in new[] { true, false })
        {
            Reject<DivideByZeroException>(() => { if (reference) readings.RunChecked(0); else readings.Run(0); });
            var report = reference ? readings.RunChecked(4) : readings.Run(4);
            var repaired = reference ? correct.RunChecked(report) : correct.Run(report);
            Check(first.RunChecked(report) == 30 && first.Run(repaired) == 99 && report.Batch.Warnings.Length == 0 &&
                report.Revision == 7, "Typed readings and immutable edit");
            report.Batch.Rows[1] = new(new(3, 3), 3);
            Reject<ContractException>(() => { if (reference) first.RunChecked(report); else first.Run(report); });
        }
        foreach (bool reference in new[] { true, false })
        {
            // Keeping the bound component alive must keep neither a previous
            // input nor the child collection removed from a returned record.
            var old = ReleaseBatch(trim, reference, false);
            var invalid = ReleaseBatch(trim, reference, true);
            var recent = trim.Run(sample.Run(2));
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
            Check(old.Concat(invalid).All(handle => !handle.IsAlive), "Bound method held a completed batch");
            Check(recent.Tokens[1].Leading.Length == 0, "Reused handle");
            GC.KeepAlive(recent);
            GC.KeepAlive(trim);
        }
        Console.WriteLine($"PASS {checks} typed component checks");
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference[] ReleaseBatch(GiveComponent<LexResult, LexResult> trim, bool reference, bool fail)
    {
        string note = new('z', 256 * 1024);
        var leading = new[] { new Trivia(fail ? -1 : 1, note) };
        var input = new LexResult([new("x", []), new("+", leading)]);
        var weak = new List<WeakReference> { new(input), new(input.Tokens), new(leading), new(note) };
        try
        {
            var result = reference ? trim.RunChecked(input) : trim.Run(input);
            if (fail || result.Tokens[1].Leading.Length != 0) throw new Exception("Expected a trimmed batch");
            weak.Add(new(result));
            weak.Add(new(result.Tokens));
        }
        catch (ContractException) when (fail) { }
        return [.. weak];
    }
}
