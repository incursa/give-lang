// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Library;

public static partial class BrowserWasm
{
    private sealed partial class Writer
    {
        private void WhileLess(int at, int end, Action body)
        {
            Op(2, 0x40, 3, 0x40);
            Get(at); Get(end); Op(0x4f, 0x0d, 1);
            body();
            Op(0x0c, 0); End(); End();
        }

        // Ordinal UTF-16 puts surrogate pairs before U+E000..U+FFFF.
        // Within each range scalar order agrees with code-unit order.
        private void OrdinalKey(int text, int index)
        {
            Point(text, index); int point = Save();
            Get(point); Add(-0xe000); Number(0x2000); Op(0x49);
            If(Int); Get(point); Add(0x110000); Else(); Get(point); End();
        }

        private void CompareOrdinal()
        {
            Count(0); int left = Save();
            Count(1); int right = Save();
            Minimum(left, right); int n = Save();
            Each(n, i =>
            {
                OrdinalKey(0, i); OrdinalKey(1, i); Op(0x6b);
                int delta = Save();
                Get(delta); If(); Get(delta); Op(0x0f); End();
            });
            Get(left); Get(right); Op(0x6b);
        }

        private void IndexedLine(int indices, int at)
        {
            As(0, Cells); Element(indices, at, Scalars); ArrayGet(Cells);
        }

        // A stable bottom-up merge keeps equal text in input order. The
        // indices also let Distinct retain the earliest occurrence without
        // a quadratic scan or a second sort.
        private void OrderLines()
        {
            Length(0, Cells); int n = Save();
            Get(n); NewArray(Scalars); int order = Save(Ref);
            Get(n); NewArray(Scalars); int scratch = Save(Ref);
            Each(n, i => { As(order, Scalars); Get(i); Get(i); ArraySet(Scalars); });

            Number(1); int width = Save();
            WhileLess(width, n, () =>
            {
                Number(0); int at = Save();
                WhileLess(at, n, () =>
                {
                    Get(at); int left = Save();
                    Get(at); Get(width); Op(0x6a); int limit = Save();
                    Minimum(limit, n); int middle = Save();
                    Get(middle); int right = Save();
                    Get(middle); Get(width); Op(0x6a); Set(limit);
                    Minimum(limit, n); int end = Save();

                    WhileLess(at, end, () =>
                    {
                        Get(left); Get(middle); Op(0x46); If(Int); Number(0); Else();
                        Get(right); Get(end); Op(0x46); If(Int); Number(1); Else();
                        IndexedLine(order, left); IndexedLine(order, right);
                        Host("ordinal", "rr", "i"); Number(0); Op(0x4c); End(); End();
                        int takeLeft = Save();
                        As(scratch, Scalars); Get(at); Get(takeLeft); If(Int);
                        Element(order, left, Scalars); Increment(left);
                        Else(); Element(order, right, Scalars); Increment(right); End();
                        ArraySet(Scalars); Increment(at);
                    });
                });
                Get(order); Get(scratch); Set(order); Set(scratch);
                Get(width); Get(width); Op(0x6a); Set(width);
            });
            Get(order);
        }

        private void SortLines()
        {
            Get(0); Host("orderedIndices", "r"); int order = Save(Ref);
            Length(0, Cells); int n = Save();
            Get(n); NewArray(Cells); int output = Save(Ref);
            Each(n, i =>
            {
                As(output, Cells); Get(i); IndexedLine(order, i); ArraySet(Cells);
            });
            Get(output);
        }

        private void FilterLines(string name)
        {
            Length(0, Cells); int n = Save();
            Get(n); NewArray(Octets); int omit = Save(Ref);
            Get(n); int remaining = Save();
            if (name == "Distinct")
            {
                Get(0); Host("orderedIndices", "r"); int order = Save(Ref);
                Number(1); int i = Save();
                WhileLess(i, n, () =>
                {
                    Get(i); Add(-1); int prior = Save();
                    IndexedLine(order, prior); IndexedLine(order, i); Host("textEqual", "rr"); Unbox();
                    If(); As(omit, Octets); Element(order, i, Scalars); Number(1); ArraySet(Octets);
                    Increment(remaining, -1); End();
                    Increment(i);
                });
            }
            else
            {
                Each(n, i =>
                {
                    Element(0, i, Cells); int line = Save(Ref);
                    Width(line); Op(0x45); If();
                    As(omit, Octets); Get(i); Number(1); ArraySet(Octets); Increment(remaining, -1);
                    End();
                });
            }

            Get(remaining); NewArray(Cells); int output = Save(Ref);
            int at = Local();
            Each(n, i =>
            {
                Element(omit, i, Octets); Op(0x45); If();
                As(output, Cells); Get(at); Element(0, i, Cells); ArraySet(Cells); Increment(at);
                End();
            });
            Get(output);
        }
    }
}
