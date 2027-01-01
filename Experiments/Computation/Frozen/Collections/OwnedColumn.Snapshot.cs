// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Monad.Computation.Frozen;

public static partial class OwnedColumn
{
    // All managed column lowerings charge the canonical value and detach
    // an untrusted seed on the first edit. Share only runtime-owned pages.
    internal static object Apply(string port, string op, object x, object? y, object? z, Action<long>? charge)
    {
        if (x is Snapshot column) return column.Apply(port, op, y, z, charge);
        var data = (byte[])x;
        return op switch
        {
            "ColumnCount" => Count(port, data, charge),
            "ColumnGet" => Get(port, data, (int)y!, charge),
            "ColumnAppend" => Snapshot.Start(port, data, null, y!, charge),
            "ColumnSet" => Snapshot.Start(port, data, (int)y!, z!, charge),
            _ => throw new InvalidDataException($"Unknown column operation '{op}.{port}'.")
        };
    }

    internal static int AppendLength(int count, int limit)
    {
        if (count < 0 || count >= limit || limit > ColumnOperation.MaxCount)
            throw new InvalidDataException("Invalid or oversized array extent.");
        return count + 1;
    }

    internal static int ReplaceLength(int count, int index)
    {
        if (count is < 0 or > ColumnOperation.MaxCount) throw new InvalidDataException("Invalid array extent.");
        if (index < 0 || index >= count) throw new ArgumentOutOfRangeException(nameof(index));
        return count;
    }

    // Only runtime-owned values produced by Append/Set can enter this representation.
    // Never attach this index to caller-owned bytes. A page is immutable even when
    // one branch immediately overwrites the position that another branch just popped.
    internal sealed class Snapshot
    {
        private const int Rows = 32;
        private readonly FrozenShape shape;
        private readonly int width;
        // A bytes cell can refer to a runtime-owned column. Keep its
        // canonical extent for quotas without copying its contents.
        private readonly record struct Page(ReadOnlyMemory<byte> Data, Snapshot? Child = null)
        {
            internal int Length => Child == null ? Data.Length : sizeof(int) + Child.Length;
        }
        private readonly ImmutableList<Page> pages;
        private readonly ReadOnlyMemory<byte> tail;
        private readonly int count;
        internal int Length { get; }

        private Snapshot(FrozenShape shape, int width, ImmutableList<Page> pages,
            ReadOnlyMemory<byte> tail, int count, int length)
        {
            this.shape = shape;
            this.width = width;
            this.pages = pages;
            this.tail = tail;
            this.count = count;
            Length = length;
        }

        // The first write still scans the entire untrusted input, including
        // dormant suffixes, and debits the same work in the same order.
        internal static Snapshot Start(string port, byte[] seed, int? index, object item, Action<long>? charge)
        {
            if (port == "bytes" && item is Snapshot)
            {
                // Scan validates and detaches the entire variable-width
                // seed, including cells after a replacement. Charge it once.
                var input = Scan(port, seed, index, charge);
                return FromValidated(port, input.Data).Edit(index, item, charge);
            }
            var bytes = index is int i ? Set(port, seed, i, item, charge) : Append(port, seed, item, charge);
            return FromValidated(port, bytes);
        }

        internal int Count => count;

        // Includes zero, also for an empty input. Only the typed builder
        // computes the range. An edit or a byte view loses the proof.
        internal (int Min, int Max)? IntegerRange { get; private init; }

        // Device staging and worker kernels only read verified integer
        // columns. Copy the requested column once, with no framing bytes.
        internal int IntegerAt(int index)
        {
            if (shape.Port != "int" || index < 0 || index >= count)
                throw new InvalidDataException("Expected an integer cell.");
            int page = index / Rows;
            var bytes = page == pages.Count ? tail : pages[page].Data;
            return BinaryPrimitives.ReadInt32LittleEndian(bytes.Span[((index % Rows) * sizeof(int))..]);
        }

        internal int[] Integers(CancellationToken token)
        {
            var result = new int[count];
            CopyIntegers(result, token);
            return result;
        }

