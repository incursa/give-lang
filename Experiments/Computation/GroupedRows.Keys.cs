// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation.Frozen;

namespace Monad.Computation;

public sealed partial class GroupedRows
{
    // The CPU lowering, exact key count and optional placement sample
    // all consume this same instruction order. The first part ends at the
    // key. Nothing in a contribution has to run to count destinations.
    internal enum Op { Const, Load, Add, Mul, Div, Mod, BitAnd, BitOr, BitXor }

    internal readonly record struct Instruction(Op Operation, int Number, int Left, int Right, int Ordinal)
    {
        internal int Evaluate(int x, int y) => Operation switch
        {
            Op.Const => Number, Op.Add => x + y, Op.Mul => x * y, Op.Div => x / y, Op.Mod => x % y,
            Op.BitAnd => x & y, Op.BitOr => x | y, Op.BitXor => x ^ y,
            _ => throw new InvalidOperationException()
        };
    }

    internal sealed class RowProgram
    {
        internal ImmutableArray<Instruction> Steps { get; }
        internal int Key { get; }
        internal ImmutableArray<int> Values { get; }

        internal RowProgram(Analysis plan)
        {
            var registers = new Dictionary<Term, int>();
            var steps = ImmutableArray.CreateBuilder<Instruction>(plan.Expressions.Length);
            foreach (var term in plan.Expressions)
            {
                int left = term.Args.IsEmpty ? 0 : registers[term.Args[0]];
                int right = term.Args.IsEmpty ? 0 : registers[term.Args[1]];
                var code = Enum.Parse<Op>(term.Op);
                int ordinal = code == Op.Load ? plan.Reads.IndexOf(term.Number) : -1;
                steps.Add(new(code, term.Number, left, right, ordinal));
                registers.Add(term, registers.Count);
            }
            Steps = steps.MoveToImmutable();
            Key = registers[plan.Key];
            Values = [.. plan.Fields.Select(f => registers[f.Value])];
        }

        internal int KeyAt(OwnedColumn.Snapshot[] input, int row, Span<int> registers) =>
            KeyAt(input, default, 0, row, registers);

        private int KeyAt(OwnedColumn.Snapshot[]? input, ReadOnlySpan<int> staged,
            int rows, int row, Span<int> registers)
        {
            for (int i = 0; i <= Key; i++)
            {
                var step = Steps[i];
                registers[i] = step.Operation != Op.Load ? step.Evaluate(registers[step.Left], registers[step.Right])
                    : input == null ? staged[step.Ordinal * rows + row] : input[step.Number].IntegerAt(row);
            }
            return registers[Key];
        }

        internal bool Fits(int rows, int groups, int limit, OwnedColumn.Snapshot[]? input,
            ReadOnlySpan<int> staged, CancellationToken token)
        {
            if (rows <= limit) return true;
            if ((long)groups * limit < rows) return false;
            var counts = new int[groups];
            var registers = new int[Key + 1];
            for (int i = 0; i < rows; i++)
            {
                if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                int key = KeyAt(input, staged, rows, i, registers);
                if (key < 0 || key >= groups || ++counts[key] > limit) return false;
            }
            return true;
        }
    }
}
