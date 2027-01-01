// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Library;

public static partial class BrowserWasm
{
    private sealed partial class Writer
    {
        // Leaves are private byte arrays or ranges of those arrays. A
        // branch stores its length and height. Empty leaves never enter
        // a branch, so the value limit also bounds the AVL tree height.
        private const int BytePage = 32;

        private void PieceSize(int value) { Get(value); Host("pieceSize", "r", "i"); }
        private void Height(int value) { Get(value); Host("height", "r", "i"); }
        private void Join(int left, int right) { Get(left); Get(right); Host("join", "rr"); }
        private void Branch(int left, int right) { Get(left); Get(right); Host("branch", "rr"); }

        private void ByteOperation(string name)
        {
            switch (name)
            {
                case "pieceSize":
                    Test(0, ByteNode); If(Int); Field(0, ByteNode, 0); Else();
                    Test(0, ByteWindow); If(Int); Field(0, ByteWindow, 0); Else();
                    Length(0, Octets); End(); End(); return;
                case "height":
                    Test(0, ByteNode); If(Int); Field(0, ByteNode, 1); Else(); Number(0); End(); return;
                case "branch":
                    PieceSize(0); PieceSize(1); Op(0x6a);
                    Height(0); int a = Save();
                    Height(1); int b = Save();
                    Get(a); Get(b); Get(a); Get(b); Op(0x4b, 0x1b); Add(1);
                    Get(0); Get(1); Struct(ByteNode); return;
                case "balance": BalanceBytes(); return;
                case "join": JoinBytes(); return;
                case "copyBytes": CopyBytes(); return;
                case "range": RangeBytes(); return;
                case "change": ChangeByte(); return;
                case "ByteCount":
                    Test(0, Column); If(Int); Field(0, Column, 1); Else();
                    if (usesPieces) PieceSize(0); else Length(0, Octets);
                    End(); Box(); return;
            }

            // A typed column needs its canonical wire bytes before it can
            // become a leaf. Ordinary joins keep their existing subtrees.
            void Payload(int id)
            {
                if (columns.Count == 0) return;
                Test(id, Column); If(); Raw(id); Set(id); End();
            }
            if (name is not ("ByteAt" or "ConcatBytes" or "Slice" or "ReplaceByte") ||
                !usesPieces && name != "ByteAt")
                throw Unsupported($"cannot lower standalone byte operation {name}");
            Payload(0);
            if (name == "ConcatBytes") { Payload(1); Join(0, 1); return; }
            Value(1); int index = Save();
            if (!usesPieces)
            {
                Get(index); Length(0, Octets); Op(0x4f); FailIf(5);
                Element(0, index, Octets); Box(); return;
            }
            PieceSize(0); int size = Save();
            if (name == "Slice")
            {
                Get(index); Get(size); Op(0x4b); FailIf(3);
                Value(2); Get(size); Get(index); Op(0x6b, 0x4b); FailIf(3);
                Get(0); Get(index); Value(2); Host("range", "rii"); return;
            }
            Get(index); Get(size); Op(0x4f); FailIf(5);
            if (name == "ByteAt") { ReadByte(index); Box(); return; }
            Value(2); Number(255); Op(0x4b); FailIf(1);
            Get(0); Get(index); Value(2); Host("change", "rii");
        }

        private void ReadByte(int at)
        {
            Op(2, 0x40, 3, 0x40);
            Test(0, ByteNode); Op(0x45, 0x0d, 1);
            Field(0, ByteNode, 2); int left = Save(Ref);
            PieceSize(left); int length = Save();
            Get(at); Get(length); Op(0x49); If();
            Get(left); Set(0);
            Else();
            Get(at); Get(length); Op(0x6b); Set(at);
            Field(0, ByteNode, 3); Set(0);
            End(); Op(0x0c, 0); End(); End();
            Test(0, ByteWindow); If();
            Get(at); Field(0, ByteWindow, 1); Op(0x6a); Set(at);
            Field(0, ByteWindow, 2); Set(0); End();
            Element(0, at, Octets);
        }

        // Copy directly into the final allocation, without materializing
        // intermediate left or right subtrees.
        private void CopyBytes()
        {
            Test(0, ByteNode); If();
            Field(0, ByteNode, 2); int left = Save(Ref);
            Get(left); Get(1); Get(2); Host("copyBytes", "rri", "");
            Field(0, ByteNode, 3); Get(1); Get(2); PieceSize(left); Op(0x6a);
            Host("copyBytes", "rri", ""); Op(0x0f); End();

            Test(0, ByteWindow); If();
            As(1, Octets); Get(2); Field(0, ByteWindow, 2); Cast(Octets);
            Field(0, ByteWindow, 1); Field(0, ByteWindow, 0); ArrayCopy(Octets);
            Else();
            As(1, Octets); Get(2); As(0, Octets); Number(0); Length(0, Octets); ArrayCopy(Octets);
            End();
        }

        private void FlattenBytes()
        {
            Test(0, ByteNode); Test(0, ByteWindow); Op(0x72); If();
            PieceSize(0); NewArray(Octets); int result = Save(Ref);
            Get(0); Get(result); Number(0); Host("copyBytes", "rri", "");
            Get(result); Op(0x0f); End();
        }

