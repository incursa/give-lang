// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using Monad.Computation.Frozen;

namespace Monad.Computation;

public sealed partial class GroupedRows
{
    /// <summary>Upper bounds, retained for existing consumers. Use InputRanges
    /// for both signed endpoints. A masked field alone needs no bound.</summary>
    public ImmutableArray<(int Field, int Maximum)> InputBounds { get; } = [];
    public ImmutableArray<(int Field, int Minimum, int Maximum)> InputRanges { get; } = [];

    // The byte representation has only nonnegative values. The normalizer
    // requires a positive constant denominator for both representations.
    private static long BinaryMaximum(string op, long x, long y) => op switch
    {
        _ when x < 0 || y < 0 => throw new InvalidDataException("Unbounded signed input."),
        "Add" => x + y,
        "Mul" => x * y,
        "BitAnd" => Math.Min(x, y),
        "Div" when y > 0 => x / y,
        "Mod" when y > 0 => Math.Min(x, y - 1),
        "BitOr" or "BitXor" => x == 0 && y == 0 ? 0 :
            (1L << (BitOperations.Log2((ulong)Math.Max(x, y)) + 1)) - 1,
        _ => throw new InvalidDataException("Unknown or fallible grouped arithmetic.")
    };

    // Both operands have already been proved to fit in int. Every candidate
    // endpoint, including int.MinValue squared, therefore fits in long.
    private readonly record struct Range(long Low, long High)
    {
        internal static Range Signed => new(int.MinValue, int.MaxValue);

        internal static Range Combine(string op, Range a, Range b)
        {
            if (op == "Add") return new(a.Low + b.Low, a.High + b.High);
            if (op == "Mul")
            {
                long x = a.Low * b.Low, y = a.Low * b.High, z = a.High * b.Low, w = a.High * b.High;
                return new(Math.Min(Math.Min(x, y), Math.Min(z, w)), Math.Max(Math.Max(x, y), Math.Max(z, w)));
            }
            if (op == "BitAnd")
            {
                if (a.Low >= 0 && b.Low >= 0) return new(0, Math.Min(a.High, b.High));
                if (a.Low >= 0) return new(0, a.High);
                if (b.Low >= 0) return new(0, b.High);
                return Signed;
            }
            if (op is "BitOr" or "BitXor")
                return a.Low < 0 || b.Low < 0 ? Signed : new(0, BinaryMaximum(op, a.High, b.High));
            if (b.Low == b.High && b.Low > 0)
            {
                if (op == "Div") return new(a.Low / b.Low, a.High / b.Low);
                if (op == "Mod") return new(Math.Max(Math.Min(0, a.Low), 1 - b.Low),
                    Math.Min(Math.Max(0, a.High), b.Low - 1));
            }
            throw new InvalidDataException("Unknown or fallible grouped arithmetic.");
        }
    }

    private readonly RowProgram? program;

    private GroupedRows(Analysis plan, ImmutableList<Field> fields, int maximumKey, int rows, int perKey,
        ImmutableArray<(int Field, int Minimum, int Maximum)> limits)
    {
        Input = plan.Input;
        Result = plan.Result;
        Groups = plan.Groups;
        Key = plan.Key;
        Expressions = plan.Expressions;
        Reads = plan.Reads;
        Fields = fields;
        MaximumKey = maximumKey;
        MaximumRows = rows;
        MaximumRowsPerKey = perKey;
        program = plan.Program;
        InputRanges = limits;
        InputBounds = [.. limits.Select(b => (b.Field, b.Maximum))];
        Output = [];
    }

    // Verify the shape and recurrence once at binding. No plan traversal
    // or compilation is needed to decide whether a later batch fits.
    internal sealed class Analysis
    {
        internal RecordLayout Input { get; }
        internal RecordLayout Result { get; }
        internal int Groups { get; }
        internal Term Key { get; }
        internal ImmutableArray<(string Operation, Term Value)> Fields { get; }
        internal ImmutableArray<Term> Expressions { get; }
        internal ImmutableArray<int> Reads { get; }
        internal ImmutableArray<int> RequiredBounds { get; }
        internal RowProgram Program { get; }
        internal GroupedRows? Unconditional { get; }

        internal Analysis(EntrySummary entry, RecordLayout input, RecordLayout result)
        {
            var builder = new Builder(entry, input, result);
            Input = input;
            Result = result;
            Groups = builder.Groups;
            Key = builder.Key;
            Fields = [.. builder.Merges];
            RequiredBounds = [.. builder.RequiredBounds.Order()];
            (Expressions, Reads) = Reachable(Key, Fields.Select(f => f.Value));
            Program = new(this);
            if (!RequiredBounds.IsEmpty) return;
            Unconditional = ForRows(builder.MaximumRows, _ => null, out var reason);
            // A large contribution can still fit on a shorter batch. A
            // constant out-of-range key or expression never gets a dispatch.
            if (Unconditional == null && ForRows(1, _ => null, out _) == null)
                throw new InvalidDataException($"GV3010: cannot prove a private grouped record reduction ({reason}).");
        }

