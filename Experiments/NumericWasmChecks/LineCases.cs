// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.Library;

internal static partial class TypedChecks
{
    private static void LineCases(Action<string, EntryPackage, object[][]> check)
    {
        static EntryPackage Source(string code) => Package("namespace Sample; " + code, BrowserEntry);
        var many = string.Join('\n', Enumerable.Range(0, 1025).Select(i => $"row{(i * 11) % 103}"));
        object[][] texts = [[""], ["\r"], ["\n\n"], ["\r\n"], ["a\nb\r\nc\rd\r"], ["a\r\r\n\nb"],
            ["\t \n \u2009\u3000x\uFEFF \r\n\u0085"], ["\nq\np\nq\n\nr\np\n"],
            ["\uE000\n\U00010000\n\uD7FF\n\U0010FFFF\n\uffff\n\U00010000"],
            ["Á\nA\u0301\ná\nA\nA\0\nA\n\0\n\U0001f3b8"], [many]];
        foreach (string op in new[] { "TrimLines", "Reverse", "NonEmpty", "Distinct", "Sort" })
            check("lines-" + op, Source("public bytes main(string s){return Utf8(JoinLines(" + op + "(SplitLines(s))));}"), texts);
        check("lines-join", Source("public bytes main(string s){return Utf8(JoinLines(SplitLines(s)));}"), texts);
        check("lines-count", Source("public int main(string s){return Count(SplitLines(s));}"),
            [.. texts, [new string('\n', 65535)], [new string('\n', 65536)]]);
        check("lines-append", Source("""
            private const lines Invited = NonEmpty(TrimLines(SplitLines("Jo\n Ana \n\nÉva")));
            public bytes main(string s) {
                var names = AppendLines(Invited, NonEmpty(TrimLines(SplitLines(s))));
                return Utf8(JoinLines(Distinct(names)));
            }
            """), [.. texts, ["Ana\nNew\nJo\nÉva\nNew"]]);
        check("lines-sort-alias", Source("""
            public bytes main(string s) {
                var original = SplitLines(s);
                var sorted = Reverse(Sort(original));
                return Utf8(JoinLines(AppendLines(sorted, original)));
            }
            """), [.. texts, [new string('\n', 32767)], [new string('\n', 32768)]]);
        check("lines-join-limit", Source("""
            public int main(string s) {
                return Length(JoinLines(AppendLines(SplitLines(s), SplitLines(""))));
            }
            """), texts);
        check("lines-size", Source("""
            public int main(string s) {
                return Count(AppendLines(SplitLines(s), SplitLines("abc")));
            }
            """), texts);
        check("lines-column-limit", Source("""
            public int main(string s) {
                var rows = Append(lines[](), SplitLines(s));
                return Count(rows[0]);
            }
            """), texts);
        check("lines-default", Source("""
            public int main(int n) {
                var result = Attempt(SplitLines(CodePoint(n)));
                return Count(result.value) + result.error;
            }
            """), [[0], [10], [13], [0x10000], [-1], [0xd800]]);
        check("lines-array", Source("""
            public bytes main(string s) {
                var original = Append(lines[](), SplitLines(s));
                var edited = ReplaceAt(original, 0, Sort(original[0]));
                return Utf8(JoinLines(AppendLines(edited[0], original[0])));
            }
            """), texts);

        byte[] empty = OwnedColumn.Empty("lines");
        byte[] one = OwnedColumn.Append("lines", empty, new string[] { "", "α", "x\nz", "🎸" });
        byte[] none = OwnedColumn.Append("lines", empty, Array.Empty<string>());
        byte[] blank = OwnedColumn.Append("lines", empty, new string[] { "" });
        byte[] rows = one;
        for (int i = 0; i < 33; i++) rows = OwnedColumn.Append("lines", rows, new string[] { "z" });
        byte[] badTail = [.. rows], badSize = [.. rows];
        badTail[^1] = 0x80;
        badSize[^5] = 0xff;
        byte[] shortPrefix = [.. none, 0, 0, 0];
        BinaryPrimitives.WriteInt32LittleEndian(shortPrefix.AsSpan(none.Length - 4), 3);
        byte[] tooMany = [.. none, .. new byte[4 * 65537]];
        BinaryPrimitives.WriteInt32LittleEndian(tooMany.AsSpan(none.Length - 4), 4 * 65537);
        object[][] wires = [[empty], [one], [none], [blank], [rows], [badTail], [badSize], [shortPrefix],
            [rows[..^1]], [OwnedColumn.Empty("text")], [new byte[3]]];
        foreach (string op in new[] { "ColumnCount", "ColumnGet", "ColumnAppend", "ColumnSet" })
        {
            var model = LineColumn(op);
            check(op + "-lines", model, op == "ColumnCount" ? [.. wires, [tooMany]] : wires);
            Refuse(() => BrowserWasm.Emit(model, BrowserEntry));
        }
    }

    private static EntryPackage LineColumn(string op)
    {
        List<Activity> steps = [new(1, Form.Argument, "Parameter", "bytes", [], [], [], Literal: 0)];
        void Add(string name, string result, params int[] inputs) =>
            steps.Add(new(steps.Count + 1, Form.Apply, name, result, [.. inputs], [], []));
        if (op == "ColumnCount") Add("ColumnCount.lines", "int", 1);
        else if (op == "ColumnGet")
        {
            steps.Add(new(2, Form.Constant, "Const", "int", [], [], [], Literal: 0));
            Add("ColumnGet.lines", "lines", 1, 2);
            Add("JoinLines", "text", 3);
            Add("Utf8", "bytes", 4);
        }
        else
        {
            steps.Add(new(2, Form.Constant, "Lines", "lines", [], [], [])
                { Bytes = LineConstants.Encode(["\0", "🎸", "\r\n", ""]) });
            if (op == "ColumnAppend") Add("ColumnAppend.lines", "bytes", 1, 2);
            else
            {
                steps.Add(new(3, Form.Constant, "Const", "int", [], [], [], Literal: 0));
                Add("ColumnSet.lines", "bytes", 1, 3, 2);
            }
        }
        return new([new(BrowserEntry, Plan.Create([.. steps], steps.Count))], [BrowserEntry]);
    }
}
