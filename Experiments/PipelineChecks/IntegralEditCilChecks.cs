// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Reflection;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.Library;
using Monad.MapExecution;

internal static class IntegralEditCilChecks
{
    private delegate int Kernel(long[] cells, out long value);

    internal static void Run()
    {
        foreach (var (port, low, high) in new (string, long, long)[]
        {
            ("sbyte", sbyte.MinValue, sbyte.MaxValue), ("byte", 0, byte.MaxValue),
            ("short", short.MinValue, short.MaxValue), ("ushort", 0, ushort.MaxValue),
            ("uint", 0, uint.MaxValue), ("long", long.MinValue, long.MaxValue), ("ulong", 0, -1)
        })
        {
            int first = Integral.Signed(port) ? -8 : 241;
            string Prefix(string result) => $$"""
                record Query { int i; int j; {{port}} value; }
                const {{port}}[] Base=Append(Append({{port}}[](),({{port}})({{first}})),({{port}})5);
                {{result}} main(Query q){
                    var a=if(q.i<0){Append(Base,q.value)}else{ReplaceAt(Base,q.i,q.value)};
                """;
            var plan = Compile(Prefix(port) + "return a[q.j];}");
            var run = Deploy(plan);
            bool wide = port is "long" or "ulong";
            long[] values = port switch
            {
                "long" => [low, high, 1L << 32],
                "ulong" => [low, high, 1L << 32, long.MinValue],
                _ => [low, high]
            };
            foreach (long v in values)
            foreach (int i in new[] { -1, 0, 1, 2 })
            foreach (int j in new[] { -1, 0, 1, 2, 3 })
            {
                bool invalid = i == 2 || j < 0 || j >= (i < 0 ? 3 : 2);
                long expected = j == (i < 0 ? 2 : i) ? v : j == 0 ? first : 5;
                Check(plan, run, [i, j, v], invalid ? (3, 0) : (0, expected));
            }
            if (!wide)
            {
                foreach (long invalid in new[] { low - 1, high + 1 })
                    if (run([0, 1, invalid], out long payload) != 5 || payload != 0)
                        throw new Exception($"Invalid {port} input accepted.");
                continue;
            }

            // Hit then miss, and miss then hit. Reuse the read inside a visit,
            // but never carry its ready bit or payload to the next visit.
            var loop = Compile(Prefix("int") + """
                    var hits=0;
                    for(var k=0;k<Count(a);k++){
                        var x=a[k];
                        if((k==0 && x==0) || x==q.value){hits=hits+1;}
                    }
                    return hits;
                }
                """);
            var visit = Deploy(loop);
            foreach (long value in new[] { 1L << 32, long.MinValue, high })
            foreach (int i in new[] { -1, 0, 1 })
                Check(loop, visit, [i, 0, value], (0, 1));
        }
        Capacity("byte", 1);
        Capacity("ushort", 2);
        Capacity("ulong", 8);
        Faults();
    }

