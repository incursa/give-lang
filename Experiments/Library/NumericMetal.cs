// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Computation;

namespace Monad.Library;

/// <summary>Compile one verified numeric entry to a Metal compute kernel. Each
/// thread evaluates one independent invocation, including its own failures.</summary>
public static class NumericMetal
{
    public const int MaxVisits = 65536;
    public const int VisitLimitStatus = 6;

    public static string Emit(ScalarPlan plan)
    {
        NumericTarget.Validate(plan);
        return new Writer().Build(plan);
    }

    private sealed class Writer : NumericTarget
    {
        private readonly StringBuilder body = new(), tables = new();
        private readonly Dictionary<NumericTable, int> indices = [];
        private readonly Stack<int> blocks = [];
        private int depth, peak, arity, cells;
        private bool loops, division;

        // Some Apple drivers fail pipeline creation for full-width variable
        // 64-bit divisors. Keep the common 32-bit magnitude case native.
        // The shared schedule checks zero and signed overflow first.
        private const string Divide = """
            inline ulong divide_cells(ulong a, ulong b, bool sign, bool remainder) {
                bool negA = sign && (a >> 63) != 0;
                bool negB = sign && (b >> 63) != 0;
                ulong x = negA ? 0ul - a : a;
                ulong y = negB ? 0ul - b : b;
                ulong result;
                if ((x | y) <= 0xfffffffful) {
                    result = remainder ? uint(x) % uint(y) : uint(x) / uint(y);
                } else {
                    // Each partial dividend is a prefix of x and fits in 64 bits.
                    ulong q = 0ul, r = 0ul;
                    for (int i = 63; i >= 0; --i) {
                        r = (r << 1) | ((x >> i) & 1ul);
                        q <<= 1;
                        if (r >= y) { r -= y; q |= 1ul; }
                    }
                    result = remainder ? r : q;
                }
                return (remainder ? negA : negA != negB) ? 0ul - result : result;
            }
            """;

        internal string Build(ScalarPlan plan)
        {
            LowerWithEdits(plan, null);
            if (depth != 0 || blocks.Count != 0) throw new InvalidDataException("Unbalanced Metal schedule.");
            var code = new StringBuilder("#include <metal_stdlib>\nusing namespace metal;\n");
            code.Append(tables);
            if (division) code.AppendLine(Divide);
            code.AppendLine("inline ulong2 evaluate(device const ulong* row) {");
            if (loops) code.AppendLine($"uint remaining = {MaxVisits}u;");
            for (int i = 0; i < cells; ++i)
                code.AppendLine(i < arity ? $"ulong v{i} = row[{i}];" : $"ulong v{i} = 0ul;");
            for (int i = 0; i < peak; ++i) code.AppendLine($"ulong s{i} = 0ul;");
            code.Append(body);
            code.AppendLine("}");
            code.AppendLine("kernel void give_rows(device const ulong* rows [[buffer(0)]],");
            code.AppendLine("    device ulong2* results [[buffer(1)]], constant uint& count [[buffer(2)]],");
            code.AppendLine("    uint i [[thread_position_in_grid]]) {");
            code.AppendLine($"    if (i < count) results[i] = evaluate(rows + i * {arity}u);");
            return code.AppendLine("}").ToString();
        }

        protected override void Start(int inputs, int locals) => (arity, cells) = (inputs, locals);

        // Materialize each stack push at its original position. A later store
        // or branch must never change the meaning of an earlier load.
        private void Push(string expression)
        {
            body.AppendLine($"s{depth++} = {expression};");
            peak = Math.Max(peak, depth);
        }
        private string Pop() => depth > 0 ? $"s{--depth}" : throw new InvalidDataException("Empty Metal stack.");
        protected override void Get(int local) => Push($"v{local}");
        protected override void Set(int local) => body.AppendLine($"v{local} = {Pop()};");
        protected override void Literal(long value) => Push($"0x{unchecked((ulong)value):x}ul");

