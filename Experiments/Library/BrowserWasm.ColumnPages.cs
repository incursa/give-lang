// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Library;

public static partial class BrowserWasm
{
    private sealed partial class Writer
    {
        // Every path consumes five index bits per level, starting with
        // a leaf of 32 rows. Only a full root gains a new parent.
        private const int PageBits = 5, Rows = 1 << PageBits;
        private void InPage(int i) { Get(i); Number(Rows - 1); Op(0x71); }

        private void PageShift(int count)
        {
            Number(0);
            for (int capacity = Rows; capacity < Limit; capacity *= Rows)
            {
                Get(count); Number(capacity); Op(0x4b, 0x6a);
            }
            Number(PageBits); Op(0x6c);
        }

        private void Row(int pages, int i, int count)
        {
            Get(pages); Get(i); Get(count); Host("readPage", "rii"); Cast(Cells);
            InPage(i); ArrayGet(Cells);
        }

        private void ClonePage(int source)
        {
            Number(Rows); NewArray(Cells); int copy = Save(Ref);
            Get(source); Op(0xd1, 0x45); If();
            As(copy, Cells); Number(0); As(source, Cells); Number(0); Number(Rows); ArrayCopy(Cells);
            End();
            Get(copy);
        }

        // A decoder owns a new tree. It allocates missing children on
        // first use. An edit copies each visited node before writing it.
        // A read never allocates or changes the path.
        private enum PageAccess { Read, Decode, Edit }

        private void ColumnPage(PageAccess mode)
        {
            const int root = 0, index = 1, count = 2, previous = 3, value = 4;
            PageShift(count); int shift = Save();
            if (mode == PageAccess.Edit)
            {
                Get(shift); PageShift(previous); Op(0x47); If(Ref);
                Number(Rows); NewArray(Cells); int parent = Save(Ref);
                As(parent, Cells); Number(0); Get(root); ArraySet(Cells);
                Get(parent);
                Else(); ClonePage(root); End(); Set(root);
            }

            Get(root); int node = Save(Ref);
            Op(2, 0x40, 3, 0x40);
            Get(shift); Op(0x45, 0x0d, 1);
            Get(index); Get(shift); Op(0x76); Number(Rows - 1); Op(0x71);
            int slot = Save();
            Element(node, slot, Cells); int child = Save(Ref);
            if (mode == PageAccess.Edit)
            {
                As(node, Cells); Get(slot); ClonePage(child); Tee(child); ArraySet(Cells);
            }
            if (mode == PageAccess.Decode)
            {
                Get(child); Op(0xd1); If();
                As(node, Cells); Get(slot); Number(Rows); NewArray(Cells); Tee(child); ArraySet(Cells);
                End();
            }
            Get(child); Set(node);
            Increment(shift, -PageBits);
            Op(0x0c, 0); End(); End();
            if (mode == PageAccess.Edit)
            {
                As(node, Cells); InPage(index); Get(value); ArraySet(Cells);
                Get(root);
            }
            else Get(node);
        }
    }
}