        internal void CopyIntegers(Span<int> result, CancellationToken token)
        {
            if (shape.Port != "int" || result.Length != count) throw new InvalidDataException("Expected an integer column.");
            int offset = 0;
            foreach (var page in pages)
            {
                token.ThrowIfCancellationRequested();
                Read(page.Data.Span, result);
            }
            Read(tail.Span, result);

            void Read(ReadOnlySpan<byte> bytes, Span<int> destination)
            {
                if (BitConverter.IsLittleEndian)
                {
                    var words = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, int>(bytes);
                    words.CopyTo(destination[offset..]);
                    offset += words.Length;
                }
                else for (int i = 0; i < bytes.Length; i += sizeof(int))
                    destination[offset++] = BinaryPrimitives.ReadInt32LittleEndian(bytes[i..]);
            }
        }

        // A checked constant or a raw nested cell has no page table yet.
        // Audit the complete column once before exposing any of its rows.
        internal static Snapshot Open(string port, object data, Action<long>? charge)
        {
            if (data is Snapshot known && known.shape.Port == port) return known;
            if (data is not byte[] bytes) throw new InvalidDataException("Expected a typed column.");
            var input = Scan(port, bytes, null, charge);
            return FromValidated(port, input.Data);
        }

        // Only the typed component boundary uses this builder. Fixed-width
        // pages are written once. A finished snapshot owns every page and
        // there is no route back to mutable storage, even on a short tail.
        internal sealed class Builder
        {
            private readonly FrozenShape shape;
            private readonly int width;
            private readonly ImmutableList<Page>.Builder pages = ImmutableList.CreateBuilder<Page>();
            private byte[]? tail;
            private int count, length = Header;
            private (int Min, int Max)? range;
            private bool finished;

            internal Builder(string port)
            {
                shape = FrozenShape.Scalar(port);
                if (port == "int") range = (0, 0);
                width = port is "text" or "bytes" or "lines" ? 0 : ValueCodec.Width(port);
            }

            internal void Add(object item)
            {
                if (finished) throw new InvalidOperationException("Column is closed.");
                if (shape.Port == "bytes" && item is Snapshot child)
                {
                    if (count >= FrozenCollectionLimits.MaxCount) throw new InvalidDataException("Inline column too large.");
                    length += Extent(child.Length, Limit - length);
                    pages.Add(new(default, child));
                }
                else
                {
                    int size = CheckItem(shape.Port, ref item, length, count + 1, null);
                    if (range is { } prior)
                        range = (Math.Min(prior.Min, (int)item), Math.Max(prior.Max, (int)item));
                    if (width == 0)
                    {
                        var data = new byte[size];
                        WriteItem(data, item);
                        pages.Add(new(data));
                    }
                    else
                    {
                        tail ??= new byte[width * Rows];
                        int row = count % Rows;
                        WriteItem(tail.AsSpan(row * width, size), item);
                        if (row == Rows - 1)
                        {
                            pages.Add(new(tail));
                            tail = null;
                        }
                    }
                    length += size;
                }
                count++;
            }

            internal Snapshot Finish()
            {
                if (finished) throw new InvalidOperationException("Column is closed.");
                finished = true;
                return new(shape, width, pages.ToImmutable(),
                    tail == null ? default : tail.AsMemory(0, count % Rows * width), count, length)
                    { IntegerRange = range };
            }
        }

        private static Snapshot FromValidated(string port, byte[] bytes)
        {
            int count = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(40));
            var shape = FrozenShape.Scalar(port);
            var pages = ImmutableList.CreateBuilder<Page>();
            int at = Header;
            // A variable cell is its own page. Updating a neighbouring string
            // must not copy a large payload. Fixed cells share 32-row pages.
            int width = port is "text" or "lines" or "bytes" ? 0 : ValueCodec.Width(port);
            if (width == 0)
            {
                for (int row = 0; row < count; row++)
                {
                    int start = at;
                    ValueCodec.Scan(bytes, ref at, shape);
                    pages.Add(new(bytes.AsMemory(start, at - start)));
                }
            }
            else
            {
                int size = width * Rows;
                while (bytes.Length - at >= size)
                {
                    pages.Add(new(bytes.AsMemory(at, size)));
                    at += size;
                }
            }
            var tail = at == bytes.Length ? default : bytes.AsMemory(at);
            return new(shape, width, pages.ToImmutable(), tail, count, bytes.Length);
        }

