// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class BatchRecords
{
    private static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
    private static (ReadOnlyMemory<byte>, string) Saved(byte[] data) => (data, Hash(data));
    private static byte[] Replace(byte[] data, string before, string after) =>
        Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(data).Replace(before, after));
    private static string Example(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "batches", name + ".gv"));

    internal static async Task VerifyCases(EntryPackage model, string[] entries,
        Action<bool, string> Check, params (int Entry, int Input, object Expected)[] cases)
    {
        foreach (var original in new[] { model, GiveSpecialization.Apply(model) })
        {
            var reopened = EntryPackage.Read(original.Write());
            foreach (var group in cases.GroupBy(row => row.Entry))
            {
                string entry = entries[group.Key];
                var link = reopened.Link([entry], [])[entry];
                var sync = new EntryRunner(link, (_, _) => throw new Exception("Unexpected host call"));
                var asyncRunner = new AsyncEntryRunner(link, (_, _, _) => throw new Exception("Unexpected host call"));
                foreach (var (_, n, expected) in group)
                for (int mode = 0; mode < 4; mode++)
                {
                    object actual;
                    try
                    {
                        actual = mode switch
                        {
                            0 => sync.RunChecked([n]),
                            1 => sync.Run([n]),
                            2 => await asyncRunner.RunCheckedAsync([n]),
                            _ => await asyncRunner.RunAsync([n])
                        };
                    }
                    catch (Exception e) when (ScalarRunner.Classify(e) is { } failure) { actual = failure.ToString(); }
                    Check(actual.Equals(expected), $"{entry}({n}) mode {mode}: expected {expected}, got {actual}");
                }
            }
        }
    }

    public static async Task Run()
    {
        int checks = 0;
        void Check(bool value, string message)
        {
            if (!value) throw new Exception(message);
            checks++;
        }
        void Refuse(Action action, string message)
        {
            try { action(); }
            catch (InvalidDataException e) when (e.Message.Contains(message, StringComparison.Ordinal))
            {
                checks++;
                return;
            }
            throw new Exception("Expected " + message);
        }

        var station = Example("Station");
        var review = Example("Review");
        var office = Example("Office");
        SourceText A(string body) => new(body, "Station.gv");
        SourceText B(string body) => new(body, "Review.gv");
        SourceText C(string body) => new(body, "Office.gv");
        var a = A(station);
        var b = B(review);
        var c = C(office);
        var audit = new SourceText("""
            namespace Audit;
            import Station;
            import Review;
            public int FirstOnly(int n) { return First(Sample(n)); }
            public int Period(int n) { return Duration(Sample(n)); }
            public int Message(int n) { return Length(Sample(n).batch.warnings[0].message); }
            public int Summary(int n) { return Sample(n).revision + Size(Sample(n)); }
            public int Left(int n) { return First(Sample(n)) + Sample(1).batch.warnings[0].row; }
            public int Right(int n) { return Sample(1).batch.warnings[0].row + First(Sample(n)); }
            public int Caught(int n) { return Recover(First(Sample(n)), -7); }
            public int Empty(int n) { return Size(Report(n, Batch(Reading[](), Warning[]()))); }
            public int UpdatedStart(int n) { return Correct(Sample(n)).batch.rows[0].period.start; }
            public serial int Complete(int n) { var report = Sample(n); return Size(report); }
            """, "Audit.gv");
        string[] entries = ["Office.main", "Audit.FirstOnly", "Audit.Period", "Audit.Message",
            "Audit.Summary", "Audit.Left", "Audit.Right", "Audit.Caught", "Audit.Empty",
            "Audit.UpdatedStart", "Audit.Complete"];
        byte[] producer = GiveModule.Create("Station", [a]).Write();
        var library = GiveModule.Read(producer, Hash(producer));
        byte[] consumer = GiveModule.CreateWithImports("Review", [b], [library], new()).Write();
        var pair = GiveModule.ReadMany([Saved(consumer), Saved(producer)], new());
        Check(Encoding.UTF8.GetString(producer).Contains("give.module.v45") &&
            Encoding.UTF8.GetString(consumer).Contains("give.module.v46"), "Incorrect collection profiles");
        var source = new GivePackage([audit, a, c, b], entries: [.. entries]);
        var mixed = new GivePackage([c, b, audit], modules: [library], entries: [.. entries]);
        var packed = new GivePackage([audit, c], modules: pair, entries: [.. entries]);
        var bytes = packed.Model.Write();
        Check(bytes.SequenceEqual(source.Model.Write()) && bytes.SequenceEqual(mixed.Model.Write()),
            "Source, mixed and sealed models differ");
        var steps = packed.Model.Definitions.Single(d => d.Name == "Office.main").Plan.Steps.Select(s => s.Activity).ToArray();
        var sample = steps.Single(s => s.Name == "call.Station.Sample");
        var correct = steps.Single(s => s.Name == "call.Review.Correct");
        Check(sample.Type.StartsWith("record.Report.revision.int.batch.(Batch.rows.(Array_Reading.", StringComparison.Ordinal) &&
            sample.Type.Contains("warnings.(Array_Warning.") && sample.Type.EndsWith("@unit.Station", StringComparison.Ordinal),
            "Lost the typed batch or its owner");
        Check(correct.Type == sample.Type && correct.Inputs is [var from] && from == sample.Id &&
            steps.Where(s => s.Name == "call.Review.First").Select(s => s.Inputs.Single())
                .Order().SequenceEqual(new[] { sample.Id, correct.Id }.Order()),
            "Calls must consume the two typed values directly");

        Task RunCases(EntryPackage model, params (int Entry, int Input, object Expected)[] cases) =>
            VerifyCases(model, entries, Check, cases);
        await RunCases(packed.Model, (0, 0, 3), (0, 4, 149), (0, -1, -1), (0, 2, 179), (0, int.MinValue, 119),
            (1, 0, "DivisionByZero"), (1, 4, 30), (2, 0, 20), (3, 0, 7), (3, 1, "Bounds"), (4, 0, 9),
            (5, 0, "DivisionByZero"), (6, 0, "Bounds"), (7, 0, -7), (7, 5, 24), (8, 1, 0),
            (9, 4, 0), (10, 4, 2), (10, 0, "DivisionByZero"));

        // Changing only the nested Window validator must reach a selected
        // period through two modules. The old package remains usable.
        string tightened = station.Replace("start < end", "start > 0");
        var edit = A(tightened);
        var warm = new GivePackage([edit, b, c, audit], source, entries: [.. entries]);
        var changed = GiveModule.Create("Station", [edit]).Write();
        Refuse(() => GiveModule.ReadMany([Saved(consumer), Saved(changed)], new()), "Stale pin");
        var next = GiveModule.Read(changed, Hash(changed));
        var rebuilt = GiveModule.CreateWithImports("Review", [b], [next], new()).Write();
        var fresh = new GivePackage([c, audit], modules: GiveModule.ReadMany([Saved(changed), Saved(rebuilt)], new()),
            entries: [.. entries]);
        Check(warm.Model.Write().SequenceEqual(fresh.Model.Write()), "Stale nested validator on warm build");
        await RunCases(warm.Model, (2, 4, "Contract"), (4, 0, 9), (1, 4, 30), (9, 4, "Contract"));
        await RunCases(source.Model, (2, 4, 20));

        // A validator on the enclosing report itself runs even when
        // the only demand is the number of rows. It can skip their values.
        var guarded = A(station.Replace("Batch batch;", "Batch batch; requires Accepted;") +
            "private bool Accepted(int revision,Batch batch){return Count(batch.warnings) == 0;}");
        var validated = new GivePackage([guarded, b, c, audit], source, entries: [.. entries]);
        await RunCases(validated.Model, (0, 0, "Contract"), (0, 4, 149), (1, 0, "Contract"), (4, 0, "Contract"));

        // Function signatures retain the owner even when the consumer
        // publishes no types of its own.
        var other = A(station.Replace("namespace Station;", "namespace Elsewhere;"));
        Refuse(() => new GivePackage([a, b, other, C(office.Replace("import Station;", "import Elsewhere;"))]), "GV4011");
        Refuse(() => new GivePackage([a, b, C(office.Replace("import Station;", ""))]), "GV4011");
        Refuse(() => new GivePackage([a, b, C(office.Replace("Size(original)", "Count(original.batch.rows.c0)"))]), "MS5100");
        Refuse(() => new GivePackage([a, b, C(office.Replace("public int main", "read int R(int n); public int main"))]), "GV4011");
        Refuse(() => new GivePackage([a], entries: ["Station.Sample"]), "owned scalar");
        Refuse(() => new GivePackage([a], recordEntries: ["Station.Sample"]), "GV4011");
        Refuse(() => GiveModule.Link(SyntaxTree.ParseGiveText(c), pair), "GV2130");
        Refuse(() => GiveModule.Create("Station", [A(station.Replace("public record Reading", "private record Reading"))]), "GV4011");
        // A rack of reports carries two independently sized child arrays
        // through Batch, with a validated Window inside each reading.
        var rack = A(station + """
            public record Rack { Report[] all; }
            public Rack Collect(int n) {
                return Rack(Append(Append(Report[](), Sample(n)), Sample(4)));
            }
            """);
        var useRack = C("""
            namespace Office;
            import Station;
            public int main(int n) {
                var reports = Collect(n).all;
                return Count(reports[0].batch.warnings) + reports[1].batch.rows[0].period.end;
            }
            """);
        byte[] rackBytes = GiveModule.Create("Station", [rack]).Write();
        var racks = new GivePackage([useRack], modules: [GiveModule.Read(rackBytes, Hash(rackBytes))], entries: ["Office.main"]);
        Check(Encoding.UTF8.GetString(rackBytes).Contains("give.module.v47") &&
            racks.Model.Write().SequenceEqual(new GivePackage([rack, useRack], entries: ["Office.main"]).Model.Write()),
            "Nested rack models differ");
        await RunCases(racks.Model, (0, 0, 11), (0, 2, 10));
        var old = Replace(producer, "give.module.v45", "give.module.v43");
        Refuse(() => GiveModule.Read(old, Hash(old)), "GV4011");
        var older = Replace(consumer, "give.module.v46", "give.module.v44");
        Refuse(() => GiveModule.ReadMany([Saved(older), Saved(producer)], new()), "GV2130");
        var fake = Replace(producer, "\"type\":\"Reading[]\"", "\"type\":\"Warning[]\"");
        Refuse(() => GiveModule.Read(fake, Hash(fake)), "metadata");
        // A nested row can also travel on its own. There need not be an
        // unrelated aggregate declaration to authorize the deeper layout.
        var rows = A(station[..station.IndexOf("public record Warning", StringComparison.Ordinal)] + """
            public Reading[] Load(int n) {
                return Append(Reading[](), Reading(Window(1,4), 42 / n));
            }
            """);
        byte[] direct = GiveModule.Create("Station", [rows]).Write();
        Check(Encoding.UTF8.GetString(direct).Contains("give.module.v45"), "Nested rows need the structured profile");
        var rowClient = C("namespace Office; import Station; public int main(int n){return Load(n)[0].period.end;}");
        var directPackage = new GivePackage([rowClient], modules: [GiveModule.Read(direct, Hash(direct))],
            entries: ["Office.main"]);
        Check(directPackage.Model.Write().SequenceEqual(new GivePackage([rows, rowClient], entries: ["Office.main"]).Model.Write()),
            "Direct nested row changed on import");
        await RunCases(directPackage.Model, (0, 0, 4), (0, 7, 4));

        // Primitive arrays use the owning type's layout. Scalar arrays
        // alone are still not public function arguments or results.
        const string table = """
            namespace Station;
            public record Cells { int[] scores; string[] labels; }
            public record Sheet { Cells data; }
            public Sheet Make(int n) {
                return Sheet(Cells(Append(int[](), n), Append(string[](), "📐")));
            }
            """;
        var cells = A(table);
        var tally = B("namespace Review; import Station; public int Total(Sheet s){" +
            "return s.data.scores[0] + Length(s.data.labels[0]);}");
        var desk = C("namespace Office; import Station; import Review; public int main(int n){return Total(Make(n));}");
        byte[] sheet = GiveModule.Create("Station", [cells]).Write();
        byte[] total = GiveModule.CreateWithImports("Review", [tally], [GiveModule.Read(sheet, Hash(sheet))], new()).Write();
        var sheets = new GivePackage([desk], modules: GiveModule.ReadMany([Saved(sheet), Saved(total)], new()),
            entries: ["Office.main"]);
        Check(sheets.Model.Write().SequenceEqual(new GivePackage([cells, tally, desk], entries: ["Office.main"]).Model.Write()),
            "Primitive fields changed on import");
        await RunCases(sheets.Model, (0, 12, 14), (0, int.MaxValue, "Overflow"));
        Refuse(() => GiveModule.Create("Station", [A(table + "public int[] Bare(){return int[]();}")]), "GV4011");
        Refuse(() => new GivePackage([cells, tally, C("namespace Office; import Station; import Review;" +
            "private record Array_int{int field;} public int main(int n){return Total(Make(n));}")]), "GV4011");
        Console.WriteLine($"PASS {checks} nested collection checks");
    }
}
