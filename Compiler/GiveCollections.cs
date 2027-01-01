// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

/// <summary>Independent guarantees for a Give collection value. None of these
/// grants permission to mutate storage. Lookup always needs an explicit key contract.</summary>
[Flags]
public enum CollectionAccess
{
    None = 0, Iterate = 1, Count = 2, Replay = 4, Index = 8, Slice = 16,
    Lookup = 32, Retain = 64, UpdateCopy = 128
}

public enum CollectionStorage { Owned, Borrowed, Cursor }

/// <summary>Available operations at an expression, before deployment selection.
/// An owned input may feed a streaming adapter. Its cursor has a separate contract.</summary>
public sealed record GiveCollection(TextKind Element, CollectionStorage Storage, CollectionAccess Access)
{
    public bool Supports(CollectionAccess needed) => (Access & needed) == needed;

    private const CollectionAccess sequence = CollectionAccess.Iterate;
    private const CollectionAccess stored = sequence | CollectionAccess.Count | CollectionAccess.Replay;
    private const CollectionAccess octets = stored | CollectionAccess.Index | CollectionAccess.Slice;

    private static readonly GiveCollection bytes = new(TextKind.Int, CollectionStorage.Owned,
        octets | CollectionAccess.UpdateCopy);
    private static readonly GiveCollection view = new(TextKind.Int, CollectionStorage.Borrowed,
        octets | CollectionAccess.Retain);
    // Both indexing and traversal use Unicode scalars. Length still counts
    // UTF-16 units and a scalar count can require a complete traversal.
    private static readonly GiveCollection text = new(TextKind.Char, CollectionStorage.Owned,
        stored | CollectionAccess.Index | CollectionAccess.Slice);
    private static readonly GiveCollection lines = new(TextKind.Text, CollectionStorage.Owned, stored);
    private static readonly GiveCollection ints = new(TextKind.Int, CollectionStorage.Cursor, sequence);
    private static readonly GiveCollection longs = new(TextKind.Long, CollectionStorage.Cursor, sequence);
    private static readonly GiveCollection slices = new(TextKind.View, CollectionStorage.Cursor, sequence);

    // Indexed results and histograms are publication formats, not source collections.
    public static GiveCollection? Describe(TextKind? source) => source switch
    {
        TextKind.Bytes => bytes,
        TextKind.View => view,
        TextKind.Text => text,
        TextKind.Lines => lines,
        TextKind.Ints => ints,
        TextKind.Longs => longs,
        TextKind.Slices => slices,
        _ => null
    };

    internal static bool ByteAccess(TextKind? source, CollectionAccess required) =>
        source is TextKind.Bytes or TextKind.View && Describe(source)!.Supports(required);
}
