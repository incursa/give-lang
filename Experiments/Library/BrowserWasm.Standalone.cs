// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Text;
using Monad.Computation;
using static Monad.Library.WasmEncoding;

namespace Monad.Library;

public static partial class BrowserWasm
{
    /// <summary>Compile a pure single-input entry with its value operations
    /// inside Wasm. An optional diagnostic entry shares the same code and
    /// constants. The module requires Wasm GC and exception handling.</summary>
    public static byte[] EmitStandalone(EntryPackage package, string entry, string? errorOffset = null) =>
        EmitStandalone(package, entry, errorOffset, null);

    /// <summary>Also expose an optional text-to-bytes diagnostic entry.</summary>
    public static byte[] EmitStandalone(EntryPackage package, string entry, string? errorOffset, string? diagnosticBytes) =>
        EmitStandalone(package, entry, errorOffset, diagnosticBytes, limitFrames: true);

    internal static byte[] EmitStandalone(EntryPackage package, string entry, string? errorOffset,
        string? diagnosticBytes, bool limitFrames)
    {
        var root = CheckEntry(package, entry, allowScalar: true);
        if (root.Inputs is not ["text" or "bytes" or "int"] || root.Output is not ("bytes" or "int"))
            throw Unsupported("standalone entries require one text, bytes or int input and a bytes or int result");
        var diagnostic = errorOffset == null ? null : CheckEntry(package, errorOffset, allowScalar: true);
        if (diagnostic != null && (root.Inputs[0] != "text" || root.Output != "bytes" ||
            diagnostic.Inputs is not ["text"] || diagnostic.Output != "int"))
            throw Unsupported("expected a text-to-bytes compiler and a text-to-int diagnostic");
        var details = diagnosticBytes == null ? null : CheckEntry(package, diagnosticBytes, allowScalar: true);
        if (details != null && (diagnostic == null || details.Inputs is not ["text"] || details.Output != "bytes"))
            throw Unsupported("diagnostics require an offset entry and a text-to-bytes diagnostic");
        return new Writer(true) { LimitFrames = limitFrames }.Build(root, diagnostic, package.Library, details);
    }

    private sealed partial class Writer
    {
        // Keep all value storage in private garbage-collected arrays and
        // structs. Only the caller's byte window lives in linear memory.
        private const byte Cells = 0, Octets = 1, Scalars = 2, Word = 3, Product = 4,
            Capture = 5, Column = 6, WideWord = 7;
        private bool usesWide, usesPieces;
        private byte ByteNode => usesWide ? (byte)8 : (byte)7;
        private byte ByteWindow => (byte)(ByteNode + 1);
        private int GcTypes => ByteNode + (usesPieces ? 2 : 0);
        private const int Limit = Monad.Runtime.Library.MaxUnits;
        private const int MaxTextBytes = 3 * Limit;
        private const byte Frames = 0, Depth = 1;
        internal bool LimitFrames { get; init; } = true;
        private const int BatchDepth = 128;
        private readonly List<byte[]> data = [];
        private readonly Dictionary<string, int> segments = new(StringComparer.Ordinal);
        private readonly List<byte> locals = [];
        private int parameters;

        private void Minimum(int a, int b)
        {
            Get(a); Get(b); Get(a); Get(b); Op(0x49, 0x1b);
        }

