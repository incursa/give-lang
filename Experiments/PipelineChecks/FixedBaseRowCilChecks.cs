// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.Library;
using Monad.MapExecution;

internal static class FixedBaseRowCilChecks
{
    private delegate int Kernel(long[] cells, out long result);

    internal static void Run()
    {
        static ScalarPlan Direct(string body) => Compile("""
            namespace Study;
            private const int[] Base=Append(Append(int[](),3),5);
            public int main(int n){
            """ + body + "}");

        Cases(Direct("return ReplaceAt(Base,1,12/n)[0];"), 0, (0, 2, 0), (-1, 0, 3));
        Cases(Direct("return Append(ReplaceAt(Base,1,12/n),7)[0];"), 0, (0, 2, 0), (1, 0, 3));
        Cases(Direct("return ReplaceAt(Base,1,Require(n!=0,5))[0];"), 0, (0, 4, 0), (2, 0, 3));
        Cases(Direct("return ReplaceAt(Base,2,12/n)[0];"), 0, (0, 2, 0), (1, 3, 0));
        Cases(Direct("var a=ReplaceAt(Base,1,12/n);return if(n==0){7}else{a[0]};"), 0,
            (0, 0, 7), (1, 0, 3));

        // These fixed reads must retain the ordinary table lookup.
        Cases(Direct("return Base[0]+n;"), 4, (1, 0, 4));
        Cases(Direct("return ReplaceAt(Base,n,7)[1];"), 4, (0, 0, 5), (1, 0, 7), (2, 3, 0));
        Cases(Direct("var a=if(n<0){Base}else{ReplaceAt(Base,1,n)};return a[0];"), 4,
            (-1, 0, 3), (1, 0, 3));
        Cases(Direct("var a=ReplaceAt(Base,1,n);var x=0;for(var i=0;i<n;i++){x=x+a[0];}return x;"),
            4, (0, 0, 0), (2, 0, 6));
        Series();
        Cells();
        Guarded();
    }

    private static void Series()
    {
        string library = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Series.gv"));
        foreach (string edit in new[] { "Change<int>(Base,1,12/n)", "Push<int>(Base,12/n)" })
        {
            string client = $$"""
                namespace Study;
                import Collections;
                private const Series<int> Base=Push<int>(Push<int>(Start<int>(),3),5);
                public int main(int n){return Read<int>({{edit}},0,-1);}
                """;
            // Single-file scalar deployment and a separate imported entry
            // use the same helper bodies. Check both against the known result.
            string local = library.Replace("namespace Collections;", "").Replace("public ", "private ");
            var plan = Compile(client.Replace("import Collections;", local));
            var model = new GivePackage([new(library, "Series.gv"), new(client, "Client.gv")]).Model;
            var runner = new EntryRunner(model.Link(["Study.main"], [])["Study.main"], (_, _) => throw new Exception("Unexpected Series provider."));
            Cases(plan, 0, (0, 2, 0), (-1, 0, 3), (int.MaxValue, 0, 3));
            foreach (int n in new[] { 0, -1, int.MaxValue })
            foreach (bool strict in new[] { true, false })
            {
                var actual = Observe(() => strict ? runner.RunChecked([n]) : runner.Run([n]));
                if (actual != (n == 0 ? (2, 0) : (0, 3))) throw new Exception($"Imported {edit} at {n}: {actual}");
            }
        }
    }

