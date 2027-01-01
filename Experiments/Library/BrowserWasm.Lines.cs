// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Library;

public static partial class BrowserWasm
{
    private sealed partial class Writer
    {
        private const int LineLimit = Monad.Runtime.Library.MaxLines;

        // A lines value is a private array of immutable scalar texts.
        // Encoded lengths belong only to constants and column rows.
        private bool LineOperation(string name)
        {
            switch (name)
            {
                case "Count": Length(0, Cells); Box(); return true;
                case "SplitLines": SplitLines(); return true;
                case "lineRange": Substring(1, 2); return true;
                case "JoinLines": JoinLines(); return true;
                case "AppendLines": AppendLines(); return true;
                case "TrimLines": case "Reverse": TransformLines(name); return true;
                case "NonEmpty": case "Distinct": FilterLines(name); return true;
                case "Sort": SortLines(); return true;
                case "ordinal": CompareOrdinal(); return true;
                case "orderedIndices": OrderLines(); return true;
                case "decodeLines": DecodeLines(); return true;
                case "encodeLines": EncodeLines(); return true;
                default: return false;
            }
        }

        private void SplitLines()
        {
            Count(0); int n = Save();
            // Count first so even a long single line needs just one cell.
            // CRLF consumes one separator. The final field always exists.
            void Scan(Action<int, int> visit)
            {
                int first = Local(), i = Local();
                Op(2, 0x40, 3, 0x40);
                Get(i); Get(n); Op(0x4f, 0x0d, 1);
                Point(0, i); int cp = Save();
                Get(cp); Number(13); Op(0x46);
                Get(cp); Number(10); Op(0x46, 0x72); If();
                visit(first, i);
                Get(cp); Number(13); Op(0x46);
                Get(i); Add(1); Get(n); Op(0x49, 0x71); If();
                As(0, Scalars); Get(i); Add(2); ArrayGet(Scalars); Number(10); Op(0x46);
                If(); Increment(i); End(); End();
                Get(i); Add(1); Set(first); End();
                Increment(i); Op(0x0c, 0); End(); End();
                visit(first, n);
            }
            int count = Local();
            Scan((_, _) => { Increment(count); Get(count); Number(LineLimit); Op(0x4b); FailIf(5); });
            Get(count); NewArray(Cells); int lines = Save(Ref);
            int at = Local();
            Scan((first, end) =>
            {
                As(lines, Cells); Get(at);
                Get(0); Get(first); Get(end); Host("lineRange", "rii");
                ArraySet(Cells); Increment(at);
            });
            Get(lines);
        }

        private int Units(int lines, int n)
        {
            int total = Local();
            Each(n, i =>
            {
                Element(lines, i, Cells); int text = Save(Ref);
                Get(total); Width(text); Op(0x6a); Set(total);
            });
            return total;
        }

        private void AppendLines()
        {
            Length(0, Cells); int left = Save();
            Length(1, Cells); int right = Save();
            Get(left); Get(right); Op(0x6a); int count = Save();
            Get(count); Number(LineLimit); Op(0x4b); FailIf(5);
            int a = Units(0, left), b = Units(1, right);
            Get(a); Get(b); Op(0x6a); Number(Limit); Op(0x4b); FailIf(5);
            Get(count); NewArray(Cells); int output = Save(Ref);
            As(output, Cells); Number(0); As(0, Cells); Number(0); Get(left); ArrayCopy(Cells);
            As(output, Cells); Get(left); As(1, Cells); Number(0); Get(right); ArrayCopy(Cells);
            Get(output);
        }

        private void JoinLines()
        {
            Length(0, Cells); int n = Save();
            Get(n); Op(0x45); If(); Number(1); NewArray(Scalars); Op(0x0f); End();
            Get(n); Add(-1); int width = Save(), count = Local();
            Each(n, i =>
            {
                Element(0, i, Cells); int text = Save(Ref);
                Get(width); Width(text); Op(0x6a); Set(width);
                Get(count); Length(text, Scalars); Op(0x6a); Set(count);
            });
            Get(width); Number(Limit); Op(0x4b); FailIf(5);
            // The per-line length cells pay for one length and n-1 LFs.
            Get(count); NewArray(Scalars); int output = Save(Ref);
            As(output, Scalars); Number(0); Get(width); ArraySet(Scalars);
            Number(1); int at = Save();
            Each(n, i =>
            {
                Get(i); If();
                As(output, Scalars); Get(at); Number(10); ArraySet(Scalars); Increment(at);
                End();
                Element(0, i, Cells); int text = Save(Ref);
                As(output, Scalars); Get(at); As(text, Scalars); Number(1); Count(text); ArrayCopy(Scalars);
                Get(at); Count(text); Op(0x6a); Set(at);
            });
            Get(output);
        }

        private void TransformLines(string name)
        {
            Length(0, Cells); int n = Save();
            Get(n); NewArray(Cells); int output = Save(Ref);
            Each(n, i =>
            {
                As(output, Cells);
                if (name == "Reverse") { Get(n); Add(-1); Get(i); Op(0x6b); }
                else Get(i);
                Element(0, i, Cells);
                if (name == "TrimLines") Host("Trim", "r");
                ArraySet(Cells);
            });
            Get(output);
        }
    }
}
