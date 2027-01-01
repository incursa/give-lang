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

internal static class BinaryEditCilChecks
{
    private delegate int Kernel(long[] cells, out long value);
    private static readonly Activity Input = new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0);
    private static Activity Data(byte[] bytes) =>
        new(2, Form.Constant, "Bytes", "bytes", [], [], []) { Bytes = new(bytes) };

    internal static void Run()
    {
        foreach (string port in new[] { "bool", "bit" })
        {
            string zero = port == "bool" ? "false" : "(bit)0";
            string one = port == "bool" ? "true" : "(bit)1";
            var plan = Compile($$"""
                record Query { int i; int j; {{port}} value; }
                const {{port}}[] Base=Append(Append({{port}}[](),{{zero}}),{{one}});
                {{port}} main(Query q){
                    var next=if(q.i<0){Append(Base,q.value)}else{ReplaceAt(Base,q.i,q.value)};
                    return if(q.j==3){Base[0]}else{next[q.j]};
                }
                """);
            var run = Deploy(plan);
            foreach (int i in new[] { -1, 0, 1, 2 })
            foreach (int j in new[] { -1, 0, 1, 2, 3 })
            foreach (int v in new[] { 0, 1 })
            {
                var input = new PublishedRecord(plan.InputLayout!.Name, new Dictionary<string, object>
                {
                    ["i"] = i, ["j"] = j, ["value"] = port == "bool" ? v == 1 : new Bit(v)
                });
                bool bad = i == 2 || j < 0 || j >= (i < 0 ? 3 : 2);
                int expected = j == (i < 0 ? 2 : i) ? v : j;
                Check(plan, run, input, [i, j, v], j == 3 ? (0, 0) : bad ? (3, 0) : (0, expected));
            }

            // Validate the ABI even if the result does not demand the edit.
            foreach (long invalid in new[] { -1L, 2, 1L << 32, long.MinValue })
            foreach (int j in new[] { 0, 3 })
                if (run([0, j, invalid], out long result) != 5 || result != 0)
                    throw new Exception($"Noncanonical {port} input {invalid} accepted.");

            foreach (string edit in new[] { "ColumnAppend", "ColumnSet" })
                Malformed(port, edit);
            Capacity(port);
            RefuseReuse(port);
        }
    }

    private static void Malformed(string port, string edit)
    {
        // Rows 0 and 1 are both present. The second cell must be checked even
        // if untouched, overwritten, or the requested row is out of bounds.
        byte[] data = [.. OwnedColumn.Empty(port), 1, 2];
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(40), 2);
        var plan = new ScalarPlan(Plan.Create([
            Input, Data(data),
            new(3, Form.Constant, "Const", "int", [], [], [], Literal: 1),
            new(4, Form.Apply, "Sub", "int", [1, 3], [], []),
            new(5, Form.Apply, "Div", "int", [3, 4], [], []),
            new(6, Form.Apply, port == "bool" ? "Truth" : "CastChecked", port, [5], [], []),
            new(7, Form.Apply, "Sub", "int", [4, 3], [], []),
            new(8, Form.Apply, edit + "." + port, "bytes", edit == "ColumnSet" ? [2, 7, 6] : [2, 6], [1], []),
            new(9, Form.Apply, "ColumnCount." + port, "int", [8], [1], []),
            new(10, Form.Select, "Select", "int", [1, 9, 3], [], [])
        ], 10));
        var run = Deploy(plan);
        Check(plan, run, 0, [0], (0, 1)); // dormant
        Check(plan, run, 1, [1], (2, 0)); // value fails first
        for (int i = 2; i <= 4; i++) Check(plan, run, i, [i], (5, 0));
    }

    private static void Capacity(string port)
    {
        byte[] data = new byte[TextConstants.MaxBodyBytes - 1];
        OwnedColumn.Empty(port).CopyTo(data, 0);
        int rows = data.Length - 44;
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(40), rows);
        var plan = new ScalarPlan(Plan.Create([
            Input, Data(data),
            new(3, Form.Apply, port == "bool" ? "Truth" : "CastChecked", port, [1], [], []),
            new(4, Form.Apply, "ColumnAppend." + port, "bytes", [2, 3], [1], []),
            new(5, Form.Select, "Select", "bytes", [1, 4, 2], [], []),
            new(6, Form.Apply, "ColumnAppend." + port, "bytes", [5, 3], [], []),
            new(7, Form.Apply, "ColumnCount." + port, "int", [6], [], [])
        ], 7));
        var run = Deploy(plan);
        Check(plan, run, 0, [0], (0, rows + 1));
        Check(plan, run, 1, [1], (5, 0));
        Check(plan, run, 2, [2], port == "bool" ? (5, 0) : (1, 0));
    }

    private static void RefuseReuse(string port)
    {
        string other = port == "bool" ? "bit" : "bool";
        foreach (string op in new[] { "ByteCount", "ColumnCount." + other })
        {
            var plan = new ScalarPlan(Plan.Create([
                Input, Data(OwnedColumn.Empty(port)),
                new(3, Form.Apply, port == "bool" ? "Truth" : "CastChecked", port, [1], [], []),
                new(4, Form.Apply, "ColumnAppend." + port, "bytes", [2, 3], [], []),
                new(5, Form.Apply, op, "int", [4], [], [])
            ], 5));
            try { Cil.EmitNumeric(plan); throw new Exception($"{op} consumed a {port} edit."); }
            catch (InvalidDataException e) when (e.Message.Contains("GV3010")) { }
        }
    }

    private static ScalarPlan Compile(string source)
    {
        var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(source, "BinaryEdits.gv")));
        return result.Scalar ?? throw new Exception(string.Join(", ", result.Diagnostics));
    }

    private static Kernel Deploy(ScalarPlan plan)
    {
        byte[] image = Cil.EmitNumeric(ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write())));
        if (!image.AsSpan().SequenceEqual(Cil.EmitNumeric(plan))) throw new Exception("Unstable binary edit image.");
        return Assembly.Load(image).GetType("Give.Generated.Numeric")!.GetMethod("Run")!.CreateDelegate<Kernel>();
    }

    private static void Check(ScalarPlan plan, Kernel run, object input, long[] cells, (int, long) expected)
    {
        (int, long) Reference(bool prepared)
        {
            try
            {
                var result = prepared ? ScalarRunner.Run(plan, input) : ScalarRunner.RunChecked(plan, input);
                return (0, result is bool b ? (b ? 1 : 0) : (long)Integral.Number(result));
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