        internal GroupedRows? ForRows(int rows, OwnedColumn.Snapshot[] columns, CancellationToken token, out string? reason)
            => ForRows(rows, i => columns[i].IntegerRange, out reason, columns, token);

        private GroupedRows? ForRows(int rows, Func<int, (int Min, int Max)?> range, out string? reason,
            OwnedColumn.Snapshot[]? columns = null, CancellationToken token = default)
        {
            reason = null;
            if (Unconditional != null) return Unconditional;
            var limits = ImmutableArray.CreateBuilder<(int, int, int)>();
            var bound = new Dictionary<Term, Range>();
            foreach (var term in Expressions)
            {
                Range value;
                if (term.Op == "Const") value = new(term.Number, term.Number);
                else if (term.Op == "Load")
                {
                    if (!RequiredBounds.Contains(term.Number)) value = Range.Signed;
                    else if (range(term.Number) is { } actual)
                    {
                        limits.Add((term.Number, actual.Min, actual.Max));
                        value = new(actual.Min, actual.Max);
                    }
                    else
                    {
                        reason = $"no signed bounds for {Input.LeafPath(term.Number)}";
                        return null;
                    }
                }
                else value = Range.Combine(term.Op, bound[term.Args[0]], bound[term.Args[1]]);
                if (value.Low < int.MinValue || value.High > int.MaxValue)
                {
                    reason = $"possible {term.Op} overflow";
                    return null;
                }
                bound.Add(term, value);
            }
            if (bound[Key].Low < 0 || bound[Key].High >= Groups)
            {
                reason = "key outside group array";
                return null;
            }
            // Any subset of contributions can be a partial sum, including
            // just the credits or just the debits. No cancellation between
            // them is required for safety. Count real keys only if needed.
            int perKey = rows, limitingField = 0;
            for (int i = 0; i < Fields.Length; i++)
            {
                var (operation, delta) = Fields[i];
                if (operation != "sum") continue;
                var (low, high) = bound[delta];
                long count = perKey;
                if (high > 0) count = Math.Min(count, int.MaxValue / high);
                if (low < 0) count = Math.Min(count, int.MinValue / low);
                if (count < perKey) (perKey, limitingField) = ((int)count, i);
            }
            if (perKey < rows && (columns == null ||
                !Program.Fits(rows, Groups, perKey, columns, default, token)))
            {
                reason = $"possible overflow in {Result.LeafPath(limitingField)}";
                return null;
            }
            var fields = ImmutableList.CreateBuilder<Field>();
            foreach (var (operation, delta) in Fields)
            {
                int floor = (int)Math.Min(0, bound[delta].Low);
                int ceiling = (int)Math.Max(0, bound[delta].High);
                fields.Add(new(operation, delta, operation == "sum" ? checked(ceiling * perKey) : ceiling, ceiling)
                {
                    Minimum = operation == "sum" ? checked(floor * perKey) : floor,
                    ContributionMinimum = floor
                });
            }
            return new(this, fields.ToImmutable(), (int)bound[Key].High, rows, perKey, limits.ToImmutable());
        }
    }

    /// <summary>Check a detached device input, including any restrictions
    /// derived from a particular invocation. A proof cannot authorize a
    /// bigger batch or a replacement array with wider values.</summary>
    public void ValidateColumns(ReadOnlySpan<int> columns, int rowCount, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (rowCount < 0 || rowCount > MaximumRows || columns.Length != checked(Reads.Length * rowCount))
            throw new InvalidDataException("Expected one complete column for each grouped input read.");
        for (int i = 0; i < Reads.Length; i++)
        {
            int min = Input == null ? 0 : int.MinValue, max = Input == null ? byte.MaxValue : int.MaxValue;
            foreach (var limit in InputRanges)
                if (limit.Field == Reads[i]) (min, max) = (limit.Minimum, limit.Maximum);
            if (min == int.MinValue && max == int.MaxValue) continue;
            var field = columns.Slice(i * rowCount, rowCount);
            for (int j = 0; j < field.Length; j++)
            {
                if ((j & 1023) == 0) token.ThrowIfCancellationRequested();
                if (field[j] < min || field[j] > max)
                    throw new InvalidDataException($"Input field {Reads[i]} exceeds the proved range {min}..{max}.");
            }
        }
        // External callers can reuse a proof with a different column
        // buffer. The new rows must independently satisfy its key limit.
        if (rowCount > MaximumRowsPerKey &&
            (program == null || !program.Fits(rowCount, Groups, MaximumRowsPerKey, null, columns, token)))
            throw new InvalidDataException("Input exceeds the proved number of rows per key.");
    }
}
