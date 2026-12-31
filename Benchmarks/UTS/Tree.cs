using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace Uts;

enum Tree { T1, T3 }
enum Engine { CSharp, MonadCil }

[InlineArray(20)]
struct State
{
    private byte first;
}

readonly struct Node(State hash, int depth)
{
    public readonly State Hash = hash;
    public readonly int Depth = depth;
    public int Draw => BinaryPrimitives.ReadInt32BigEndian(Hash[16..]) & int.MaxValue;
    public ulong Tag => BinaryPrimitives.ReadUInt64BigEndian(Hash);

    public static Node Root(Tree tree)
    {
        State seed = default, hash = default;
        BinaryPrimitives.WriteInt32BigEndian(seed[16..], tree == Tree.T1 ? 19 : 42);
        SHA1.HashData(seed, hash);
        return new(hash, 0);
    }

    public Node Child(int index)
    {
        Span<byte> input = stackalloc byte[24];
        ((ReadOnlySpan<byte>)Hash).CopyTo(input);
        BinaryPrimitives.WriteInt32BigEndian(input[20..], index);
        State hash = default;
        SHA1.HashData(input, hash);
        return new(hash, Depth + 1);
    }

    public static int InverseCdf(int draw) =>
        (int)Math.Floor(Math.Log(1 - draw / 2147483648.0) / Math.Log(0.8));

    public int Count(Tree tree, Engine engine)
    {
        int draw = Draw;
        if (tree == Tree.T1)
            return engine == Engine.MonadCil
                ? Branches.Fixed(Depth, draw, InverseCdf)
                : Depth < 10 ? Math.Min(100, InverseCdf(draw)) : 0;

        return engine == Engine.MonadCil
            ? Branches.Binomial(Depth, draw)
            : Depth == 0 ? 2000 : draw < 268167021 ? 8 : 0;
    }
}

readonly record struct Stats(int Nodes, int Leaves, int Depth, [property: JsonIgnore] ulong TagSum)
{
    public string Checksum => TagSum.ToString("x16");

    public Stats Add(Stats other) =>
        new(Nodes + other.Nodes, Leaves + other.Leaves, Math.Max(Depth, other.Depth),
            unchecked(TagSum + other.TagSum));

    public void Verify(Tree tree)
    {
        var expected = tree == Tree.T1
            ? new Stats(4130071, 3305118, 10, 0x1b0607dd20722ac1)
            : new Stats(4112897, 3599034, 1572, 0x30cc16e1abec82e3);
        if (this != expected)
            throw new InvalidDataException($"{tree}: {this}, expected {expected}");
    }
}
