// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.Computation.Frozen;

internal static partial class TypedChecks
{
    private static void ByteSeriesCases(Action<string, EntryPackage, object[][]> check)
    {
        static EntryPackage Source(string source) => Package("namespace Sample; " + source, BrowserEntry);
        object[][] lengths = [[-1], [0], [1], [2], [31], [32], [33], [63], [64], [65], [127], [128],
            [257], [1023], [2048], [4097]];
        check("packet-append", Source("""
            public bytes main(int n) {
                var code = Utf8("");
                for (var i = 0; i < n; i++) { code = ConcatBytes(code, Byte(i % 251)); }
                return code;
            }
            """), lengths);
        check("packet-prepend", Source("""
            public bytes main(int n) {
                var code = Utf8("");
                for (var i = 0; i < n; i++) { code = ConcatBytes(Byte(i % 251), code); }
                return code;
            }
            """), lengths);
        check("packet-both", Source("""
            public bytes main(int n) {
                var code = Byte(33);
                for (var i = 0; i < n; i++) {
                    var item = Byte(i % 251);
                    code = if (i % 2 == 0) { ConcatBytes(item, code) } else { ConcatBytes(code, item) };
                }
                var prior = code;
                var at = ByteCount(code) / 2;
                var edited = ReplaceByte(prior, at, 128);
                var left = Retain(Slice(edited, 0, at));
                return ConcatBytes(ConcatBytes(left, Byte(ByteAt(prior, at))), Retain(Slice(edited, at, 1)));
            }
            """), lengths);

        object[][] data = new[] { 0, 1, 2, 9, 31, 32, 33, 65, 256, 511, 2049, 65535 }
            .Select(n => new object[] { Enumerable.Range(0, n).Select(i => (byte)(i * 37)).ToArray() }).ToArray();
        check("packet-edits", Source("""
            public bytes main(bytes original) {
                var copy = original;
                for (var i = 0; i < 73; i++) {
                    var index = (i * 119) % ByteCount(original);
                    copy = ReplaceByte(copy, index, (ByteAt(copy, index) + i) % 256);
                }
                return ConcatBytes(original, copy);
            }
            """), data);
        check("packet-slice", Source("""
            public bytes main(bytes original) {
                var a = ConcatBytes(original, Byte(3));
                var b = ConcatBytes(Byte(7), original);
                var merged = ConcatBytes(a, b);
                var selected = Retain(Slice(Slice(merged, 1, ByteCount(merged)-1), 0, ByteCount(original)));
                return ConcatBytes(selected, Retain(Slice(merged, ByteCount(a), ByteCount(b))));
            }
            """), data);
        check("packet-index", Source("""
            public int main(int n) {
                var text = Utf8("abcdefghijklmnopqrs");
                var data = ConcatBytes(ConcatBytes(text, text), ConcatBytes(text, text));
                return ByteAt(data, n);
            }
            """), [[-1], [0], [18], [19], [37], [38], [75], [76], [int.MaxValue]]);
        check("packet-replace", Source("""
            public bytes main(int n) {
                var text = Utf8("abcdefghijklmnopqrs");
                var data = ConcatBytes(ConcatBytes(text, text), ConcatBytes(text, text));
                return ReplaceByte(data, n, if (n < 0) { -1 } else { n * 4 });
            }
            """), [[-1], [0], [18], [19], [37], [38], [63], [64], [75], [76]]);
        check("packet-framing", Source("""
            public bytes main(bytes data) {
                var code = ConcatBytes(ConcatBytes(Byte(0),data),Byte(255));
                return Unbase64(Base64(code));
            }
            """), data);
        check("packet-snapshot", Source("""
            public bytes main(bytes data) {
                var code = ConcatBytes(ConcatBytes(data,Byte(42)),data);
                var items = Append(bytes[](),code);
                var next = Append(items, ReplaceByte(code, ByteCount(data), 7));
                return ConcatBytes(items[0], next[1]);
            }
            """), data);
        check("packet-wide", Source("""
            public bytes main(int n) {
                var value = ((long)n << 32) | 250L;
                var prefix = Utf8($"prefix of a packet with a long field = {value}");
                return ConcatBytes(prefix, Byte((int)(value & 255L)));
            }
            """), [[int.MinValue], [-1], [0], [1], [int.MaxValue]]);
        check("packet-utf8-split", Source("""
            public bytes main(bytes tail) {
                var first = ConcatBytes(Utf8("012345678901234567890123456789012"), Byte(240));
                var text = DecodeUtf8(ConcatBytes(first, tail));
                return Utf8(text);
            }
            """), [[new byte[] { 0x90, 0x80, 0x80 }], [new byte[] { 0x9f, 0x8e, 0xb8, 0x61 }],
                [new byte[] { 0x80, 0x80, 0x80 }], [new byte[] { 0x9f, 0x8e }], [Array.Empty<byte>()]]);
        check("packet-rotate", Source("""
            public bytes main(bytes buffer) {
                var copy = ConcatBytes(Byte(42), buffer);
                var n = ByteCount(copy);
                for (var i = 0; i < 137; i++) {
                    var pivot = (i * 179 + ByteAt(copy, n - 1)) % n;
                    var a = Retain(Slice(copy, 0, pivot));
                    var b = Retain(Slice(copy, pivot, n - pivot));
                    var next = ConcatBytes(b, a);
                    copy = ReplaceByte(next, pivot, (ByteAt(copy, 0) + i) % 256);
                }
                return ConcatBytes(copy, buffer);
            }
            """), data);
        check("packet-double", Source("""
            public bytes main(int n) {
                var code = Byte(171);
                for (var i = 0; i < n; i++) { code = ConcatBytes(code, code); }
                return code;
            }
            """), [[0], [1], [5], [6], [10], [16], [21], [23], [7]]);

        // A column can arrive as two disjoint slices of a byte argument.
        // Its decoder must still check later cells, even for a count.
        var empty = OwnedColumn.Empty("int");
        var one = OwnedColumn.Append("int", empty, 37);
        var many = one;
        for (int i = 1; i <= 34; i++) many = OwnedColumn.Append("int", many, -i);
        var packed = Plan.Create([
            new(1, Form.Argument, "Parameter", "bytes", [], [], [], Literal: 0),
            new(2, Form.Constant, "Const", "int", [], [], [], Literal: 0),
            new(3, Form.Constant, "Const", "int", [], [], [], Literal: 22),
            new(4, Form.Apply, "ByteCount", "int", [1], [], []),
            new(5, Form.Apply, "Sub", "int", [4, 3], [], []),
            new(6, Form.Apply, "Slice", "view", [1, 2, 3], [], []),
            new(7, Form.Apply, "Slice", "view", [1, 3, 5], [], []),
            new(8, Form.Apply, "Retain", "bytes", [6], [], []),
            new(9, Form.Apply, "Retain", "bytes", [7], [], []),
            new(10, Form.Apply, "ConcatBytes", "bytes", [8, 9], [], []),
            new(11, Form.Apply, "ColumnCount.int", "int", [10], [], [])
        ], 11);
        check("packet-column", new([new(BrowserEntry, packed)], [BrowserEntry]),
            [[empty], [one], [many], [many[..^1]], [new byte[1]], [OwnedColumn.Empty("bytes")]]);
    }
}
