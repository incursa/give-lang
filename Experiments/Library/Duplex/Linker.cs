// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using static Monad.Library.WasmEncoding;

namespace Monad.Library.Duplex;

// Start empty or append to the standalone value emitter's own output.
// With no imports, existing function, type, table and global indices stay intact.
internal sealed class Linker
{
    internal const int PacketLimit = 18;
    internal const int RecordSize = 3 * sizeof(int);
    private readonly int textBase;
    private readonly List<byte> text = [];
    private readonly List<(byte Tag, byte[] Data)> sections = [];
    internal int Decoder { get; }
    internal int FirstFunction { get; }
    internal int FirstGlobal { get; }

    internal Linker(byte[]? image, byte[] manifest, int capacity)
    {
        if ((uint)capacity > Monad.Runtime.Library.MaxUnits / RecordSize)
            throw new InvalidDataException("Request batch exceeds the module's byte window.");
        textBase = Math.Max(PacketLimit, capacity * RecordSize);
        sections.Add((0, [9, .. "give.host"u8, .. manifest]));
        if (image == null)
        {
            // Match the decoder's fixed, unshared byte window. Start each
            // vector empty so both paths use the same scheduler sections.
            const byte pages = Monad.Runtime.Library.MaxUnits / 65536;
            sections.Add((1, [0]));
            sections.Add((3, [0]));
            sections.Add((5, [1, 1, pages, pages]));
            sections.Add((6, [0]));
            sections.Add((7, [0]));
            sections.Add((10, [0]));
            sections.Add((11, [0]));
            return;
        }
        using var input = new BinaryReader(new MemoryStream(image));
        if (input.ReadUInt32() != 0x6d736100 || input.ReadUInt32() != 1)
            throw new InvalidDataException("Expected a Wasm module.");
        while (input.BaseStream.Position < image.Length)
        {
            byte tag = input.ReadByte();
            if (tag == 2) throw new InvalidDataException("Expected a closed value module.");
            sections.Add((tag, input.ReadBytes(input.Read7BitEncodedInt())));
        }
        FirstFunction = Count(3);
        FirstGlobal = Count(6);
        using var exports = Reader(7);
        if (exports.Read7BitEncodedInt() != 2 || exports.ReadString() != "memory" ||
            exports.ReadByte() != 2 || exports.Read7BitEncodedInt() != 0 ||
            exports.ReadString() != "run" || exports.ReadByte() != 0)
            throw new InvalidDataException("Unexpected response module exports.");
        Decoder = exports.Read7BitEncodedInt();
    }

    private BinaryReader Reader(byte tag) => new(new MemoryStream(sections.Single(s => s.Tag == tag).Data));
    private int Count(byte tag)
    {
        using var reader = Reader(tag);
        return reader.Read7BitEncodedInt();
    }

    // The standalone decoder reads the packet at offset zero, keeps its
    // values on the GC heap and uses only passive data segments.
    internal (int Offset, int Length) AddText(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        int offset = textBase + text.Count;
        if (bytes.Length > Monad.Runtime.Library.MaxUnits - offset)
            throw new InvalidDataException("Console literals exceed the module's byte window.");
        text.AddRange(bytes);
        return (offset, bytes.Length);
    }

    internal byte[] Finish(int globals, List<byte> bodies)
    {
        List<byte> output = [0, 97, 115, 109, 1, 0, 0, 0];
        int signature = Count(1);
        foreach (var (tag, bytes) in sections)
        {
            List<byte> payload = [];
            if (tag == 7)
            {
                // Keep the original pure decoder private to the scheduler.
                payload.Add(3);
                Export("memory", 2, 0);
                Export("start", 0, FirstFunction + 1);
                Export("complete", 0, FirstFunction + 2);
            }
            else if (tag is 11 or 12 && text.Count != 0)
            {
                using var reader = Reader(tag);
                Leb(payload, reader.Read7BitEncodedInt() + 1);
                payload.AddRange(reader.ReadBytes(bytes.Length));
                if (tag == 11)
                {
                    payload.AddRange([0, 0x41]); // active segment, memory 0
                    Leb(payload, textBase, true);
                    payload.Add(0x0b);
                    Leb(payload, text.Count);
                    payload.AddRange(text);
                }
            }
            else if (tag is 1 or 3 or 6 or 10)
            {
                using var reader = Reader(tag);
                int n = reader.Read7BitEncodedInt();
                Leb(payload, n + (tag switch { 1 => 2, 6 => globals, _ => 3 }));
                payload.AddRange(reader.ReadBytes(bytes.Length));
                switch (tag)
                {
                    case 1:
                        // Both entry points and the pump return state and value.
                        foreach (int parameters in new[] { 0, 3 })
                        {
                            payload.Add(0x60);
                            Leb(payload, parameters);
                            payload.AddRange(Enumerable.Repeat((byte)0x7f, parameters));
                            payload.AddRange([2, 0x7f, 0x7f]);
                        }
                        break;
                    case 3:
                        Leb(payload, signature); Leb(payload, signature); Leb(payload, signature + 1);
                        break;
                    case 6:
                        for (int i = 0; i < globals; i++) payload.AddRange([0x7f, 1, 0x41, 0, 0x0b]);
                        break;
                    case 10: payload.AddRange(bodies); break;
                }
            }
            else payload.AddRange(bytes);
            output.Add(tag); Leb(output, payload.Count); output.AddRange(payload);

            void Export(string name, byte kind, int index)
            {
                Leb(payload, name.Length);
                payload.AddRange(Encoding.ASCII.GetBytes(name));
                payload.Add(kind); Leb(payload, index);
            }
        }
        return [.. output];
    }
}