    private static readonly Activity Input = new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0);
    private static Activity Data(byte[] data) =>
        new(2, Form.Constant, "Bytes", "bytes", [], [], []) { Bytes = new(data) };

    private static void Cells()
    {
        // Read a nonzero row to exercise byte offsets as well as sign extension.
        foreach (var (port, value) in new (string, object)[]
        {
            ("sbyte", sbyte.MinValue), ("byte", byte.MaxValue), ("short", short.MinValue),
            ("ushort", ushort.MaxValue), ("int", -123456789), ("uint", uint.MaxValue),
            ("long", long.MinValue + 7), ("ulong", 0xfedcba9876543210UL),
            ("char", new Rune(0x10ffff)), ("bit", new Bit(1)), ("bool", true)
        })
        {
            object zero = port == "bool" ? false : Integral.FromNumber(port, 0);
            var data = OwnedColumn.Append(port, OwnedColumn.Append(port, OwnedColumn.Empty(port), zero), value);
            var plan = new ScalarPlan(Plan.Create([
                Input with { Type = port }, Data(data),
                new(3, Form.Constant, "Const", "int", [], [], [], Literal: 0),
                new(4, Form.Apply, "ColumnSet." + port, "bytes", [2, 3, 1], [], []),
                new(5, Form.Constant, "Const", "int", [], [], [], Literal: 1),
                new(6, Form.Apply, "ColumnGet." + port, port, [4, 5], [], [])
            ], 6));
            Check(plan, Deploy(plan, 0), zero, 0, (0, Bits(value)));
        }
    }

    private static void Guarded()
    {
        byte[] data = OwnedColumn.Append("int", OwnedColumn.Empty("int"), 7);
        foreach (int row in new[] { int.MinValue, 0, int.MaxValue })
        foreach (bool corrupt in new[] { true, false })
        {
            // The demanded index literal has its own completion dependency.
            // Invalid storage fails before that dependency, and both stay
            // dormant when the read is skipped.
            var plan = new ScalarPlan(Plan.Create([
                Input, Data(corrupt ? data[..^1] : data),
                new(3, Form.Constant, "Const", "int", [], [], [], Literal: 1),
                new(4, Form.Apply, "ColumnAppend.int", "bytes", [2, 1], [1], []),
                new(5, Form.Apply, "Sub", "int", [1, 3], [1], []),
                new(6, Form.Apply, "Div", "int", [3, 5], [1], []),
                new(7, Form.Constant, "Const", "int", [], [1], [6], Literal: row),
                new(8, Form.Apply, "ColumnGet.int", "int", [4, 7], [1], []),
                new(9, Form.Select, "Select", "int", [1, 8, 3], [], [])
            ], 9));
            Cases(plan, row == 0 ? 0 : null, (0, 0, 1), (1, corrupt ? 5 : 2, 0),
                (2, corrupt ? 5 : row == 0 ? 0 : 3, !corrupt && row == 0 ? 7 : 0));
        }
    }

    private static ScalarPlan Compile(string source)
    {
        var bound = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(source, "Rows.gv")));
        return bound.Scalar ?? throw new Exception(string.Join(", ", bound.Diagnostics));
    }

    private static Kernel Deploy(ScalarPlan plan, int? reads)
    {
        var image = Cil.EmitNumeric(ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write())));
        var type = Assembly.Load(image).GetType("Give.Generated.Numeric")!;
        var method = type.GetMethod("Run")!;
        var ops = FixedEditCilChecks.Decode(method.GetMethodBody()!.GetILAsByteArray()!);
        if (reads != null && ops.Count(op => op == OpCodes.Ldind_U1) != reads ||
            reads == 0 && type.GetFields(BindingFlags.Static | BindingFlags.NonPublic).Length != 0)
            throw new Exception($"Unexpected base reads for {plan.Output}, expected {reads}.");
        return method.CreateDelegate<Kernel>();
    }

    private static long Bits(object value) => value is bool b ? (b ? 1 : 0) : unchecked((long)Integral.Number(value));
    private static (int, long) Observe(Func<object> run)
    {
        try { return (0, Bits(run())); }
        catch (DivideByZeroException) { return (2, 0); }
        catch (ArgumentOutOfRangeException) { return (3, 0); }
        catch (ContractException) { return (4, 0); }
        catch (InvalidDataException) { return (5, 0); }
    }

    private static void Cases(ScalarPlan plan, int? reads, params (int Input, int Status, int Value)[] cases)
    {
        var run = Deploy(plan, reads);
        foreach (var (n, status, value) in cases) Check(plan, run, n, n, (status, value));
    }

    private static void Check(ScalarPlan plan, Kernel run, object input, long cell, (int, long) expected)
    {
        int status = run([cell], out long value);
        var strict = Observe(() => ScalarRunner.RunChecked(plan, input));
        var prepared = Observe(() => ScalarRunner.Run(plan, input));
        if ((status, value) != expected || strict != expected || prepared != expected)
            throw new Exception($"{plan.Output} at {cell} expected {expected}, checked {strict}, " +
                $"prepared {prepared}, CIL {(status, value)}.");
    }
}
