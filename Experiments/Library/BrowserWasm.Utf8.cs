// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Library;

public static partial class BrowserWasm
{
    private sealed partial class Writer
    {
        private void EncodeUtf8()
        {
            Count(0); int n = Save();
            int length = Local(), at = Local();
            Each(n, i =>
            {
                Point(0, i); int cp = Save();
                Get(length); Add(1);
                foreach (int threshold in new[] { 128, 2048, 65536 })
                {
                    Get(cp); Number(threshold); Op(0x4f, 0x6a);
                }
                Set(length);
            });
            Get(length); Number(Limit); Op(0x4b); FailIf(5);
            Get(length); NewArray(Octets); int output = Save(Ref);
            Each(n, i =>
            {
                Point(0, i); int cp = Save();
                void Write(int bits, int prefix, bool continuation = false)
                {
                    As(output, Octets); Get(at); Get(cp);
                    if (bits != 0) { Number(bits); Op(0x76); }
                    if (continuation) { Number(63); Op(0x71); }
                    if (prefix != 0) { Number(prefix); Op(0x72); }
                    ArraySet(Octets); Increment(at);
                }
                Get(cp); Number(128); Op(0x49); If();
                Write(0, 0);
                Else();
                Get(cp); Number(2048); Op(0x49); If();
                Write(6, 0xc0);
                Else();
                Get(cp); Number(65536); Op(0x49); If();
                Write(12, 0xe0);
                Else();
                Write(18, 0xf0); Write(12, 0x80, true);
                End();
                Write(6, 0x80, true);
                End();
                Write(0, 0x80, true);
                End();
            });
            Get(output);
        }

        private void DecodeUtf8(bool source = false)
        {
            int input = 0;
            if (source)
            {
                // Reserve one scalar array element for the UTF-16 length.
                // Compare pages so a large memory size never wraps to zero.
                Get(0); Number(int.MaxValue); Op(0x4f); FailIf(5);
                Get(0); Add(65535); Number(16); Op(0x76, 0x3f, 0, 0x4b); FailIf(5);
                Get(0);
            }
            else
            {
                Raw(0); input = Save(Ref);
                Length(input, Octets);
            }
            int n = Save();
            // A scalar consumes at least one byte. Only a compiler reads
            // directly from linear memory, independently of Give value limits.
            Get(n);
            if (!source) { Number(Limit); Op(0x49); If(Int); Get(n); Else(); Number(Limit); End(); }
            Add(1); NewArray(Scalars); int buffer = Save(Ref);
            int at = Local(), count = Local(), width = Local(), cp = Local(), more = Local(), minimum = Local();
            Op(2, 0x40, 3, 0x40);
            Get(at); Get(n); Op(0x4f, 0x0d, 1);
            void ReadByte()
            {
                if (source) { Get(at); Op(0x2d, 0, 0); }
                else Element(input, at, Octets);
            }
            ReadByte(); Set(cp); Increment(at);
            Get(cp); Number(0x80); Op(0x4f); If();
            Get(cp); Add(-0xc2); Number(0xf4 - 0xc2); Op(0x4b); FailIf(5);
            void Lead(int mask, int followers, int min)
            {
                Get(cp); Number(mask); Op(0x71); Set(cp);
                Number(followers); Set(more); Number(min); Set(minimum);
            }
            Get(cp); Number(0xe0); Op(0x49); If(); Lead(31, 1, 0x80);
            Else(); Get(cp); Number(0xf0); Op(0x49); If(); Lead(15, 2, 0x800);
            Else(); Lead(7, 3, 0x10000); End(); End();
            Get(more); Get(n); Get(at); Op(0x6b, 0x4b); FailIf(5);
            Each(more, _ =>
            {
                ReadByte(); Add(-0x80); int part = Save();
                Get(part); Number(63); Op(0x4b); FailIf(5);
                Get(cp); Number(6); Op(0x74); Get(part); Op(0x72); Set(cp);
                Increment(at);
            });
            Get(cp); Get(minimum); Op(0x49); FailIf(5);
            CheckPoint(cp, 5);
            End();
            Get(width); WidthOf(cp); Op(0x6a); Set(width);
            if (!source) { Get(width); Number(Limit); Op(0x4b); FailIf(5); }
            Increment(count);
            As(buffer, Scalars); Get(count); Get(cp); ArraySet(Scalars);
            Op(0x0c, 0); End(); End();
            As(buffer, Scalars); Number(0); Get(width); ArraySet(Scalars);
            Get(count); Get(n); Op(0x46); If(); Get(buffer); Op(0x0f); End();
            Get(count); Add(1); NewArray(Scalars); int result = Save(Ref);
            As(result, Scalars); Number(0); As(buffer, Scalars); Number(0); Get(count); Add(1); ArrayCopy(Scalars);
            Get(result);
        }
    }
}
