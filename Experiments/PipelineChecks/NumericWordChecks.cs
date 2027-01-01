// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.Library;

internal static partial class NumericChecks
{
    private static void WrappingWords()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "binary");
        var functions = File.ReadAllText(Path.Combine(folder,"Wrapping.gv"));
        var module = GiveModule.Create("Give.Binary", [new SourceText(functions, "Wrapping.gv")]);
        ScalarPlan Link(string code, string? custom = null)
        {
            var packed = custom == null ? module : GiveModule.Create("Give.Binary", [new SourceText(custom, "Other.gv")]);
            var source = new SourceText(code, "Counter.gv");
            var result = packed.Link(SyntaxTree.ParseGiveText(source)).Plan();
            if (result.Scalar == null || !result.Diagnostics.IsEmpty)
                throw new Exception(code + "\n" + string.Join("\n", result.Diagnostics));
            return ScalarPlan.Read(Encoding.UTF8.GetBytes(result.Scalar.Write()));
        }
        static OpCode[] Ops(ScalarPlan plan)
        {
            var type = Assembly.Load(Cil.EmitNumeric(plan)).GetType("Give.Generated.Numeric")!;
            var body = type.GetMethod("Run")!.GetMethodBody()!.GetILAsByteArray()!;
            return FixedEditCilChecks.Decode(body).ToArray();
        }
        string Client(string type, string expression) => $$"""
            namespace Counter;
            import Give.Binary;
            public record Pair { {{type}} a; {{type}} b; }
            public {{type}} main(Pair p) { return {{expression}}; }
            """;

        static long Cell(BigInteger x) => unchecked((long)(ulong)x);
        static BigInteger Read(long x) => unchecked((ulong)x);
        static IEnumerable<long[]> Pairs(int bits)
        {
            long half = 1L << (bits / 2);
            ulong max = ulong.MaxValue >> (64 - bits);
            long[] edges = [0,1,2,7,half-1,half,half+1,(long)(max>>1),unchecked((long)((max>>1)+1)),
                unchecked((long)(max-1)),unchecked((long)max)];
            foreach (var a in edges) foreach (var b in edges) yield return [a, b];
            var random = new Random(6880 + bits);
            byte[] bytes = new byte[16];
            for (int i = 0; i < 128; ++i)
            {
                random.NextBytes(bytes);
                yield return [unchecked((long)(BitConverter.ToUInt64(bytes, 0) & max)),
                    unchecked((long)(BitConverter.ToUInt64(bytes, 8) & max))];
            }
        }

        foreach (var (width, type) in new[] { (8,"byte"),(16,"ushort"),(32,"uint"),(64,"ulong") })
        foreach (var (name, op) in new[] { ("Add",OpCodes.Add),("Subtract",OpCodes.Sub),("Multiply",OpCodes.Mul) })
        {
            var plan = Link(Client(type, $"Wrapping{name}{width}(p.a,p.b)"));
            BigInteger mask = (BigInteger.One << width) - 1;
            Verify(plan, Pairs(width), row =>
            {
                var a = Read(row[0]);
                var b = Read(row[1]);
                return (0, Cell(mask & (name switch { "Add" => a+b, "Subtract" => a-b, _ => a*b })));
            });
            // Arithmetic must collapse on an unknown pair. No monolithic
            // constant folding and no quotient guard on wrapping multiply.
            OpCode[] operations = Ops(plan);
            if (operations.Count(o => o == op) != 1 || operations.Contains(OpCodes.Div_Un))
                throw new Exception($"Expected one {name} at width {width}.");
        }

        var timer = Link(File.ReadAllText(Path.Combine(folder,"Pulse.gv")));
        BigInteger modulus = BigInteger.One << 64;
        Verify(timer, Pairs(64).SelectMany(row => new long[] { 0,1,2,17,-1 }.Select(n => new[] { row[0],row[1],n })), row =>
        {
            BigInteger start = Read(row[0]), current = Read(row[1]), period = Read(row[2]);
            var elapsed = (current + modulus - start) % modulus;
            if (elapsed == 0) return (0, row[0]);
            if (period == 0) return (2, 0);
            var count = (elapsed + period - 1) / period;
            return (0, Cell((start + count * period) % modulus));
        });

        // Ordinary arithmetic still faults. The two arguments can fail
        // differently and the selected one must be the first demanded one.
        foreach (string expression in new[] { "p.a + p.b", "p.a - p.b", "p.a * p.b",
            "WrappingAdd64(p.a + 1UL, 1UL / p.b)", "WrappingAdd64(1UL / p.b, p.a + 1UL)",
            "WrappingMultiply64(Require(p.a > 0UL, p.a), 1UL / p.b)",
            "WrappingMultiply64(1UL / p.b, Require(p.a > 0UL, p.a))",
            "if(p.a==0UL){ 42UL }else{ WrappingMultiply64(p.a, 1UL / p.b) }" })
            Verify(Link(Client("ulong", expression)), Pairs(64));

        // Negative controls are valid programs. Changing a limb, mask,
        // carry or shift must retain that calculation and its failures.
        void Change(string type, string function, string old, string replacement)
        {
            var changed = functions.Replace(old, replacement, StringComparison.Ordinal);
            if (changed == functions) throw new Exception("Unexercised mutation " + old);
            string client = Client(type, function + "(p.a,p.b)");
            var plan = Link(client, changed);
            var pairs = Pairs(Integral.Width(type)).ToArray();
            Verify(plan, pairs);
            static Kernel Run(ScalarPlan plan) => Assembly.Load(Cil.EmitNumeric(plan)).GetType("Give.Generated.Numeric")!
                .GetMethod("Run")!.CreateDelegate<Kernel>();
            var original = Run(Link(client));
            var variant = Run(plan);
            if (!pairs.Any(row => original(row, out long a) != variant(row, out long b) || a != b))
                throw new Exception("No observable change for " + old);
        }
        Change("ulong", "WrappingAdd64", "(low >>> 32)", "(low >>> 31)");
        Change("ulong", "WrappingAdd64", "(a >>> 32)", "(b >>> 32)");
        Change("ulong", "WrappingSubtract64", "1UL - (low", "2UL - (low");
        Change("ulong", "WrappingSubtract64", "4294967296UL", "4294967295UL");
        Change("ulong", "WrappingMultiply64", "x * (b >>> 32)", "y * (b >>> 32)");
        Change("ulong", "WrappingMultiply64", "first & mask", "first & 65535UL");
        Change("ulong", "WrappingMultiply64", "(high << 32)", "(high << 31)");
        Change("uint", "WrappingMultiply32", "4294967295UL", "2147483647UL");
        Change("ushort", "WrappingSubtract16", "65536UL", "65535UL");
        Change("byte", "WrappingAdd8", "255UL", "254UL");

        // A legal source-free plan can require a failing operation on an
        // interior limb. An optimizer that just matches the data edges would
        // lose the division, even though the arithmetic is identical.
        var addition = Link(Client("ulong", "WrappingAdd64(p.a,p.b)"));
        var prior = addition.Body.Steps.Select(step => step.Activity).ToArray();
        if (prior[1].Name != "Field.0" || prior[2].Name != "Field.1") throw new Exception("Unexpected pair fields.");
        static int Move(int id) => id > 3 ? id + 1 : id;
        int firstPart = prior.First(a => a.Name == "BitAnd").Id;
        var shifted = prior.Skip(3).Select(a => a with
        {
            Id = Move(a.Id), Inputs = [.. a.Inputs.Select(Move)],
            After = a.Id == firstPart ? [4] : [.. a.After.Select(Move)]
        });
        var ordered = new ScalarPlan(Plan.Create([.. prior.Take(3),
            new(4, Form.Apply, "Div", "ulong", [2,3], [], []), .. shifted], Move(addition.Body.Result)));
        Verify(ordered, Pairs(64), row => row[1] == 0 ? (2,0) :
            (0, Cell((Read(row[0]) + Read(row[1])) % modulus)));

        // The application can rename a function or use it in the body of
        // an ordinary loop. The outer guard can prevent all visits.
        var loop = Link("""
            namespace Counter;
            import Give.Binary;
            public record Input { ulong seed; ulong factor; int count; }
            public ulong main(Input input) {
                var value = input.seed;
                for(var i=0;i<input.count;i++) {
                    value = Next(value,input.factor);
                }
                return value;
            }
            """, functions.Replace("WrappingMultiply64","Next",StringComparison.Ordinal));
        var loopOps = Ops(loop);
        if (loopOps.Count(op => op == OpCodes.Mul) != 1 || loopOps.Contains(OpCodes.Div_Un))
            throw new Exception("Expected a wrapping product in the loop.");
        Verify(loop, Pairs(64).SelectMany(row => new long[] { -3, 0, 1, 2, 9 }.Select(n => new[] {row[0],row[1],n})), row =>
        {
            var n = Read(row[0]);
            for (int i = 0; i < row[2]; ++i) n = n * Read(row[1]) % modulus;
            return (0, Cell(n));
        });
    }
}
