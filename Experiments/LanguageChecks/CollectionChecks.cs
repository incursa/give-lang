// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;

internal static class CollectionChecks
{
    private const string Helpers = """
        int Twice(int n){return n*2;}
        int Keep(int n){if(n<3){return 0;}else{return 1;}}
        int Width(int n){if(n){return Twice(n);}else{return 1/0;}}
        """;

    public static void Test()
    {
        SizeMatrix();
        DeepOperands();
        Substitution();
        Records();
        Segments();
        Rejections();
        Console.WriteLine("PASS Give collections, equivalent plans, checked defaults and invalid operands");
    }

    private static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException($"Collection checks: {reason}");
    }

    private static GiveAnalysis Analyze(string profile, string source, bool modern = true)
    {
        var tree = SyntaxTree.ParseText(source, "Collections.gv");
        Require(tree.Diagnostics.IsEmpty, $"fixture failed to parse: {source}");
        var project = new GiveProject(profile, tree) { CheckedCollections = modern };
        var analysis = project.Analyze();
        Require(tree.ToFullString() == source, "analysis modified the source");
        return analysis;
    }

    private static PipelinePlan Record(string source, bool modern = true)
    {
        var result = Analyze("records", source + Helpers, modern);
        Require(result.Diagnostics.IsEmpty && result.Segments == null && result.Pipeline != null,
            $"rejected records: {string.Join(", ", result.Diagnostics)}");
        return result.Pipeline!;
    }

    private static SegmentPlan Segment(string source)
    {
        var result = Analyze("segments", source + Helpers);
        Require(result.Diagnostics.IsEmpty && result.Pipeline == null && result.Segments != null,
            $"rejected segments: {string.Join(", ", result.Diagnostics)}");
        return result.Segments!;
    }

    // A size requirement constrains the value, regardless of its spelling.
    private static void SizeMatrix()
    {
        int accepted = 0, rejected = 0;
        foreach (string profile in new[] { "records", "segments" })
        foreach (int value in new[] { -1, 0, 1, 65535, 65536, 65537, 1048576, 1048577, int.MaxValue, int.MinValue })
        {
            var n = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            foreach (string expression in new[] { n, $"({n})", $"Id({n})", $"Id(Id({n}))", $"Id({n})+0", $"{n}+0", $"0+({n})" })
            foreach (bool local in new[] { false, true })
            foreach (bool wrap in new[] { false, true })
            {
                string binding = local ? $"var width={expression};" : "";
                string size = local ? "width" : expression;
                string op = wrap ? "WrappingMap" : "Map";
                string source = profile == "records"
                    ? $"counts main(lines s){{{binding}return Histogram({op}(Decode(s,Numbers.Int32),Twice),{size});}}"
                    : $"indexed main(bytes b){{{binding}return Indexed({op}(Lengths(Segments(b,{size})),Twice));}}";
                var analysis = Analyze(profile, source + "int Id(int n){return n;}" + Helpers);
                bool valid = value >= 1 && value <= (profile == "records" ? 65536 : 1048576);
                Require(valid == analysis.Diagnostics.IsEmpty, source);
                if (!valid) { rejected++; continue; }
                Require((analysis.Pipeline?.Bins ?? analysis.Segments?.Width) == value &&
                    (analysis.Pipeline?.Stages[0].Checked ?? analysis.Segments?.Stages[0].Checked) == !wrap, source);
                accepted++;
            }
        }
        foreach (int count in new[] { 62, 63, 64, 65 })
        {
            string declarations = string.Concat(Enumerable.Range(1, count).Select(n => $"var n{n}={n};"));
            var source = $"long main(lines s){{{declarations}return Sum(Take(Decode(s,Numbers.Int32),n1));}}";
            Require(Analyze("records", source) is { Diagnostics.IsEmpty: true, Pipeline.Take: 1 },
                "closed bindings changed the Take operand");
        }
        Console.WriteLine($"PASS size substitutions, {accepted} accepted, {rejected} rejected, four binding counts");
    }

    private static void Substitution()
    {
        const string source = "long main(lines s){var rows=Decode(s,Numbers.Int32);";
        const string first = "int First(int a,int b){return a;}";
        var expected = Record(source + "return Sum(Take(rows,2));}").Write();
        foreach (string form in new[]
        {
            "return Sum(Take(rows,First(2,1/0)));",
            "var unused=1/0; return Sum(Take(rows,First(2,unused)));",
            "var list=rows;var value=Sum(Take(list,2));return value;",
            "var value=Sum(Take(rows,2));var alias=value;return alias;"
        })
            Require(Record(source + form + "}" + first).Write() == expected, "substitution changed demand");
        foreach (string name in new[] { "main", "Length", "Twice" })
        {
            Reject("records", source + $"var {name}=1;return Sum(rows);}}" + Helpers);
            Reject("records", $"long main(lines {name}){{return Sum(Decode({name},Numbers.Int32));}}" + Helpers);
        }
        Reject("records", source + "var unused=Unknown(1); return Sum(rows);}");
    }

    private static void Records()
    {
        const string named = """
            counts main(lines input){
                var width=Width(2);
                var rows=Decode(input,Numbers.Int32);
                var kept=Filter(rows,Keep);
                var items=Map(kept,Twice);
                return Histogram(Take(items,width+1),width);
            }
            """;
        var expected = Record(named);
        string baseline = expected.Write();
        Require(expected is { Bins: 4, Take: 5, Reduction: "histogram", Decode.Name: "Numbers.Int32",
            Stages: [{ Kind: "filter", Checked: true }, { Kind: "map", Checked: true }] }, "record order or defaults");
        foreach (string width in new[] { "4", "(1+1)*2", "Width(2)", "Twice(Twice(1))" })
        {
            string inline = "counts main(lines input){return Histogram(Take(Map(Filter(" +
                $"Decode(input,Numbers.Int32),Keep),Twice),5),{width});}}";
            Require(Record(inline).Write() == baseline, $"width substitution {width}");
        }

        const string common = "long main(lines s){var d=Decode(s,Http.Status);var x=Map(d,Twice);return Sum(x);}";
        var legacy = Record(common, modern: false);
        Require(legacy.Stages is [{ Checked: false }] && Record(common).Stages is [{ Checked: true }] &&
            Record(common.Replace("Map(", "WrappingMap(")).Stages is [{ Checked: false }], "v1/v2 arithmetic");
    }

    private static void Segments()
    {
        const string named = """
            indexed main(bytes input){
                var width=Width(4);
                var frames=Packets(input,width);
                var pieces=Slice(frames,1,Width(2)-1);
                var counts=CountWhere(pieces,Keep);
                var mapped=WrappingMap(counts,Twice);
                return Indexed(Widen(Take(mapped,2)));
            }
            """;
        var plan = Segment(named);
        Require(plan is { Framing: SegmentPlan.PacketContract, Width: 8, Slice: { Offset: 1, Length: 3 },
            Reduction: "countWhere", Predicate: not null, CheckedPredicate: true, Take: 2,
            Stages: [{ Kind: "map", Checked: false }] }, "segment shape or arithmetic");
        const string inline = "indexed main(bytes b){return Indexed(Widen(Take(WrappingMap(" +
            "CountWhere(Slice(Packets(b,8),1,3),Keep),Twice),2)));}";
        Require(Segment(inline).Write() == plan.Write(), "nested and named segment plans differ");
        Require(Segment(inline.Replace("CountWhere(", "WrappingCountWhere(").Replace("WrappingMap(", "Map("))
            is { CheckedPredicate: false, Stages: [{ Checked: true }] }, "arithmetic leaked between stages");
    }

    private static void DeepOperands()
    {
        const string decode = "Decode(s,Numbers.Int32)";
        string aliases = "var v0=8;" + string.Concat(Enumerable.Range(1, 128).Select(i => $"var v{i}=v{i-1};"));
        Require(Record("counts main(lines s){" + aliases + "return Histogram(" + decode + ",v128);}")
            .Bins == 8, "lost a closed width");
        Require(Segment("indexed main(bytes b){" + aliases + "return Indexed(Lengths(Segments(b,v128)));}")
            .Width == 8, "lost a segment width");
        Reject("records", "counts main(lines s){" + aliases + "return Histogram(" + decode + ",v129);}");

        // Normalize the complete source before the target checks its stage count.
        const int depth = 4096;
        string maps = string.Concat(Enumerable.Repeat("Map(", depth)) + decode +
            string.Concat(Enumerable.Repeat(",Twice)", depth));
        var over = Analyze("records", "long main(lines s){return Sum(" + maps + ");}" + Helpers);
        Require(over.Pipeline == null && over.Diagnostics is [{ Code: "GV1001" } error] &&
            error.Message.Contains("maps and filters", StringComparison.Ordinal), "missing plan diagnostic");
    }

    private static void Rejections()
    {
        const string rows = "Decode(s,Numbers.Int32)";
        // Twice(int.MaxValue)+3 wraps to a valid size of 1. Rejecting it
        // distinguishes checked evaluation from a range check after wrapping.
        foreach (string body in new[]
        {
            "Decode(s.field,Numbers.Int32)", "Decode(s,Numbers.Bad)", $"Map({rows},Twice.field)",
            $"Map({rows},Twice(1))", $"Map({rows},Twice,Keep)", $"Take({rows},s)", $"Take({rows},Width(0))",
            $"Take({rows},Twice(2147483647)+3)", $"Take({rows},Unknown(1))", $"Take({rows},Width(1,2))"
        })
            Reject("records", $"long main(lines s){{return Sum({body});}}" + Helpers);

        Reject("records", $"counts main(lines s){{return Sum({rows});}}");
        Reject("records", $"counts main(lines s){{return Histogram(Widen({rows}),4);}}");
        Reject("records", $"long main(lines s){{return Sum({rows});}}int Hidden(int n){{return Missing(n);}}");
        Reject("records", $"long main(lines s){{var x={rows};return Sum(x.field);}}");
        Reject("records", $"long main(lines s){{return Sum(Map({rows},F));}}text F(int n){{return FormatInt(n);}}");
        Reject("records", $"long main(lines s){{return Sum(Take({rows},N()));}}serial int N(){{var bad=1/0;return 2;}}");
        Reject("segments", "indexed main(bytes b){return Indexed(Lengths(Slice(Packets(b,8),7,2)));}");
        Reject("segments", "indexed main(bytes b){return Indexed(Lengths(Segments(b,8)),1);}");
        Reject("segments", "indexed main(bytes b){return Indexed(Lengths(Segments(b,0)));}");
        Reject("segments", "indexed main(bytes b){return Indexed(Segments(b,1));}");
        Reject("segments", "indexed main(bytes b){return Indexed(CountWhere(Segments(b,1),Keep.field));}" + Helpers);
    }

    private static void Reject(string profile, string source)
    {
        var result = Analyze(profile, source);
        Require(result is { Pipeline: null, Segments: null } && !result.Diagnostics.IsEmpty &&
            result.Diagnostics.All(d => d.Span.End <= source.Length), $"invalid plan or diagnostic: {source}");
    }
}