        private byte[] StandaloneModule(EntrySummary root, EntrySummary? diagnostic, EntrySummary? details)
        {
            int slotType = Signature("r", "r"), runType = Signature("i", "ii");
            int failed = Signature("i", ""), suspended = Signature("r", "");
            var entry = EntryBody(root, diagnostic != null);
            (List<byte> Code, List<(int At, int Index)> Calls)? offset = diagnostic == null ? null : EntryBody(diagnostic, true);
            (List<byte> Code, List<(int At, int Index)> Calls)? report = details == null ? null : EntryBody(details, true);
            // Bind each requested primitive to a local Wasm body. Building
            // one body can demand other helpers. No import section is emitted.
            List<(List<byte> Code, List<(int At, int Index)> Calls)> runtime = [];
            for (int i = 0; i < imports.Count; i++)
            {
                var (name, binding) = imports.ElementAt(i);
                var signature = signatures.Single(pair => pair.Value == binding.Type).Key;
                StartFunction(signature.IndexOf(':'));
                if (name == "sourceUtf8") DecodeUtf8(source: true);
                else Intrinsic(name);
                runtime.Add((EndFunction(), calls));
            }

            List<byte> image = [0, 0x61, 0x73, 0x6d, 1, 0, 0, 0];
            void Section(byte id, List<byte> content)
            {
                image.Add(id); Leb(image, content.Count); image.AddRange(content);
            }
            List<byte> types = [];
            Leb(types, GcTypes + signatures.Count);
            types.AddRange([
                0x5e, Ref, 1, 0x5e, 0x78, 1, 0x5e, Int, 1, // cells, packed bytes, scalar text
                0x5f, 1, Int, 0,                            // word
                0x5f, 1, Ref, 0,                            // product cells
                0x5f, 3, Ref, 1, Int, 1, Int, 0,            // owner/value, target, slot
                0x5f, 4, Int, 0, Int, 0, Ref, 0, Int, 0     // column port, byte length, pages, count
            ]);
            if (usesWide) types.AddRange([0x5f, 1, I64, 0]);
            if (usesPieces) types.AddRange([
                0x5f, 4, Int, 0, Int, 0, Ref, 0, Ref, 0, // length, height, left, right
                0x5f, 3, Int, 0, Int, 0, Ref, 0           // length, offset, byte array
            ]);
            foreach (string signature in signatures.Keys)
            {
                types.Add(0x60);
                foreach (string list in signature.Split(':'))
                {
                    Leb(types, list.Length);
                    foreach (char port in list) types.Add(port == 'r' ? Ref : Int);
                }
            }
            Section(1, types);
            List<byte> declarations = [], bodies = [], table = [1, 0x70, 1];
            List<byte> elements = [1, 0, 0x41, 0, 11];
            int main = runtime.Count + functions.Count;
            int count = main + (offset == null ? 1 : report == null ? 2 : 3);
            Leb(declarations, count); Leb(bodies, count); Leb(elements, tableSlots.Count);
            foreach (int target in tableSlots) Leb(elements, runtime.Count + target);
            foreach (var binding in imports.Values) Leb(declarations, binding.Type);
            foreach (var (body, fixups) in runtime) Body(bodies, body, fixups);
            foreach (var (body, fixups) in functions)
            {
                Leb(declarations, slotType);
                Body(bodies, body, fixups);
            }
            void Wrapper((List<byte> Code, List<(int At, int Index)> Calls) wrapper)
            {
                Leb(declarations, runType);
                Body(bodies, wrapper.Code, wrapper.Calls);
            }
            Wrapper(entry);
            if (offset is { } other) Wrapper(other);
            if (report is { } message) Wrapper(message);
            Section(3, declarations);
            Leb(table, tableSlots.Count); Leb(table, tableSlots.Count);
            Section(4, table);
            byte pages = (byte)((root.Inputs[0] == "text" ? MaxTextBytes : Limit) / 65536);
            // A compiler starts with enough room for any emitted program.
            // Only its source window grows. Ordinary value modules stay fixed.
            if (diagnostic != null) Section(5, [1, 0, Limit / 65536]);
            else Section(5, [1, 1, pages, pages]);
            List<byte> tags = [2, 0];
            Leb(tags, failed); tags.Add(0); Leb(tags, suspended);
            Section(13, tags);
            List<byte> globals = [2];
            for (int i = 0; i < 2; i++) globals.AddRange([Int, 1, 0x41, 0, 11]);
            Section(6, globals);
            List<byte> exports = [(byte)(1 + count - main)];
            void Export(string name, byte kind, int index)
            {
                Leb(exports, name.Length); exports.AddRange(Encoding.ASCII.GetBytes(name));
                exports.Add(kind); Leb(exports, index);
            }
            Export("memory", 2, 0);
            Export("run", 0, main);
            if (offset != null) Export("errorOffset", 0, main + 1);
            if (report != null) Export("diagnostic", 0, main + 2);
            Section(7, exports);
            Section(9, elements);
            List<byte> segmentsCount = [];
            Leb(segmentsCount, data.Count);
            Section(12, segmentsCount);
            Section(10, bodies);
            List<byte> constants = [.. segmentsCount];
            foreach (var segment in data)
            {
                constants.Add(1); Leb(constants, segment.Length); constants.AddRange(segment);
            }
            Section(11, constants);
            return [.. image];
        }