        private void JoinBytes()
        {
            PieceSize(0); int a = Save();
            PieceSize(1); int b = Save();
            Get(a); Op(0x45); If(); Get(1); Op(0x0f); End();
            Get(b); Op(0x45); If(); Get(0); Op(0x0f); End();
            Get(a); Get(b); Op(0x6a); int total = Save();
            Get(total); Number(Limit); Op(0x4b); FailIf(5);
            Height(0); int left = Save();
            Height(1); int right = Save();

            // Coalesce only leaves. Compressing a subtree here could
            // change the height by more than one during a rotation.
            Get(total); Number(BytePage); Op(0x4d);
            Get(left); Get(right); Op(0x72, 0x45, 0x71); If();
            Get(total); NewArray(Octets); int result = Save(Ref);
            Get(0); Get(result); Number(0); Host("copyBytes", "rri", "");
            Get(1); Get(result); Get(a); Host("copyBytes", "rri", "");
            Get(result); Op(0x0f); End();

            Get(left); Get(right); Add(1); Op(0x4b); If();
            Field(0, ByteNode, 2); Field(0, ByteNode, 3); Get(1); Host("join", "rr");
            Host("balance", "rr"); Op(0x0f); End();
            Get(right); Get(left); Add(1); Op(0x4b); If();
            Get(0); Field(1, ByteNode, 2); Host("join", "rr"); Field(1, ByteNode, 3);
            Host("balance", "rr"); Op(0x0f); End();
            Branch(0, 1);
        }

        private void BalanceBytes()
        {
            Height(0); Height(1); Add(1); Op(0x4b); If();
            Field(0, ByteNode, 2); int a = Save(Ref);
            Field(0, ByteNode, 3); int b = Save(Ref);
            Height(a); Height(b); Op(0x4f); If();
            Get(a); Branch(b, 1); Host("branch", "rr"); Op(0x0f); End();
            Get(a); Field(b, ByteNode, 2); Host("branch", "rr");
            Field(b, ByteNode, 3); Get(1); Host("branch", "rr");
            Host("branch", "rr"); Op(0x0f); End();

            Height(1); Height(0); Add(1); Op(0x4b); If();
            Field(1, ByteNode, 2); int c = Save(Ref);
            Field(1, ByteNode, 3); int d = Save(Ref);
            Height(d); Height(c); Op(0x4f); If();
            Branch(0, c); Get(d); Host("branch", "rr"); Op(0x0f); End();
            Get(0); Field(c, ByteNode, 2); Host("branch", "rr");
            Field(c, ByteNode, 3); Get(d); Host("branch", "rr");
            Host("branch", "rr"); Op(0x0f); End();
            Branch(0, 1);
        }

        // Clip a contiguous range of leaves. Every range is backed by
        // an original octet array, never a chain of nested windows.
        private void RangeBytes()
        {
            Get(2); Op(0x45); If(); Number(0); NewArray(Octets); Op(0x0f); End();
            Get(2); PieceSize(0); Op(0x46); If(); Get(0); Op(0x0f); End();

            Test(0, ByteNode); If();
            Field(0, ByteNode, 2); int left = Save(Ref);
            Field(0, ByteNode, 3); int right = Save(Ref);
            PieceSize(left); int n = Save();
            Get(1); Get(n); Op(0x4f); If();
            Get(right); Get(1); Get(n); Op(0x6b); Get(2); Host("range", "rii"); Op(0x0f);
            End();
            Get(n); Get(1); Op(0x6b); int remaining = Save();
            Get(2); Get(remaining); Op(0x4d); If();
            Get(left); Get(1); Get(2); Host("range", "rii"); Op(0x0f);
            End();
            Get(left); Get(1); Get(remaining); Host("range", "rii");
            Get(right); Number(0); Get(2); Get(remaining); Op(0x6b); Host("range", "rii");
            Host("join", "rr"); Op(0x0f); End();

            Test(0, ByteWindow); If();
            Get(1); Field(0, ByteWindow, 1); Op(0x6a); Set(1);
            Field(0, ByteWindow, 2); Set(0); End();
            Get(2); Get(1); Get(0); Struct(ByteWindow);
        }

        // Copy one page in the changed leaf. Link the untouched ranges
        // back into the tree, preserving all earlier snapshots.
        private void ChangeByte()
        {
            Test(0, ByteNode); If();
            Field(0, ByteNode, 2); int left = Save(Ref);
            Field(0, ByteNode, 3); int right = Save(Ref);
            PieceSize(left); int n = Save();
            Get(1); Get(n); Op(0x49); If(Ref);
            Get(left); Get(1); Get(2); Host("change", "rii"); Get(right); Host("join", "rr");
            Else();
            Get(left); Get(right); Get(1); Get(n); Op(0x6b); Get(2); Host("change", "rii"); Host("join", "rr");
            End(); Op(0x0f); End();

            Get(1); Number(-BytePage); Op(0x71); int start = Save();
            PieceSize(0); Get(start); Op(0x6b); int remaining = Save();
            Number(BytePage); int pageSize = Save();
            Minimum(remaining, pageSize); int length = Save();
            Get(length); NewArray(Octets); int page = Save(Ref);
            Get(0); Get(start); Get(length); Host("range", "rii");
            Get(page); Number(0); Host("copyBytes", "rri", "");
            As(page, Octets); Get(1); Get(start); Op(0x6b); Get(2); ArraySet(Octets);

            Get(0); Number(0); Get(start); Host("range", "rii"); Get(page); Host("join", "rr");
            Get(0); Get(start); Get(length); Op(0x6a); Get(remaining); Get(length); Op(0x6b);
            Host("range", "rii"); Host("join", "rr");
        }
    }
}
