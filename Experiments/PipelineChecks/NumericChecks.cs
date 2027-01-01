// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.Library;
using Monad.MapExecution;

internal static partial class NumericChecks
{
    private delegate int Kernel(long[] input, out long result);

    internal static void Run()
    {
        var random = new Random(1861);
        long[] edges = [long.MinValue, long.MinValue + 1, int.MinValue - 1L, int.MinValue, -2, -1, 0, 1, 2,
            31, 32, 63, 64, int.MaxValue, int.MaxValue + 1L, long.MaxValue - 1, long.MaxValue];
        PayloadWriterChecks.Run();
        WriterCilChecks.Run();
        RecordCilChecks.Run();
        LoweringChecks(edges);
        NumericLoops();
        WrappingWords();
        CilTableChecks();
        ColumnCilChecks.Run();
        ColumnUpdateCilChecks.Run();
        FixedEditCilChecks.Run();
        FixedBaseRowCilChecks.Run();
        ExclusiveDemandChecks.Run();
        SmallQuotientCilChecks.Run();
        MembershipCilChecks.Run();
        EntryGateChecks.Run();
        ShiftLiteralCilChecks.Run();
        IntegralEditCilChecks.Run();
        BinaryEditCilChecks.Run();
        ArrayLengthCilChecks.Run();
        ColumnCaptureChecks.Run();
        FrozenCilChecks.Run();
        GeneratedGraphs(edges);
        foreach (string width in new[] { "int", "long" })
        {
            var numbers = edges.Where(n => width == "long" || n is >= int.MinValue and <= int.MaxValue).ToArray();
            foreach (string op in new[] { "+", "-", "*", "/", "%", "&", "|", "^", "==", "!=", "<", ">", "<=", ">=",
                "<<", ">>", ">>>", "RotateLeft", "RotateRight" })
            {
                bool shift = op is "<<" or ">>" or ">>>" or "RotateLeft" or "RotateRight";
                bool comparison = op is "==" or "!=" or "<" or ">" or "<=" or ">=";
                string rhs = shift ? "int" : width;
                string expr = op.StartsWith("Rotate", StringComparison.Ordinal) ? $"{op}(p.x,p.y)" : $"p.x {op} p.y";
                var plan = Compile($"record Args{{{width} x; {rhs} y;}} {(comparison ? "bool" : width)} main(Args p){{return {expr};}}");
                var cases = (from x in numbers from y in numbers
                    where !shift || y is >= int.MinValue and <= int.MaxValue select new long[] { x, y }).ToList();
                for (int i = 0; i < 40; i++)
                {
                    long RandomValue() => width == "long" ? random.NextInt64(long.MinValue, long.MaxValue)
                        : random.NextInt64(int.MinValue, int.MaxValue);
                    cases.Add([RandomValue(), shift ? random.Next(64) : RandomValue()]);
                }
                Verify(plan, cases);
            }
        }
        foreach (string source in new[] {
            "int main(long n){return Narrow(n);}",
            "long main(long n){return if (n==0){5}else{12345678901/n};}",
            "bool main(long n){return n==0 || (n>1 && 3/n==0);}",
            "long main(long n){return Require(n!=0,1/n);}",
            "serial long main(long n){var k=if(n>1){1/(n-2)}else{0};return n;}",
            "long main(long n){var x=n+1;var a=if(n==0){x}else{0};return a+x;}",
            "long main(long n){var unused=1/0;return if(n!=0){n}else{-2147483649};}",
            "long main(long n){return if(n<0){n*0}else{n*2};}",
            "bool main(long n){return n>=1 && n<=2147483649;}",
            "bool main(long n){return n<=2147483649 && n>=1;}",
            "bool main(long n){return n<=1 && n>=2147483649;}",
            "bool main(long n){return n>=0 && n<=9223372036854775807;}",
            "bool main(long n){return n>=0 && n<=1/(n+1);}",
            "bool main(long n){var x=10/n;return x>=0 && x<=20;}",
            "bool main(long n){return n>=0 && n+1<=10;}",
            "bool main(long n){return n>=0 && (if(n>0){Require(n!=1,5)}else{0})<=5;}",
            "int main(long n){return if(n>=0 && n<=31){Narrow(n)}else{0};}",
            "int main(long n){return if(n<0 || n>31){0}else{Narrow(n)};}",
            "long main(long n){return if(n>=0 || n<=31){n+1}else{0};}",
            "long main(long n){return if(n<0 && n>31){0}else{n+1};}",
            "long main(long n){return if(n>=0 && n<=32){(10/n)*2}else{n};}",
            "long main(long n){return if(n>=0 && n<=32){Require(n!=1,n*2)}else{n+5};}",
            "long main(long n){var x=10/n;return Require(x*0==0,1);}",
            "long main(long n){var x=n+1; return Require(n>=-1 && n<32, x*5);}",
            "long main(long n){var x=n+1; return Require(x!=2 && n<32, x);}",
            "serial long main(long n){var x=n+1; return Require(n<32,x);}",
            "serial long main(long n){var x=10/n; return 4;}",
            "long main(long n){var x=n+1; return if(n<32){Require(n>=0,x)}else{x};}",
            "long main(long n){var x=1/n; return Require(n!=0 && x>=0 && x<32, x);}",
            "long main(long n){var x=10/n; return Require(n!=0 && n>=-4 && n<=4, x+x);}",
            "long main(long n){var x=n*n; return Require(n>=-32 && n<=31 || n==2147483649, x);}",
            "long main(long n){return Require(0<=n && (Widen(1)<<32)>n,n*7);}",
            "long main(long n){return Require(2147483647>=n && n>Widen(-2147483647)-2, n*n);}",
            "long main(long n){return Require(n>=1 && n<=(Widen(1)<<64), n);}",
            "long main(long n){return Require(n!=0 && (n==1 || n+1<2), -1/n);}",
            "long main(long n){return Require(n>-9223372036854775807 && n<=42,n / -1);}",
            "long main(long n){return Require(n>9223372036854775807 && n<=2,n+1);}",
            "long main(long n){return Require(n<=0 && n<(Widen(-1)<<63),n-1);}",
            "long main(long n){return Require(n>=0 && n<64, n>>>Narrow(n));}",
            "long main(long n){return if(n<0){(Widen(1)<<62)*2}else{n};}",
            "long main(long n){return if(n==0){Widen(1)<<64}else{(Widen(1)<<32)-1};}",
            "long main(long n){var x=1/n; var y=if(n>0){x}else{0}; return y+x;}",
            "long main(long n){var x=1/n; var y=if(n>0){x}else{0}; return y+Require(n!=0,x);}"
        }) Verify(Compile(source), edges.Select(n => new[] { n }));
        Verify(Compile("int main(int n){return n+5;}"), [[100],[int.MaxValue]]);
        Verify(Compile("bool main(int n){return n>=1 && n<=2147483647;}"),
            edges.Where(n => n is >= int.MinValue and <= int.MaxValue).Select(n => new[] { n }));
        var distinct = Compile("record Args{long a;long b;} bool main(Args p){return p.a>=0 && p.b<=10;}");
        Verify(distinct, from x in edges from y in edges select new[] { x, y });
        Verify(Compile("bool main(bool b){return !b;}"), [[0], [1]]);
        Verify(Compile("long main(){return 9223372036854775807;}"), [[]]);

        var path = "examples/periods/";
        var module = GiveModule.Create("Incursa.Time", [new(File.ReadAllText(path+"Instants.gv")),
            new(File.ReadAllText(path+"Periods.gv"))]);
        var period = Compile(File.ReadAllText(path + "Intersection.gv"), module);
        List<long[]> periods = [[2, 12, 5, 14], [0, 1, 1, 2],
            [0, 3155378975999999999, 0, 3155378975999999999], [-1, 0, 0, 0], [9, 8, 0, 2], [0, 1, 0, long.MaxValue]];
        for (int i = 0; i < 512; i++) periods.Add([random.Next(32), random.Next(32), random.Next(32), random.Next(32)]);
        if (!period.Proof.Checks.Any(c => c is { Operation: "Sub", Proven: true }))
            throw new Exception("Period subtraction lost its interval proof.");
        Verify(period, periods);

        // Deployment checks the artifact it receives. The historical layout
        // still contains the text operation, even though a new build can omit it.
        const string unused = "int main(int n){var unused=FormatInt(n);return n;}";
        var historical = DataCompiler.BindGive(SyntaxTree.ParseText(unused), GiveTextMode.Inline, replay: true)
            .Plan().Scalar ?? throw new Exception("Missing original scalar.");
        if (!historical.Body.Steps.Any(s => s.Activity.Name == "FormatInt") ||
            Compile(unused).Write() != Compile("int main(int n){return n;}").Write())
            throw new Exception("Unexpected dormant conversion layout.");
        foreach (var plan in new[] { Compile("int main(text s){return Length(s);}"),
            Compile("int main(int n){return Recover(n,0);}"),
            historical,
            Compile("record Answer{int n;} Answer main(int n){return Answer(n);}") })
            foreach (var emit in new Func<ScalarPlan, byte[]>[] { Cil.EmitNumeric, NumericWasm.Emit })
                try { emit(plan); throw new Exception("Unsupported target accepted."); }
                catch (InvalidDataException e) when (e.Message.Contains("GV3010")) { }
    }

