// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

internal static partial class Corpus
{
    // Mark the reference token with # and the historical subset token with ^.
    // The same one-token edit repairs each spelling, including its trivia.
    private sealed record OffsetEdit(string Name, string Code, string Marked,
        string Bad, string Good, params Call[] Calls)
    {
        public bool AllowLiteralOffset { get; init; }
    }

    private static readonly OffsetEdit[] OffsetEdits =
    [
        new("wrong-result", "MS5109", "public int main(int n){^return #n>1;}", ">", "+",
            Value(1, 0), Value(Min+1, Min), Overflow(Max)),
        new("missing-field", "MS5100", "record P { int x; } public int main(int n){return ^P(n).#lost;}",
            "lost", "x", Value(0, 0), Value(Min, Min), Value(Max, Max)),
        new("nominal-mismatch", "MS3058", """
            record A {int amount;} record B {int amount;}
            int Read(A row){return row.amount;}
            public int main(int n){return ^Read(#B(n));}
            """, "B(n)", "A(n)", Value(0, 0), Value(-7, -7), Value(Max, Max)),
        new("upper-range", "MS5109", "public int main(int n){return #n + ^2147483648;}",
            "2147483648", "2147483647", Value(Max, 0), Value(-1, Min), Overflow(1)) { AllowLiteralOffset = true },
        new("lower-range", "MS5109", "public int main(int n){return #n + ^-2147483649;}",
            "-2147483649", "-2147483648", Value(Min, 0), Value(-1, Max), Overflow(-1)) { AllowLiteralOffset = true }
    ];

    // Moving both anchors catches scalar-index or byte-index offsets. Moving
    // just the later one distinguishes a token choice from a fixed delta.
    internal static IEnumerable<Rejection> OffsetCases()
    {
        const string prefix = "/*\U0001F680e\u0301*/ ";
        const string gap = "/*\U0001F4E6*/\r\n\t";
        foreach (var edit in OffsetEdits)
        {
            int a = edit.Marked.IndexOf('#'), b = edit.Marked.IndexOf('^');
            int first = Math.Min(a, b), last = Math.Max(a, b);
            yield return Case("", edit.Marked);
            yield return Case("-prefix", edit.Marked.Insert(first, prefix));
            yield return Case("-gap", edit.Marked.Insert(last, gap));
            yield return Case("-mixed", edit.Marked.Insert(last, gap).Insert(first, "\n" + prefix));

            Rejection Case(string suffix, string marked)
            {
                string name = edit.Name + suffix;
                string source = marked.Replace("#", "").Replace("^", "");
                int at = source.IndexOf(edit.Bad, StringComparison.Ordinal);
                if (at < 0 || at != source.LastIndexOf(edit.Bad, StringComparison.Ordinal))
                    throw new InvalidDataException($"Expected a unique repair in {name}");
                var repaired = new Sample(name + "-repair", source.Replace(edit.Bad, edit.Good), edit.Calls);
                return new(name, edit.Code, edit.AllowLiteralOffset ? marked : marked.Replace("^", ""), repaired);
            }
        }
    }
}