        internal object Apply(string port, string operation, object? y, object? z, Action<long>? charge)
        {
            // Quotas describe the canonical value, independent of storage sharing.
            Debit(charge, Length);
            if (port != shape.Port)
                throw new InvalidDataException("Expected an array of the requested scalar type.");
            if (operation == "ColumnCount") return count;
            if (operation is not ("ColumnAppend" or "ColumnSet" or "ColumnGet"))
                throw new InvalidDataException($"Unknown column operation '{operation}'.");
            if (operation == "ColumnAppend") return Edit(null, y!, charge);
            int index = (int)y!;
            if (index < 0 || index >= count) throw new ArgumentOutOfRangeException(nameof(index));
            if (operation == "ColumnSet") return Edit(index, z!, charge);
            int page = width == 0 ? index : index / Rows;
            var prior = page == pages.Count ? new Page(tail) : pages[page];
            if (width == 0)
            {
                Debit(charge, prior.Length - sizeof(int));
                if (prior.Child != null) return prior.Child;
                return ValueCodec.Read(prior.Data.Span, shape);
            }
            return ValueCodec.Read(prior.Data.Span.Slice((index % Rows) * width, width), shape);
        }

        private Snapshot Edit(int? position, object item, Action<long>? charge)
        {
            int index = position ?? count;
            int page = width == 0 ? index : index / Rows;
            var prior = page == pages.Count ? new Page(tail) : pages[page];
            bool append = !position.HasValue;
            int keep = append ? Length : Length - (width == 0 ? prior.Length : width);
            int next = count + (append ? 1 : 0);
            if (shape.Port == "bytes" && item is Snapshot child)
            {
                int extent = Extent(child.Length, Limit - keep);
                Debit(charge, child.Length);
                if (next > FrozenCollectionLimits.MaxCount) throw new InvalidDataException("Inline column too large.");
                Debit(charge, keep + extent);
                var cell = new Page(default, child);
                return new(shape, width, append ? pages.Add(cell) : pages.SetItem(page, cell), tail, next, keep + extent);
            }
            int size = CheckItem(shape.Port, ref item, keep, next, charge);
            Debit(charge, keep + size);
            var replacement = new byte[width == 0 ? size : prior.Length + (append ? width : 0)];
            if (width != 0) prior.Data.Span.CopyTo(replacement);
            int offset = width == 0 ? 0 : (index % Rows) * width;
            WriteItem(replacement.AsSpan(offset, size), item);

            if (page < pages.Count)
                return new(shape, width, pages.SetItem(page, new(replacement)), tail, next, keep + size);
            if (width == 0 || replacement.Length == Rows * width)
                return new(shape, width, pages.Add(new(replacement)), default, next, keep + size);
            return new(shape, width, pages, replacement, next, keep + size);
        }

        // A raw byte traversal may ask for many offsets in the same value.
        // Cache its contiguous view only on demand, never for a typed lookup.
        private byte[]? view;
        internal ReadOnlyMemory<byte> View() => LazyInitializer.EnsureInitialized(ref view, ToArray);

        // Each publication gets detached storage, even after a view was borrowed.
        internal byte[] ToArray()
        {
            var bytes = new byte[Length];
            // A directly authored plan can nest columns more deeply than
            // source records. Fill the final buffer iteratively in one pass.
            Stack<(Snapshot Value, int Offset)>? pending = null;
            Write(bytes, 0, ref pending);
            while (pending != null && pending.TryPop(out var child))
                child.Value.Write(bytes, child.Offset, ref pending);
            return bytes;
        }

        private void Write(byte[] bytes, int at, ref Stack<(Snapshot Value, int Offset)>? pending)
        {
            FrozenCollection.Magic.CopyTo(bytes.AsSpan(at));
            Convert.FromHexString(FrozenCollectionSchema.Array(shape).TypeId).CopyTo(bytes, at + 8);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(at + 40), count);
            at += Header;
            foreach (var page in pages)
            {
                if (page.Child is { } child)
                {
                    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(at), child.Length);
                    (pending ??= new()).Push((child, at + sizeof(int)));
                }
                else page.Data.Span.CopyTo(bytes.AsSpan(at));
                at += page.Length;
            }
            tail.Span.CopyTo(bytes.AsSpan(at));
        }
    }
}
