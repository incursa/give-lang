// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class RecordTransformThresholdChecks
{
    private const string Types = """
        shape Positive { int n; requires Valid; }
        record Small extends Positive { int code; requires Accept; }
        record Box { Small left; Small right; int tag; requires Active; }
        bool Valid(int n){return n>0;}
        bool Accept(int n,int code){return 10/code>0;}
        bool Active(Small left,Small right,int tag){return tag+1>0;}
        """;

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception("Record transform threshold " + detail);
    }

    private static PublishedRecord Input(int n, int b, int m, int d, int tag = 1)
    {
        // The host supplies fields in reverse declaration order.
        static PublishedRecord Part(int x, int y) =>
            new("Small", new Dictionary<string, object> { ["code"] = y, ["n"] = x });
        return new("Box", new Dictionary<string, object>
            { ["tag"] = tag, ["right"] = Part(m, d), ["left"] = Part(n, b) });
    }

    private static Func<PublishedRecord, bool, object> Retained(GiveAnalysis analysis)
    {
        var wire = analysis.Transform?.Write() ?? throw new Exception(string.Join("\n", analysis.Diagnostics));
        var plan = TransformPlan.Read(wire);
        Check(plan.Version == TransformPlan.RecordSchema && plan.Write().SequenceEqual(wire), "wire");
        var runner = new EntryRunner(plan.Package.Link([plan.Name], [])[plan.Name],
            (_, _) => throw new Exception("Unexpected provider"));
        return (input, prepared) =>
        {
            var args = TransformArguments.Bind(plan, input);
            return prepared ? runner.Run(args) : runner.RunChecked(args);
        };
    }

    private static int IntermediateRecords()
    {
        // Pick costs one selection until scalar projection expands it into
        // sixteen. A scalar payload can still need only one field.
        string fields = string.Concat(Enumerable.Range(0, 16).Select(i => $"int f{i};"));
        string middle = string.Concat(Enumerable.Repeat(",n", 14));
        int total = 0;
        foreach (int count in new[] { 15, 16, 17, 64 })
        foreach (string other in new[] { "7", "1/0" })
        {
            object Expected(int n) => n != 0 ? n : other == "7" ? 7 : ScalarFailure.DivisionByZero;
            string first = $"r{count}.f0";
            int selected = count == 15 ? 16 * count : count;
            Verify(count, other, first, Expected, selected);
            Verify(count, other, $"Attempt({first})", n => n == 0 && other == "1/0"
                ? new PublishedResult(2, null) : new PublishedResult(0, Expected(n)), selected, publish: "IntResult");
            // Optional adds one selection for the tag. An absent payload must stay dormant.
            Verify(count, other, $"Optional(n,{first})", n => n == 0
                ? new PublishedOption(false, null) : new PublishedOption(true, n), selected + 1, publish: "IntOption");
            if (count == 15) continue;

            // Same answers, but every selected field is now required. The
            // extra subtractions are exact for every input, including int.MinValue.
            string all = first + string.Concat(Enumerable.Range(1, 15).Select(i => $"+(r{count}.f{i}-n)"));
            Verify(count, other, all, Expected, null);
        }

        Verify(16, "7", "Attempt(r16.f0)", n => new PublishedResult(0, n == 0 ? 7 : n),
            16, last: "1/0", publish: "IntResult");
        Verify(16, "1/0", "Optional(1,r16.f0)", n => n == 0
            ? ScalarFailure.DivisionByZero : new PublishedOption(true, n), 17, publish: "IntOption");

        // Recover observes the entire row. Publishing a scalar outcome cannot
        // discard that demand or turn it into a retained record boundary.
        foreach (var (type, result) in new[] { ("IntResult", "Attempt(Recover(r16,r0).f0)"),
            ("IntOption", "Optional(n,Recover(r16,r0).f0)") })
        {
            string source = Picks(16, "7", result, "1/0", false, false, type);
            var analysis = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(source, "Whole.gv")));
            Check(analysis.Scalar == null && analysis.Transform == null &&
                analysis.Diagnostics is [{ Code: "GV3000" }], $"whole-row recovery in {type}");
            total++;
        }

        // Demand is a set of offsets. Repeated reads share one selection,
        // even when the fields are read in reverse declaration order.
        Verify(16, "7", "r16.f15+r16.f0+r16.f15", n => n == 0 ? 17 : 3 * n, 32, last: "5");
        Verify(16, "7", "r16.f0", n => n == 0 ? 7 : n, 16, last: "1/0");
        Verify(16, "7", "Recover(r16,r0).f0", n => n, null, last: "1/0");
        Verify(16, "7", "r16.f0", _ => ScalarFailure.DivisionByZero, null, last: "1/0", serial: true);
        Verify(16, "7", "r16.f0", n => n > 0 ? n : ScalarFailure.Contract, 16, validate: true);

        // Each nested step starts at a nonzero offset. Selecting the row
        // before reading the amount must agree with selecting the amounts.
        Nested(15, "return if(n){r15.price.pair.amount}else{other.price.pair.amount};",
            n => n == 0 ? 7 : n, 241);
        foreach (int count in new[] { 15, 16, 17, 64 })
            Nested(count, $"return r{count}.price.pair.amount;", n => n == 0 ? 7 : n, count == 15 ? 240 : count);
        Nested(16, "var p=r16.price;var q=p.pair;return q.amount+q.spare+p.units+q.amount;",
            n => n == 0 ? 19 : 4 * n, 48, spare: "5");
        Nested(16, "return r16.price.pair.amount;", n => n == 0 ? 7 : n, 16, spare: "1/0");
        Nested(16, "return r16.price.pair.spare;", n => n == 0 ? ScalarFailure.DivisionByZero : n, 16, spare: "1/0");
        Nested(16, "return r16.price.pair.amount;", n => n > 0 ? n : ScalarFailure.Contract, 16, validate: true);
        Nested(16, "return r16.price.pair.amount;", _ => ScalarFailure.DivisionByZero, null, spare: "1/0", serial: true);
        Nested(16, "return Recover(r16.price.pair,r0.price.pair).amount+r16.price.pair.amount;",
            n => n == 0 ? 7 : 2 * n, null, spare: "1/0");
        return total;

        string Chain(int count) => string.Concat(Enumerable.Range(1, count).Select(i =>
            $"var r{i}=Pick(n,r{i-1},other);"));

        void Nested(int count, string body, Func<int, object> expected, int? selections,
            string spare = "n", bool validate = false, bool serial = false)
        {
            string padding = string.Concat(Enumerable.Range(0, 12).Select(i => $"int pad{i};"));
            string tail = string.Concat(Enumerable.Repeat(",n", 12));
            string rule = validate ? "requires Positive;" : "";
            var source = $"record Pair{{int spare;int amount;{rule}}}" +
                (validate ? "bool Positive(int spare,int amount){return spare>0;}" : "") +
                "record Price{int units;Pair pair;}" +
                $"record Row{{int tag;Price price;{padding}}}" +
                "Row Pick(int n,Row a,Row b){if(n){return a;}else{return b;}}" +
                (serial ? "serial " : "") + $"int main(int n){{var r0=Row(n,Price(n,Pair(n,n)){tail});" +
                $"var other=Row(n,Price(n,Pair({spare},7)){tail});{Chain(count)}{body}}}";
            Compare(source, count, body, expected, selections);
        }

        void Verify(int count, string other, string result, Func<int, object> expected, int? selections,
            string last = "n", bool serial = false, bool validate = false, string publish = "int") =>
            Compare(Picks(count, other, result, last, serial, validate, publish), count, result, expected, selections);

        string Picks(int count, string other, string result, string last, bool serial, bool validate, string publish)
        {
            string picks = Chain(count);
            string rule = validate ? "requires Valid;" : "";
            string validator = validate ? $"bool Valid({fields.TrimEnd(';').Replace(';', ',')}){{return f15>0;}}" : "";
            return $"record Row{{{fields}{rule}}}{validator}" +
                "Row Pick(int n,Row a,Row b){if(n){return a;}else{return b;}}" +
                (serial ? "serial " : "") + $"{publish} main(int n){{var r0=Row(n{middle},n);" +
                $"var other=Row({other}{middle},{last});{picks}return {result};}}";
        }

        void Compare(string source, int count, string result, Func<int, object> expected, int? selections)
        {
            var tree = SyntaxTree.ParseGiveText(new SourceText(source, "Pick.gv"));
            var analysis = DataCompiler.AnalyzeGive(tree);
            Check(analysis.Diagnostics.IsEmpty, string.Join("\n", analysis.Diagnostics));
            Func<int, bool, object> run;
            if (selections != null)
            {
                var wire = analysis.Scalar?.Write() ?? throw new Exception($"Expected a scalar plan at {count} selections for {result}.");
                var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(wire));
                Check(plan.Write() == wire, "scalar selection wire");
                Check(plan.Body.Steps.Count(s => s.Activity.Name == "Select") == selections,
                    $"expected {selections} selected fields for {result}");
                run = (n, prepared) => prepared ? ScalarRunner.Run(plan, n) : ScalarRunner.RunChecked(plan, n);
            }
            else
            {
                var wire = analysis.Transform?.Write() ?? throw new Exception($"Expected retained calls at {count} selections.");
                var plan = TransformPlan.Read(wire);
                Check(plan.Version == TransformPlan.Schema && plan.Input == "int" && plan.Write().SequenceEqual(wire),
                    "scalar transform wire");
                var runner = new EntryRunner(plan.Package.Link([plan.Name], [])[plan.Name],
                    (_, _) => throw new Exception("Unexpected provider"));
                run = (n, prepared) => prepared ? runner.Run([n]) : runner.RunChecked([n]);
            }
            foreach (var (mode, replay) in new[] { (GiveTextMode.Inline, true), (GiveTextMode.LegacyExpansion, false) })
            {
                var original = DataCompiler.BindGive(tree, mode, replay).Plan();
                Check(count == 15 ? original.Scalar?.Write() == analysis.Scalar!.Write() :
                    original.Transform == null && original.Scalar == null && original.Diagnostics.Any(d => d.Code == "GV3000"),
                    $"original selection at {count} in {mode}");
            }
            foreach (bool prepared in new[] { false, true })
            foreach (int n in new[] { 0, 3, -2 })
            {
                object wanted = expected(n);
                object actual;
                try { actual = run(n, prepared); }
                catch (Exception e) when (ScalarRunner.Classify(e) is { } failure) { actual = failure; }
                Check(actual.Equals(wanted), $"{count} selections, {result} at {n}, expected {wanted}, got {actual}");
                total++;
            }
        }
    }

    public static int Run()
    {
        (PublishedRecord Input, object Expected)[] cases =
        [
            (Input(3, 1, 4, 2), 7),
            (Input(0, 0, 4, 1), ScalarFailure.Contract),
            (Input(1, 0, 0, 0), ScalarFailure.DivisionByZero),
            (Input(3, 1, 0, 0), ScalarFailure.Contract),
            (Input(3, 1, 4, 0, int.MaxValue), ScalarFailure.DivisionByZero),
            (Input(3, 1, 4, 1, int.MaxValue), ScalarFailure.Overflow),
            (Input(3, 1, 4, 2, -1), ScalarFailure.Contract)
        ];
        int total = IntermediateRecords();
        // At 115..127 the body fits alone. Its mandatory input gates
        // push it over 256. At 130 the body itself exceeds the limit.
        foreach (int count in new[] { 0, 115, 119, 122, 125, 127, 130 })
        {
            string chain = string.Concat(Enumerable.Range(0, count).Select(i =>
                $"var w{i}={(i == 0 ? "7" : "w" + (i - 1))}+0;"));
            string value = count == 0 ? "7" : "w" + (count - 1);
            var tree = SyntaxTree.ParseGiveText(new SourceText(
                Types + $"int main(Box x){{{chain}return {value};}}", "Box.gv"));
            var fresh = DataCompiler.AnalyzeGive(tree);
            var legacy = DataCompiler.BindGive(tree, GiveTextMode.Inline, replay: true).Plan();
            Func<PublishedRecord, bool, object> run;
            if (count == 0)
            {
                var wire = fresh.Scalar!.Write();
                Check(legacy.Scalar?.Write() == wire && Convert.ToHexStringLower(SHA256.HashData(
                    Encoding.UTF8.GetBytes(wire))) == "22e59deb26cc32d373b0dcb5c9ec9c1efea2227dc94bf47b281ca4deb361a30b",
                    "small scalar pin");
                var scalar = ScalarPlan.Read(Encoding.UTF8.GetBytes(wire));
                run = (input, prepared) => prepared ? ScalarRunner.Run(scalar, input) : ScalarRunner.RunChecked(scalar, input);
            }
            else
            {
                Check(legacy.Transform == null && legacy.Scalar == null &&
                    legacy.Diagnostics.FirstOrDefault()?.Code == (count == 130 ? "MS5111" : "GV3000"), "legacy " + count);
                run = Retained(fresh);
            }
            foreach (bool prepared in new[] { false, true })
            foreach (var test in cases)
            {
                object actual;
                try { actual = run(test.Input, prepared); }
                catch (Exception e) when (ScalarRunner.Classify(e) is { } failure) { actual = failure; }
                Check(actual.Equals(test.Expected), $"at {count}, expected {test.Expected}, got {actual}");
                total++;
            }
        }

        // Wide scalar projections first exhaust publication, then expansion.
        foreach (int width in new[] { 126, 127, 254, 255, 256 })
        {
            string[] names = [.. Enumerable.Range(0, width).Select(i => "a" + i)];
            var source = "record Wide{" + string.Concat(names.Select(n => "int " + n + ";")) +
                "}Wide main(Wide x){return if(x.a0==0){x}else{x};}";
            var run = Retained(DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(source, "Wide.gv"))));
            foreach (bool prepared in new[] { false, true })
            foreach (int first in new[] { 0, 1 })
            {
                var fields = names.Select((name, i) => (name, i)).ToDictionary(p => p.name, p => (object)(p.i + first));
                var result = (PublishedRecord)run(new("Wide", fields), prepared);
                Check(result.Type == "Wide" && result.Fields.Count == width &&
                    fields.All(p => p.Value.Equals(result.Fields[p.Key])), "wide " + width);
                total++;
            }
        }
        // Incoming validators still run even if main ignores the whole row.
        var full = "record Cell{int n;requires Good;}bool Good(int n){return n>0;}record Full{" +
            string.Concat(Enumerable.Range(0, 256).Select(i => $"Cell c{i};")) + "}int main(Full x){return 7;}";
        var validate = Retained(DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(full, "Full.gv"))));
        foreach (bool prepared in new[] { false, true })
        foreach (int last in new[] { 1, 0 })
        {
            var cells = Enumerable.Range(0, 256).ToDictionary(i => $"c{i}", i => (object)
                new PublishedRecord("Cell", new Dictionary<string, object> { ["n"] = i == 255 ? last : 1 }));
            object value;
            try { value = validate(new("Full", cells), prepared); }
            catch (ContractException) { value = ScalarFailure.Contract; }
            Check(value.Equals(last == 1 ? (object)7 : ScalarFailure.Contract), "256 checked fields");
            total++;
        }
        return total;
    }
}
