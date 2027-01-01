// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

internal static partial class TypedChecks
{
    private static void TextSeriesCases(Action<string, EntryPackage, object[][]> check)
    {
        static EntryPackage Source(string source) => Package("namespace Sample; " + source, BrowserEntry);
        object[][] lengths = [[-1], [0], [1], [2], [15], [16], [17], [31], [32], [33], [64], [65],
            [127], [128], [257], [1025], [4097]];
        check("text-grow", Source("""
            public bytes main(int n) {
                var s = "";
                for (var i = 0; i < n; i++) { s = Concat(s, CodePoint(65 + i % 23)); }
                return Utf8(s);
            }
            """), lengths);
        check("text-front", Source("""
            public bytes main(int n) {
                var s = "";
                for (var i = 0; i < n; i++) { s = Concat(CodePoint(65536 + i % 37), s); }
                return Utf8(s);
            }
            """), lengths);
        check("text-width", Source("""
            public int main(int n) {
                var text = CodePoint(65536);
                for (var i = 0; i < n; i++) { text = Concat(text, text); }
                return Length(text) + CodePointCount(text);
            }
            """), [[0], [1], [5], [6], [15], [19], [20], [21], [2]]);
        check("text-middle", Source("""
            public int main(int n) {
                var s = "!";
                for (var i = 0; i < n; i++) {
                    var token = CodePoint(65536 + i % 37);
                    s = if (i % 2 == 0) { Concat(s, token) } else { Concat(FormatInt(i), s) };
                }
                var mid = CodePointCount(s) / 2;
                var part = CodePointRange(s, mid, mid + 1);
                return CodePointAt(part,0) + CodePointAt(s,mid) + Length(s) + CodePointCount(s);
            }
            """), lengths);
        check("text-slices", Source("""
            public bytes main(int n) {
                var left = "012345678901234567890123456789012";
                var right = Concat(CodePoint(128512), "abcdefghij");
                var s = Concat(Concat(left, right), Concat(right, left));
                var a = CodePointRange(s, 1, n);
                var b = CodePointRange(a, 1, CodePointCount(a));
                return Utf8(Concat(b, CodePointRange(s, n, CodePointCount(s))));
            }
            """), [[-1], [0], [1], [2], [15], [32], [33], [34], [44], [45], [55], [56], [88], [89], [int.MaxValue]]);
        check("text-equality", Source("""
            public int main(string s) {
                var prefix = "0123456789012345678901234567890123456789";
                var a = Concat(prefix, s);
                var b = Concat("0123456789", Concat("012345678901234567890123456789", s));
                if (a != b) { return -1; }
                return if (a == Concat(prefix, "x")) { 1 } else { 0 };
            }
            """), [[""], ["x"], ["y"], ["\0"], ["z\t\n\r"], ["\uD7FF\U00010000\U0010FFFF"], [new string('a', 4097)]]);
    }
}
