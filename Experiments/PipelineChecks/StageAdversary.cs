// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using Give.Bcl;
using Monad.Compiler;
using Monad.Computation;
using Monad.Library;
using Monad.MapExecution;
using Monad.Runtime;

/// <summary>Source-free v2 regression checks against both byte-array engines and the stream host.</summary>
internal static class StageAdversary
{
    private static readonly RangePlan Lines = new("Lines.NextBlock", "Lines.NextLine", 1);
    private static readonly RecordSource Source = new(Lines.Reset, Lines.Cut, 1, "Http.Status",
        Records.NextBlock, Records.NextLine, Records.Status);
    private delegate long[] Execute(byte[] input, RecordSource source, CancellationToken token = default);

    private static void Check(bool ok, string claim)
    {
        if (!ok) throw new InvalidOperationException(claim);
    }

    private static T Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T error) { return error; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}");
    }

    private static MapPlan Rule(string op, int rhs)
    {
        Activity arg = new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0);
        return MapPlan.Create(Plan.Create([
            arg, new(2, Form.Constant, "Const", "int", [], [], [], Literal: rhs),
            new(3, Form.Apply, op, "int", [1, 2], [], [])
        ], 3));
    }

    private static IEnumerable<Execute> Engines(PipelinePlan plan, bool includeStream = true)
    {
        yield return (bytes, source, token) => PipelineRunner.Run(plan, bytes, source, new(2, 1 << 20), token);
        var assembly = Assembly.Load(Cil.EmitPipeline(plan));
        var cil = assembly.GetType("Monad.Generated.RecordPipeline")!.GetMethod("Run")!
            .CreateDelegate<Func<byte[], RecordSource, RangeOptions, CancellationToken, long[]>>();
        yield return (bytes, source, token) => cil(bytes, source, new(2, 1 << 20), token);
        if (!includeStream) yield break;
        yield return (bytes, source, token) =>
        {
            using var stream = new MemoryStream(bytes);
            return PipelineRunner.RunLines(plan, stream, source, 2, token);
        };
    }

    private static PipelinePlan Read(string json) => PipelinePlan.Read(Encoding.UTF8.GetBytes(json));

    private static void Bitwise()
    {
        foreach (string op in new[] { "BitAnd", "BitOr", "BitXor", "Shl", "Shr", "Ushr", "RotateLeft", "RotateRight" })
        {
            var wire = JsonNode.Parse(Rule(op, 2).Write())!;
            var steps = wire["item"]!["exports"]![0]!["plan"]!["steps"]!;
            steps[2]!["activity"]!["inputs"] = new JsonArray(1);
            Throws<InvalidDataException>(() => MapPlan.Read(Encoding.UTF8.GetBytes(wire.ToJsonString())));
        }

        // The compact emitter must decline a success gate it cannot represent.
        var gated = Rule("Shl", 32).Item.Steps.Select(s => s.Activity);
        var serial = MapPlan.Create(Plan.Create([.. gated,
            new(4, Form.Apply, "Copy", "int", [1], [], [3])], 4));
        Throws<ArgumentOutOfRangeException>(() => MapRunner.Run(serial, [1], 1));
        Throws<InvalidDataException>(() => Cil.EmitMap(serial));

        var numbers = Source with { Decoder = "Numbers.Int32", Decode = Records.Int32 };
        foreach (string prefix in new[] { "", "Wrapping" })
        {
            PipelinePlan Compile(string expression, string condition)
            {
                string source = $$"""
                    long main(lines rows){
                        var n=Decode(rows,Numbers.Int32);
                        var keep={{prefix}}Filter(n,Keep);
                        return Sum({{prefix}}Map(keep,Transform));
                    }
                    int Keep(int n){return {{condition}};}
                    int Transform(int n){return {{expression}};}
                    """;
                var analysis = DataCompiler.AnalyzeGive(SyntaxTree.ParseText(source));
                Check(analysis.Pipeline != null, string.Join(", ", analysis.Diagnostics));
                var plan = Read(analysis.Pipeline!.Write());
                Check(plan.Stages.All(stage => stage.Checked == (prefix == "")), "Arithmetic policy");
                return plan;
            }

            // Negative odd values distinguish signed from zero-fill shifts.
            var mask = Compile("((n<<31)>>1) | ((n^24)>>>3)", "n&1");
            int[] inputs = [-1, -3, int.MinValue, 0, 1, 2, int.MaxValue];
            static int Mask(int n) => ((n << 31) >> 1) | ((n ^ 24) >>> 3);
            var data = "-1\n-3\n-2147483648\n0\n1\n2\n2147483647"u8.ToArray();
            foreach (var run in Engines(mask))
                Check(run(data, numbers).Single() == inputs.Where(n => (n & 1) != 0).Sum(n => (long)Mask(n)),
                    "Bitwise filter/map mismatch");

            foreach (string op in new[] { "<<", ">>", ">>>" })
            {
                // Keep an operand on the evaluation stack across the range check.
                var plan = Compile($"7 | (-1{op}n)", "1");
                if (prefix == "")
                {
                    // The standalone map accepts a closed body, independent of stream decoding.
                    var body = plan.Stages[^1].Body;
                    var compiled = Assembly.Load(Cil.EmitMap(body)).GetType("Monad.Generated.IntegerMap")!
                        .GetMethod("Run")!.CreateDelegate<Func<int[], CancellationToken, int[]>>();
                    int[] counts = Enumerable.Range(0, 32).ToArray();
                    var expected = counts.Select(n => 7 | (op switch
                    {
                        "<<" => -1 << n, ">>" => -1 >> n, _ => -1 >>> n
                    })).ToArray();
                    Check(compiled(counts, default).SequenceEqual(expected) &&
                        MapRunner.Run(body, counts, 2).SequenceEqual(expected), "Standalone shift map");
                    Throws<ArgumentOutOfRangeException>(() => compiled([32], default));
                    Throws<ArgumentOutOfRangeException>(() => MapRunner.Run(body, [-1], 2));
                }
                foreach (var run in Engines(plan))
                {
                    long expected = op == "<<" ? int.MinValue | 7 : op == ">>" ? -1 : 7;
                    Check(run("0\n31"u8.ToArray(), numbers).Single() == -1L + expected, "Lost shift boundary");
                    foreach (string count in new[] { "-2147483648", "-1", "32", "2147483647" })
                        Check(Throws<ArgumentOutOfRangeException>(() => run(Encoding.ASCII.GetBytes(count), numbers))
                            .ParamName == "count", "Shift count silently masked");
                }
            }

            foreach (string op in new[] { "RotateLeft", "RotateRight" })
            {
                // Relocate individual bits independently of host rotate APIs.
                int Reference(int count)
                {
                    uint result = 0;
                    for (int bit = 0; bit < 32; bit++)
                    {
                        int target = (bit + (op == "RotateLeft" ? count : 32 - count)) % 32;
                        result |= ((0x89abcdefu >> bit) & 1u) << target;
                    }
                    return 11 ^ unchecked((int)result);
                }
                var rotate = Compile($"11 ^ {op}(-1985229329,n)", "1");
                foreach (var run in Engines(rotate))
                {
                    foreach (int count in Enumerable.Range(0, 32))
                        Check(run(Encoding.ASCII.GetBytes(count.ToString()), numbers).Single() == Reference(count),
                            "Rotation bit mismatch");
                    foreach (string count in new[] { "-1", "32" })
                        Check(Throws<ArgumentOutOfRangeException>(() => run(Encoding.ASCII.GetBytes(count), numbers))
                            .ParamName == "count", "Rotation count silently masked");
                }
                foreach (var run in Engines(Compile($"{op}(n,1)", "1")))
                    Check(run("1"u8.ToArray(), numbers).Single() == (op == "RotateLeft" ? 2L : int.MinValue),
                        "Rotation lost the sign bit");
                var guarded = Compile($"if(n){{{op}(1,32)}}else{{7}}", "if(n<32){1}else{0}");
                foreach (var run in Engines(guarded))
                {
                    Check(run("0\n32"u8.ToArray(), numbers) is [7], "Undemanded rotation");
                    Throws<ArgumentOutOfRangeException>(() => run("1"u8.ToArray(), numbers));
                }
            }

            var lazy = Compile("if(n){n>>>32}else{7}", "if(n<32){1}else{0}");
            foreach (var run in Engines(lazy))
            {
                Check(run("0\n32"u8.ToArray(), numbers) is [7], "Shift ran despite filter or branch");
                Throws<ArgumentOutOfRangeException>(() => run("1"u8.ToArray(), numbers));
            }
        }
        Console.WriteLine("PASS Give bitwise and rotation stages, checked and wrapping stream, interpreter and CIL");
    }

    public static void Test()
    {
        Bitwise();
        var steps = Rule("Add", 1).Item.Steps.Select(s => s.Activity).ToList();
        while (steps.Count < Plan.MaxActivities)
            steps.Add(new(steps.Count + 1, Form.Apply, "Add", "int", [steps.Count, 2], [], []));
        var wide = MapPlan.Create(Plan.Create([.. steps], steps.Count));
        var numbers = Source with { Decoder = "Numbers.Int32", Decode = Records.Int32 };
        var pipeline = new PipelinePlan(Lines, numbers.Decoder, [new("map", wide, Checked: true)], null, "sum", 1);
        foreach (var run in Engines(Read(pipeline.Write())))
        {
            Check(run("0"u8.ToArray(), numbers).Single() == steps.Count - 2, "Wide checked map");
            Throws<OverflowException>(() => run("2147483646"u8.ToArray(), numbers));
        }
        var v1 = new PipelinePlan(Lines, Source.Decoder, null, Rule("Sub", 200), "histogram", 3).Write();
        Check(Read(v1).Write() == v1, "Legacy wire changed");
        // Author v2 by retaining only the shared v1 contracts, independent of the v2 writer.
        var doc = JsonNode.Parse(v1)!.AsObject();
        doc["schema"] = "monad.pipeline.v2";
        doc.Remove("filter");
        doc.Remove("map");
        static JsonObject Stage(string kind, MapPlan body) =>
            new() { ["kind"] = kind, ["body"] = JsonNode.Parse(body.Write()) };
        doc["stages"] = new JsonArray(Stage("map", Rule("Sub", 200)), Stage("filter", Rule("Less", 3)),
            Stage("map", Rule("Add", 1)), Stage("filter", Rule("Add", 0)));
        PipelinePlan WithTake(int? limit)
        {
            doc["take"] = limit;
            var plan = Read(doc.ToJsonString());
            Check(plan.Take == limit && JsonNode.DeepEquals(doc, JsonNode.Parse(plan.Write())), "V2 round trip");
            return plan;
        }

        // The first and second accepted outputs straddle 1 MiB. Reject 500 before
        // adding one, reject 199 afterwards, and never decode the invalid tail.
        const int block = 32769;
        var input = new byte[32 * block + 32768];
        for (int i = 0; i < 32; i++)
        {
            var line = input.AsSpan(i * block, block);
            line.Fill((byte)' ');
            (i == 0 ? "200"u8 : "500"u8).CopyTo(line);
            line[^1] = (byte)'\n';
        }
        "199\n201\nx\n"u8.CopyTo(input.AsSpan(32 * block));
        const int end = 32 * block + 8;
        var two = WithTake(2);
        foreach (var run in Engines(two))
        {
            int calls = 0;
            var counted = Source with { Decode = s => { Interlocked.Increment(ref calls); return Records.Status(s); } };
            Check(run(input, counted) is [0, 1, 1] && calls == 34, "Take must count accepted outputs globally");
            Throws<InvalidDataException>(() => run("198\n"u8.ToArray(), Source));
            using var stop = new CancellationTokenSource();
            int seen = 0;
            var cancel = Source with { Decode = s => { if (++seen == 2) stop.Cancel(); return Records.Status(s); } };
            var error = Throws<OperationCanceledException>(() => run("200\n201"u8.ToArray(), cancel, stop.Token));
            Check(error.CancellationToken == stop.Token && seen == 2, "Lost cancellation on final decode");
        }
        using var stream = new MemoryStream(input);
        PipelineRunner.RunLines(two, stream, Source, 4);
        Check(stream.Position >= end && stream.Position <= end + 16384, "Excessive read-ahead");
        const long origin = long.MaxValue - (1L << 32);
        foreach (int? limit in new int?[] { null, int.MaxValue })
        foreach (var run in Engines(WithTake(limit)))
        {
            var fail = Throws<InvalidDataException>(() => run(input, Source with { ByteOrigin = origin }));
            Check(fail.Message.Contains($"byte {origin + end}:"), "Decoder fault lost its global byte offset");
            Check(run("199\n200\n201"u8.ToArray(), Source) is [0, 1, 1], "Unterminated last record");
        }

        var zero = WithTake(0);
        var unused = Source with { Decode = _ => throw new Exception("Unexpected decode"),
            NextRegion = (_, _) => throw new Exception("Unexpected reset"),
            NextRecord = (_, _) => throw new Exception("Unexpected cut") };
        foreach (var run in Engines(zero))
        {
            Check(run(input, unused) is [0, 0, 0], "Zero demand");
            Throws<InvalidDataException>(() => run(input, unused with { Decoder = "Bad.Name" }));
            Throws<OperationCanceledException>(() => run(input, unused, new(true)));
        }
        stream.Position = 0;
        PipelineRunner.RunLines(zero, stream, unused, 2);
        foreach (long invalid in new[] { -1L, origin + 1 })
            Throws<InvalidDataException>(() => PipelineRunner.RunLines(zero, stream, unused with { ByteOrigin = invalid }, 1));
        Check(stream.Position == 0, "Take zero consumed stream bytes");
        foreach (var run in Engines(zero, includeStream: false))
        {
            var last = unused with { ByteOrigin = long.MaxValue - input.Length };
            Check(run(input, last) is [0, 0, 0], "Valid array origin rejected");
            Throws<InvalidDataException>(() => run(input, last with { ByteOrigin = last.ByteOrigin + 1 }));
        }

        // Preflight every stage, even when not a single record is demanded.
        Throws<InvalidDataException>(() => Read(doc.ToJsonString().Insert(1, "\"take\":0,")));
        foreach (Action<JsonObject> forge in new Action<JsonObject>[]
        {
            x => x.Remove("take"), x => x["take"] = -1, x => x["take"] = 2147483648L,
            x => x["take"] = "0", x => x["filter"] = null, x => x["schema"] = "monad.pipeline.v1",
            x => x["stages"] = new JsonArray(), x => x["stages"]![0] = null,
            x => x["stages"]![3]!["kind"] = "Filter", x => x["stages"]![3]!["extra"] = 0,
            x => x["stages"]![3]!["body"] = JsonNode.Parse(MapPlan.Unary("host.Read", "int", "int", Effect.Read).Write()),
            x => x["stages"] = new JsonArray(Stage("filter", Rule("Add", 0)))
        })
        {
            var altered = doc.DeepClone().AsObject();
            forge(altered);
            Throws<InvalidDataException>(() => Read(altered.ToJsonString()));
        }
        CheckSkippedFault();

        var repeated = new JsonArray();
        for (int i = 0; i < 32; i++) repeated.Add(Stage("map", Rule("Add", -3)));
        doc["stages"] = repeated;
        doc["bins"] = 5;
        foreach (var run in Engines(WithTake(1)))
            Check(run("100\nbad"u8.ToArray(), Source) is [0, 0, 0, 0, 1], "Repeated stages collapsed");
        repeated.Add(repeated[0]!.DeepClone());
        Throws<InvalidDataException>(() => Read(doc.ToJsonString()));
        Check(Read(v1.PadRight(3 << 20)).Write() == v1, "3 MiB inclusive wire limit");
        Throws<InvalidDataException>(() => Read(v1.PadRight((3 << 20) + 1)));
        Console.WriteLine("PASS v2 stage order, global take, bounded reads, preflight and cancellation");
    }

    // The interpreter also permits partial arithmetic. Divide by x*(x+1) after
    // filtering out -1. The zero after the first accepted item must stay dormant.
    private static void CheckSkippedFault()
    {
        var divide = MapPlan.Create(Plan.Create([
            new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
            new(2, Form.Constant, "Const", "int", [], [], [], Literal: 1),
            new(3, Form.Apply, "Add", "int", [1, 2], [], []),
            new(4, Form.Apply, "Mul", "int", [1, 3], [], []),
            new(5, Form.Constant, "Const", "int", [], [], [], Literal: 4),
            new(6, Form.Apply, "Div", "int", [5, 4], [], [])
        ], 6));
        PipelinePlan Build(int limit) => new(Lines, Source.Decoder,
            [new("map", Rule("Sub", 200)), new("filter", Rule("Add", 1)), new("map", divide)],
            limit, "sum", 1);
        byte[] bytes = "199\n201\n200"u8.ToArray();
        Check(PipelineRunner.Run(Build(1), bytes, Source, new(1)) is [2], "Dormant division ran");
        using var stream = new MemoryStream(bytes);
        Check(PipelineRunner.RunLines(Build(1), stream, Source, 2) is [2], "Dormant stream division ran");
        stream.Position = 0;
        Throws<InvalidDataException>(() => PipelineRunner.RunLines(Build(2), stream, Source, 2));
    }
}