    private static ScalarPlan Compile(string source, GiveModule? module = null)
    {
        var tree = SyntaxTree.ParseText(source);
        var result = (module?.Link(tree) ?? DataCompiler.BindGive(tree)).Plan();
        if (result.Scalar == null) throw new Exception(source + " " + string.Join(", ", result.Diagnostics));
        return ScalarPlan.Read(Encoding.UTF8.GetBytes(result.Scalar.Write()));
    }

    private static void Verify(ScalarPlan plan, IEnumerable<long[]> cases,
        Func<long[], (int Error, long Value)>? oracle = null)
    {
        byte[] image = Cil.EmitNumeric(plan), wasm = NumericWasm.Emit(plan);
        if (!image.SequenceEqual(Cil.EmitNumeric(plan)) || !wasm.SequenceEqual(NumericWasm.Emit(plan)))
            throw new Exception("Unstable generated bytes.");
        var method = Assembly.Load(image).GetType("Give.Generated.Numeric")!.GetMethod("Run")!.CreateDelegate<Kernel>();
        if (method(null!, out long empty) != 5 || empty != 0 || method(new long[65], out _) != 5)
            throw new Exception("Invalid ABI input accepted.");
        var types = plan.InputLayout?.Leaves ?? (plan.Input == null ? [] : [plan.Input]);
        for (int i = 0; i < types.Length; i++)
            foreach (long invalid in types[i] switch
            {
                "bool" => new long[] { -1, 2 }, "int" => new[] { int.MinValue - 1L, int.MaxValue + 1L },
                "byte" or "ushort" or "uint" => new[] { -1L, 1L << Integral.Width(types[i]) },
                _ => Array.Empty<long>()
            })
            {
                var cells = new long[types.Length];
                cells[i] = invalid;
                if (method(cells, out long payload) != 5 || payload != 0)
                    throw new Exception("Invalid input cell accepted.");
            }
        static object Scalar(string type, long n) => type switch
        {
            "bool" => n != 0, "int" => (object)checked((int)n), "long" => n,
            "byte" or "ushort" or "uint" => Integral.FromNumber(type, n),
            "ulong" => unchecked((ulong)n), _ => throw new Exception()
        };
        var vectors = new List<object>();
        foreach (long[] raw in cases)
        {
            object? input = plan.InputLayout is { } record ? new PublishedRecord(record.Name,
                record.Fields.ToDictionary(f => f.Name, f => Scalar(f.Type, raw[f.Offset]))) :
                plan.Input == null ? null : Scalar(plan.Input, raw[0]);
            (int Error, long Value) Reference(bool proof)
            {
                try
                {
                    object result = proof ? ScalarRunner.Run(plan, input) : ScalarRunner.RunChecked(plan, input);
                    return (0, result is ulong word ? unchecked((long)word) : Convert.ToInt64(result));
                }
                catch (OverflowException) { return (1, 0); }
                catch (DivideByZeroException) { return (2, 0); }
                catch (ArgumentOutOfRangeException) { return (3, 0); }
                catch (ContractException) { return (4, 0); }
            }
            var expected = Reference(false);
            int error = method(raw, out long value);
            if (oracle != null && oracle(raw) != expected)
                throw new Exception($"Independent oracle disagreed at {string.Join(',', raw)}: {oracle(raw)} vs {expected}");
            if ((error, value) != expected || Reference(true) != expected)
                throw new Exception($"Numeric mismatch {string.Join(',', raw)}: {(error, value)} versus {expected}");
            vectors.Add(new { input = raw.Select(n => n.ToString(CultureInfo.InvariantCulture)), error,
                value = value.ToString(CultureInfo.InvariantCulture) });
        }
        Console.WriteLine(JsonSerializer.Serialize(new { wasm, plan = JsonElement.Parse(plan.Write()), vectors }));
    }
}
