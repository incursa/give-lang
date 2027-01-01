// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Library;

public static partial class BrowserWasm
{
    private sealed partial class Writer
    {
        // Constants and variable-width rows share the same wire format.
        // An empty list has no payload. One empty item has a length word.
        private void DecodeLines()
        {
            Length(0, Octets); int length = Save();
            int at = Local(), count = Local();
            WhileLess(at, length, () =>
            {
                Increment(count); Get(count); Number(LineLimit); Op(0x4b); FailIf(5);
                Get(at); Add(4); Get(length); Op(0x4b); FailIf(5);
                Get(0); Get(at); Host("read32", "ri", "i"); int size = Save();
                Increment(at, 4);
                Get(size); Get(length); Get(at); Op(0x6b, 0x4b); FailIf(5);
                Get(at); Get(size); Op(0x6a); Set(at);
            });

            Get(count); NewArray(Cells); int lines = Save(Ref);
            Number(0); Set(at);
            Each(count, i =>
            {
                Get(0); Get(at); Host("read32", "ri", "i"); int size = Save();
                Increment(at, 4);
                Get(size); NewArray(Octets); int bytes = Save(Ref);
                As(bytes, Octets); Number(0); As(0, Octets); Get(at); Get(size); ArrayCopy(Octets);
                As(lines, Cells); Get(i); Get(bytes); Host("DecodeUtf8", "r"); ArraySet(Cells);
                Get(at); Get(size); Op(0x6a); Set(at);
            });
            Get(lines);
        }

        private void EncodeLines()
        {
            Length(0, Cells); int n = Save();
            Get(n); NewArray(Cells); int encoded = Save(Ref);
            Get(n); Number(4); Op(0x6c); int length = Save();
            Each(n, i =>
            {
                Element(0, i, Cells); Host("Utf8", "r"); int item = Save(Ref);
                Get(length); Length(item, Octets); Op(0x6a); Tee(length);
                Number(Limit); Op(0x4b); FailIf(5);
                As(encoded, Cells); Get(i); Get(item); ArraySet(Cells);
            });

            Get(length); NewArray(Octets); int bytes = Save(Ref);
            int at = Local();
            Each(n, i =>
            {
                Element(encoded, i, Cells); int item = Save(Ref);
                Length(item, Octets); int size = Save();
                Get(bytes); Get(at); Get(size); Host("write32", "rii", "");
                Increment(at, 4);
                As(bytes, Octets); Get(at); As(item, Octets); Number(0); Get(size); ArrayCopy(Octets);
                Get(at); Get(size); Op(0x6a); Set(at);
            });
            Get(bytes);
        }
    }
}