        private (List<byte> Code, List<(int At, int Index)> Calls) EntryBody(EntrySummary entry, bool source)
        {
            StartFunction(1);
            int frame = Local(Ref), output = Local(Ref);
            // Branch to the outer block with the Give failure code. The
            // success path returns before that block can be reached.
            Op(2, Int, 0x1f, 0x40, 1, 0, 0, 0);
            foreach (byte global in new[] { Frames, Depth })
            {
                Number(0); PutGlobal(global);
            }
            Frame(entry.Name); Tee(frame); Number(1);
            if (source)
            {
                Get(0); Host("sourceUtf8", "i");
            }
            else if (entry.Inputs[0] == "int") { Get(0); Box(); }
            else
            {
                Get(0); Number(entry.Inputs[0] == "text" ? MaxTextBytes : Limit); Op(0x4b); FailIf(5);
                Get(0); NewArray(Octets);
                int input = Save(Ref);
                Each(0, i =>
                {
                    As(input, Octets); Get(i); Get(i); Op(0x2d, 0, 0); ArraySet(Octets);
                });
                Get(input);
                if (entry.Inputs[0] == "text") Host("DecodeUtf8", "r");
            }
            Host("write", "rir", "");
            Get(frame); Number(methods[entry.Name].Result); Number(entry.Plan.Result); Struct(Capture);
            Host("resolve", "r");
            if (entry.Output == "bytes")
            {
                Host("raw", "r"); Tee(output); Cast(Octets); Op(0xfb, 15);
                int n = Save();
                // No writes until all checks, including column encoding,
                // have succeeded. All bytes are private before publication.
                Each(n, i => { Get(i); Element(output, i, Octets); Op(0x3a, 0, 0); });
                Number(0); Get(n);
            }
            else { Set(output); Number(0); Get(output); Unbox(); }
            Op(0x0f); End(); Op(0); End(); Number(0);
            return (EndFunction(), calls);
        }

        private void StartFunction(int count)
        {
            parameters = count;
            locals.Clear();
            code = []; calls = [];
        }

        private List<byte> EndFunction()
        {
            End();
            List<byte> prefix = [];
            Leb(prefix, locals.Count);
            foreach (byte type in locals) prefix.AddRange([1, type]);
            for (int i = 0; i < calls.Count; i++) calls[i] = (calls[i].At + prefix.Count, calls[i].Index);
            prefix.AddRange(code);
            return prefix;
        }

        private int Local(byte type = Int) { locals.Add(type); return parameters + locals.Count - 1; }
        private int Save(byte type = Int) { int id = Local(type); Set(id); return id; }
        private void Op(params byte[] instructions) => code.AddRange(instructions);
        private void Global(byte i) => Op(0x23, i);
        private void PutGlobal(byte i) => Op(0x24, i);
        private void Null() => Op(0xd0, Ref);
        private void Cast(byte type) => Op(0xfb, 22, type);
        private void As(int id, byte type) { Get(id); Cast(type); }
        private void Test(int id, byte type) { Get(id); Op(0xfb, 20, type); }
        private void Struct(byte type) => Op(0xfb, 0, type);
        private void Field(int id, byte type, byte index) { As(id, type); Op(0xfb, 2, type, index); }
        private void NewArray(byte type) => Op(0xfb, 7, type);
        private void ArraySet(byte type) => Op(0xfb, 14, type);
        private void ArrayGet(byte type) => Op(0xfb, type == Octets ? (byte)13 : (byte)11, type);
        private void Element(int array, int index, byte type) { As(array, type); Get(index); ArrayGet(type); }
        private void ArrayCopy(byte type) => Op(0xfb, 17, type, type);
        private void Length(int array, byte type) { As(array, type); Op(0xfb, 15); }
        private void Add(int n) { Number(n); Op(0x6a); }
        private void Increment(int id, int n = 1) { Get(id); Add(n); Set(id); }
        private void Value(int id) { Get(id); Unbox(); }
        private void Each(int count, Action<int> body)
        {
            int i = Local();
            Number(0); Set(i);
            Op(2, 0x40, 3, 0x40);
            Get(i); Get(count); Op(0x4f, 0x0d, 1);
            body(i);
            Increment(i);
            Op(0x0c, 0); End(); End();
        }

        private void Data(byte type, byte[] content)
        {
            string key = Convert.ToBase64String(content);
            if (!segments.TryGetValue(key, out int index))
            {
                segments.Add(key, index = data.Count);
                data.Add(content);
            }
            Number(0); Number(type == Octets ? content.Length : content.Length / 4);
            Op(0xfb, 9, type); Leb(code, index);
        }

        private void TextLiteral(string value)
        {
            var scalars = value.EnumerateRunes().Select(r => r.Value).Prepend(value.Length).ToArray();
            var buffer = new byte[4 * scalars.Length];
            for (int i = 0; i < scalars.Length; i++)
                BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(i * 4), scalars[i]);
            Data(Scalars, buffer);
        }
    }
}
