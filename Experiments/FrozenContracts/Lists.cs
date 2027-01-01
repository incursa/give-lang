// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using FrozenOwnership;

namespace FrozenContracts;

/// <summary>A narrow projection, never the original writer masquerading as
/// a read-only interface. Observes later edits until the owner freezes.</summary>
public sealed class ReadList
{
    private readonly Func<int, int> at;
    public int Count { get; }
    internal ReadList(int count, Func<int, int> at) => (Count, this.at) = (count, at);
    public int At(int index) => at(index);
}

/// <summary>One particular mutable list relinquished its write capability.</summary>
public sealed class FrozenList
{
    public ReadList Read { get; }
    private FrozenList(ReadList read) => Read = read;

    public sealed class Writable
    {
        private readonly Lock gate = new();
        private int[]? storage;
        public ReadList Read { get; }

        public Writable(params int[] values)
        {
            if (values.Length > Family.MaxLength) throw new InvalidDataException("List too long.");
            var data = (int[])values.Clone();
            storage = data;
            Read = new(data.Length, index => data[index]);
        }

        private int[] Live => storage ?? throw new ObjectDisposedException(nameof(Writable));

        public void Set(int index, int value)
        {
            lock (gate) Live[index] = value;
        }

        public FrozenList Freeze()
        {
            lock (gate)
            {
                _ = Live;
                storage = null;
                return new FrozenList(Read);
            }
        }
    }
}

/// <summary>Every instance is immutable by construction. Its only storage
/// comes from the previous study's checked family and ownership transition.</summary>
public sealed class ImmutableSeries
{
    private const string Name = "Example.Series";
    private static readonly Family Types = new(new Definition(Name, "int", [new("Item", Body.At)]));
    public ReadList Read { get; }

    public ImmutableSeries(params int[] values)
    {
        var series = Frozen.Draft.CopyIn(Types, Name, values).Freeze();
        Read = new(values.Length, index => (int)series.Invoke("Item", index));
    }
}
