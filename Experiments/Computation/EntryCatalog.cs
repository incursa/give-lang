// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;

namespace Monad.Computation;

/// <summary>Independent pure request families. The validated byte snapshots
/// are private. Restore one family's execution plans on first use only.</summary>
public sealed class EntryCatalog
{
    private static ReadOnlySpan<byte> Magic => "give.catalog.v1\n"u8;
    private readonly Dictionary<string, Lazy<EntryPackage>> routes = new(StringComparer.Ordinal);
    public IEnumerable<string> Entries => routes.Keys;
    public EntryPackage Load(string route) => routes.TryGetValue(route, out var package)
        ? package.Value : throw new InvalidDataException($"Unknown catalog entry '{route}'.");

    private sealed class Check
    {
        private readonly HashSet<string> names = new(StringComparer.Ordinal);
        public void Add(EntryPackage segment)
        {
            if (segment == null) throw new InvalidDataException("Missing catalog segment.");
            if (segment.RecordResults.Count != 0)
                throw new InvalidDataException("Catalog segments cannot publish record results.");
            if (segment.Library != null || segment.Definitions.Any(p =>
                    !names.Add(p.Name) || p.Plan.Steps.Any(s => s.Activity.Name.StartsWith("host.", StringComparison.Ordinal))))
                throw new InvalidDataException("Catalog requires disjoint pure definitions without scalar libraries.");
        }
    }

    public static void Write(IEnumerable<EntryPackage> segments, Stream destination)
    {
        // Stage before touching stdout. A rejected final component must
        // never leave a syntactically complete prefix in the caller's file.
        using var stage = new FileStream(Path.GetTempFileName(), FileMode.Open, FileAccess.ReadWrite,
            FileShare.None, 65536, FileOptions.DeleteOnClose);
        using var writer = new BinaryWriter(stage, Encoding.UTF8, true);
        writer.Write(Magic);
        writer.Write(0);
        var check = new Check();
        int count = 0;
        foreach (var package in segments)
        {
            count = checked(count + 1);
            check.Add(package);
            var bytes = package.Write();
            writer.Write(bytes.Length);
            writer.Write(SHA256.HashData(bytes));
            writer.Write(bytes);
        }
        if (count == 0) throw new InvalidDataException("Empty catalog.");
        stage.Position = Magic.Length;
        writer.Write(count);
        writer.Flush();
        stage.Position = 0;
        stage.CopyTo(destination);
    }

    public static EntryCatalog Read(Stream stream)
    {
        if (!stream.CanSeek) throw new InvalidDataException("Expected a seekable catalog stream.");
        using var reader = new BinaryReader(stream, Encoding.UTF8, true);
        if (!reader.ReadBytes(Magic.Length).AsSpan().SequenceEqual(Magic))
            throw new InvalidDataException("Unsupported catalog.");
        int count = ReadWord();
        // Each segment needs a length, a digest and at least one payload byte.
        if (count < 1 || count > (stream.Length - stream.Position) / 37)
            throw new InvalidDataException("Invalid catalog segment count.");
        var catalog = new EntryCatalog();
        var check = new Check();
        for (int i = 0; i < count; ++i)
        {
            int size = ReadWord();
            if (size < 1 || size > EntryPackage.MaxBytes || (long)size + 32 > stream.Length - stream.Position)
                throw new InvalidDataException("Invalid catalog segment size.");
            var hash = reader.ReadBytes(32);
            var bytes = reader.ReadBytes(size);
            if (bytes.Length != size || !hash.AsSpan().SequenceEqual(SHA256.HashData(bytes)))
                throw new InvalidDataException($"Changed catalog segment {i}.");
            var package = EntryPackage.Read(bytes);
            check.Add(package);
            var lazy = new Lazy<EntryPackage>(() => EntryPackage.Read(bytes));
            foreach (var name in package.Exports) catalog.routes.Add(name, lazy);
        }
        if (stream.Position != stream.Length) throw new InvalidDataException("Trailing catalog data.");
        return catalog;

        int ReadWord()
        {
            try { return reader.ReadInt32(); }
            catch (EndOfStreamException error) { throw new InvalidDataException("Truncated catalog header.", error); }
        }
    }
}