    private static readonly Activity Input = new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0);
    private static Activity Data(byte[] bytes) =>
        new(2, Form.Constant, "Bytes", "bytes", [], [], []) { Bytes = new(bytes) };

    private static void Capacity(string port, int width)
    {
        // Leave one cell free. At eight bytes the cap also leaves four
        // unusable tail bytes. Exercise both known and selected lengths.
        int count = (TextConstants.MaxBodyBytes - 44) / width;
        byte[] data = new byte[44 + (count - 1) * width];
        OwnedColumn.Empty(port).CopyTo(data, 0);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(40), count - 1);
        string append = "ColumnAppend." + port;
        var plan = new ScalarPlan(Plan.Create([
            Input, Data(data),
            new(3, Form.Constant, "Const", port, [], [], [], Literal: 7),
            new(4, Form.Apply, append, "bytes", [2, 3], [], []),
            new(5, Form.Select, "Select", "bytes", [1, 4, 2], [], []),
            new(6, Form.Apply, append, "bytes", [5, 3], [], []),
            new(7, Form.Apply, "ColumnCount." + port, "int", [6], [], []),
            new(8, Form.Constant, "Const", "int", [], [], [], Literal: 2),
            new(9, Form.Apply, "Sub", "int", [1, 8], [], []),
            new(10, Form.Apply, append, "bytes", [4, 3], [-9], []),
            new(11, Form.Apply, "ColumnCount." + port, "int", [10], [-9], []),
            new(12, Form.Select, "Select", "int", [9, 7, 11], [], [])
        ], 12));
        var run = Deploy(plan);
        Check(plan, run, [0], (0, count));
        Check(plan, run, [1], (5, 0));
        Check(plan, run, [2], (5, 0));
    }

    private static void Faults()
    {
        // A checked value conversion precedes index validation. An invalid
        // edit remains observable through Count, but not on the skipped path.
        var narrow = Compile("""
            const byte[] Data=Append(byte[](),(byte)4);
            int main(int n){
                return if(n==0){7}else{Count(ReplaceAt(Data,1,(byte)(260/(n-1))))};
            }
            """);
        var run = Deploy(narrow);
        Check(narrow, run, [0], (0, 7));
        Check(narrow, run, [1], (2, 0));
        Check(narrow, run, [2], (1, 0));
        Check(narrow, run, [3], (3, 0));

        var bad = new ScalarPlan(Plan.Create([
            Input, Data(OwnedColumn.Empty("long")),
            new(3, Form.Constant, "Const", "ulong", [], [], [], Literal: 1),
            new(4, Form.Apply, "ColumnAppend.ulong", "bytes", [2, 3], [1], []),
            new(5, Form.Apply, "ColumnCount.ulong", "int", [4], [1], []),
            new(6, Form.Select, "Select", "int", [1, 5, 1], [], [])
        ], 6));
        run = Deploy(bad);
        Check(bad, run, [0], (0, 0));
        Check(bad, run, [1], (5, 0));

        foreach (var port in new[] { "bit", "bool" })
        {
            var flags = new ScalarPlan(Plan.Create([
                Input, Data(OwnedColumn.Empty(port)),
                port == "bool" ? new(3, Form.Apply, "Truth", port, [1], [], []) :
                    new(3, Form.Constant, "Const", port, [], [], [], Literal: 1),
                new(4, Form.Apply, "ColumnAppend." + port, "bytes", [2, 3], [], []),
                new(5, Form.Apply, "ColumnCount." + port, "int", [4], [], [])
            ], 5));
            Check(flags, Deploy(flags), [1], (0, 1));
        }
    }

    private static ScalarPlan Compile(string source)
    {
        var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(source, "IntegralEdits.gv")));
        return result.Scalar ?? throw new Exception(string.Join(", ", result.Diagnostics));
    }

    private static Kernel Deploy(ScalarPlan plan)
    {
        byte[] image = Cil.EmitNumeric(ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write())));
        return Assembly.Load(image).GetType("Give.Generated.Numeric")!.GetMethod("Run")!.CreateDelegate<Kernel>();
    }

    private static void Check(ScalarPlan plan, Kernel run, long[] cells, (int, long) expected)
    {
        object input = plan.InputLayout is { } layout ? new PublishedRecord(layout.Name,
            layout.Fields.ToDictionary(f => f.Name, f => Integral.FromNumber(f.Type,
                f.Type == "ulong" ? (Int128)unchecked((ulong)cells[f.Offset]) : cells[f.Offset]))) : (int)cells[0];
        (int, long) Reference(bool prepared)
        {
            try
            {
                var result = prepared ? ScalarRunner.Run(plan, input) : ScalarRunner.RunChecked(plan, input);
                return (0, unchecked((long)Integral.Number(result)));
            }
            catch (OverflowException) { return (1, 0); }
            catch (DivideByZeroException) { return (2, 0); }
            catch (ArgumentOutOfRangeException) { return (3, 0); }
            catch (InvalidDataException) { return (5, 0); }
        }
        int status = run(cells, out long value);
        var scalar = Reference(false);
        var guided = Reference(true);
        if ((status, value) != expected || scalar != expected || guided != expected)
            throw new Exception($"{plan.Output} [{string.Join(",", cells)}] expected {expected}, " +
                $"checked {scalar}, prepared {guided}, CIL {(status, value)}.");
    }
}