        protected override void ReadTable(NumericTable table)
        {
            if (!indices.TryGetValue(table, out int id))
            {
                if (table.Length > 16384 - indices.Keys.Sum(k => k.Length))
                    throw new NotSupportedException("Metal supports up to 16 KiB of embedded tables.");
                indices.Add(table, id = indices.Count);
                tables.Append($"constant uchar t{id}[] = {{").AppendJoin(',', table.ToArray()).AppendLine("};");
            }
            // The shared schedule has already checked the selected slice.
            Push($"ulong(t{id}[uint({Pop()})])");
        }

        private string Expression(Op op)
        {
            var b = Pop();
            switch (op)
            {
                case Op.Eqz: return $"({b} == 0ul)";
                case Op.Truth: return $"({b} != 0ul)";
                case Op.Signed32: return $"ulong(long(as_type<int>(uint({b}))))";
                case Op.PopCount64: return $"ulong(popcount({b}))";
            }
            var a = Pop();
            // Unsigned cells wrap before the shared checked-overflow tests.
            // Reinterpret only for signed operations. CLR shifts use six bits.
            if (op is Op.Div or Op.Rem or Op.UnsignedDiv or Op.UnsignedRem)
            {
                division = true;
                string sign = op is Op.Div or Op.Rem ? "true" : "false";
                string rem = op is Op.Rem or Op.UnsignedRem ? "true" : "false";
                return $"divide_cells({a}, {b}, {sign}, {rem})";
            }
            var x = $"as_type<long>({a})";
            var y = $"as_type<long>({b})";
            return op switch
            {
                Op.Add => $"{a} + {b}", Op.Sub => $"{a} - {b}", Op.Mul => $"{a} * {b}",
                Op.And => $"{a} & {b}", Op.Or => $"{a} | {b}", Op.Xor => $"{a} ^ {b}",
                Op.Shl => $"{a} << ({b} & 63ul)", Op.Ushr => $"{a} >> ({b} & 63ul)",
                Op.Shr => $"ulong({x} >> ({b} & 63ul))",
                Op.Eq => $"{a} == {b}", Op.Ne => $"{a} != {b}",
                Op.Lt => $"{x} < {y}", Op.Gt => $"{x} > {y}",
                Op.Lte => $"{x} <= {y}", Op.Gte => $"{x} >= {y}",
                Op.UnsignedLte => $"{a} <= {b}", Op.UnsignedGt => $"{a} > {b}",
                _ => throw new InvalidDataException($"Unsupported Metal operation {op}.")
            };
        }

        private void CheckBlock()
        {
            if (blocks.Count == 0 || blocks.Peek() != depth) throw new InvalidDataException("Unbalanced Metal block.");
        }

        protected override void Emit(Op op)
        {
            // This is a lexical exit for one deferred field, never a
            // model iteration. Only true back edges consume visit capacity.
            if (op == Op.BeginField)
            {
                blocks.Push(depth);
                body.AppendLine("do {");
            }
            else if (op == Op.AbortField) body.AppendLine("break;");
            else if (op == Op.EndField)
            {
                CheckBlock();
                blocks.Pop();
                body.AppendLine("} while (false);");
            }
            else if (op == Op.Loop)
            {
                loops = true;
                blocks.Push(depth);
                body.AppendLine("do {");
                body.AppendLine($"if (remaining-- == 0u) return ulong2({VisitLimitStatus}ul, 0ul);");
            }
            else if (op == Op.Repeat)
            {
                body.AppendLine($"}} while ({Pop()} != 0ul);");
                CheckBlock();
                blocks.Pop();
            }
            else Push(Expression(op));
        }
        protected override void If(Op condition)
        {
            body.AppendLine($"if ({Expression(condition)}) {{");
            blocks.Push(depth);
        }
        protected override void Else() { CheckBlock(); body.AppendLine("} else {"); }
        protected override void End() { CheckBlock(); blocks.Pop(); body.AppendLine("}"); }
        protected override void Exit(int error, int result = -1)
        {
            string value = result < 0 ? "0ul" : $"v{result}";
            body.AppendLine($"return ulong2({error}ul, {value});");
        }
    }
}
