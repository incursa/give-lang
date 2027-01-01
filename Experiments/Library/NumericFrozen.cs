// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;
using Monad.Computation.Frozen;

namespace Monad.Library;

internal abstract partial class NumericTarget
{
    // Inline data keeps its original value equality. A verified external
    // window is identified by its type, blob digest, offset and extent.
    internal readonly struct NumericTable : IEquatable<NumericTable>
    {
        private readonly ByteConstant? literal;
        private readonly FrozenBytes window;
        private readonly FrozenReference reference;

        internal NumericTable(ByteConstant literal) => this.literal = literal;
        internal NumericTable(FrozenBytes window, FrozenReference reference) =>
            (this.window, this.reference) = (window, reference);

        internal int Length => literal?.Length ?? window.Count;

        internal byte[] ToArray() => ToArray(0, Length);

        // A deployment copy is distinct from returning a Give bytes value.
        // Copy only the requested section when a target needs tiled storage.
        internal byte[] ToArray(int start, int length)
        {
            if (literal != null)
            {
                var bytes = literal.ToArray();
                if (start == 0 && length == bytes.Length) return bytes;
                return bytes.AsSpan(start, length).ToArray();
            }
            var slice = window.Slice(start, length);
            var data = new byte[length];
            slice.CopyTo(data);
            return data;
        }

        public bool Equals(NumericTable other) => literal != null
            ? literal.Equals(other.literal)
            : other.literal == null && reference == other.reference;
        public override bool Equals(object? value) => value is NumericTable table && Equals(table);
        public override int GetHashCode() => literal?.GetHashCode() ?? reference.GetHashCode();
    }

    // Admission has already checked every use, including dormant ones. Keep
    // exactly one detached plan for both the ABI and the code generator.
    internal sealed class FrozenProgram
    {
        internal ScalarPlan Plan { get; }
        internal ImmutableArray<string> Arguments { get; }
        private readonly NumericTable[] tables;
        private readonly int[] positions;

        private FrozenProgram(FrozenReader reader, FrozenTable table)
        {
            Plan = reader.Plan;
            Arguments = reader.Inputs;
            var leaves = Inputs(Plan);
            var references = reader.References;
            positions = new int[leaves.Length];
            tables = new NumericTable[references.Length];
            int cell = 0, data = 0;
            for (int i = 0; i < leaves.Length; i++)
            {
                if (leaves[i] != "bytes")
                {
                    positions[i] = cell++;
                    continue;
                }
                var reference = references[data];
                var value = table.Resolve(data, reference);
                positions[i] = ~data;
                tables[data++] = new(value, reference);
            }
        }

        internal static FrozenProgram Bind(FrozenReader reader, FrozenTable table, string approvedPin)
        {
            ArgumentNullException.ThrowIfNull(reader);
            reader.Validate(table, approvedPin);
            return new(reader, table);
        }

        internal int Position(int leaf) => positions[leaf];
        internal NumericTable Table(int leaf) => tables[~positions[leaf]];
    }

    private sealed partial class Schedule
    {
        private readonly Dictionary<int, NumericTable> external = [];
        private readonly HashSet<NumericTable> embedded = [];
        private long embeddedBytes;

        private NumericTable Table(int id)
        {
            if (external.TryGetValue(id, out var window)) return window;
            if (At(id).Bytes is { } literal) return new(literal);
            throw new InvalidDataException($"GV3010: expected an immutable byte source at slot {id}.");
        }

        // A compressed directory may contain many different overlapping
        // windows. Bound the sum of distinct reads in the generated image,
        // independently of the directory's shared original blob storage.
        private void Read(int id, NumericTable table)
        {
            if (program != null && external.ContainsKey(id) && embedded.Add(table))
            {
                embeddedBytes += table.Length;
                if (table.Length > 16 << 20 || embeddedBytes > 32 << 20)
                    throw new InvalidDataException("GV3011: numeric deployment allows 16 MiB per external window and 32 MiB total external data.");
            }
            code.Add(new(Op.ReadTable, id));
        }
    }
}
