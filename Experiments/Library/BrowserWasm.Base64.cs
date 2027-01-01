// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;

namespace Monad.Library;

public static partial class BrowserWasm
{
    private sealed partial class Writer
    {
        private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";

        private void EncodeBase64()
        {
            Raw(0); int input = Save(Ref);
            Length(input, Octets); int size = Save();
            Get(size); Add(2); Number(3); Op(0x6e); Number(4); Op(0x6c);
            int n = Save();
            Get(n); Number(Limit); Op(0x4b); FailIf(5);
            Data(Octets, Encoding.ASCII.GetBytes(Alphabet)); int alphabet = Save(Ref);
            Get(n); Add(1); NewArray(Scalars); int result = Save(Ref);
            As(result, Scalars); Number(0); Get(n); ArraySet(Scalars);
            Each(n, i =>
            {
                // Each six-bit digit needs at most two adjacent bytes.
                Get(i); Number(6); Op(0x6c); int bit = Save();
                Get(bit); Number(3); Op(0x76); int index = Save();
                As(result, Scalars); Get(i); Add(1);
                Get(index); Get(size); Op(0x4f); If(Int); Number('=');
                Else();
                As(alphabet, Octets);
                Element(input, index, Octets); Number(8); Op(0x74);
                Increment(index);
                Get(index); Get(size); Op(0x49); If(Int); Element(input, index, Octets);
                Else(); Number(0); End();
                Op(0x72);
                Number(10); Get(bit); Number(7); Op(0x71, 0x6b, 0x76);
                Number(63); Op(0x71); ArrayGet(Octets);
                End();
                ArraySet(Scalars);
            });
            Get(result);
        }

        private void DecodeBase64()
        {
            Count(0); int n = Save();
            Get(n); Number(3); Op(0x71); FailIf(5);
            int digits = Local(), padding = Local();
            Get(n); If();
            Element(0, n, Scalars); Number('='); Op(0x46); If();
            As(0, Scalars); Get(n); Add(-1); ArrayGet(Scalars); Number('='); Op(0x46);
            Add(1); Set(padding);
            End(); End();
            Get(n); Get(padding); Op(0x6b); Set(digits);
            Get(n); Number(4); Op(0x6e); Number(3); Op(0x6c); Get(padding); Op(0x6b);
            NewArray(Octets); int result = Save(Ref);
            byte[] table = new byte[128];
            Array.Fill(table, byte.MaxValue);
            for (int i = 0; i < Alphabet.Length; i++) table[Alphabet[i]] = (byte)i;
            Data(Octets, table); int inverse = Save(Ref);
            int pending = Local(), count = Local(), at = Local();
            Each(digits, i =>
            {
                Point(0, i); int scalar = Save();
                Get(scalar); Number(128); Op(0x4f); FailIf(5);
                Element(inverse, scalar, Octets); int digit = Save();
                Get(digit); Number(63); Op(0x4b); FailIf(5);
                Get(pending); Number(6); Op(0x74); Get(digit); Op(0x72); Set(pending);
                Increment(count, 6);
                Get(count); Number(8); Op(0x4f); If();
                Increment(count, -8);
                As(result, Octets); Get(at); Get(pending); Get(count); Op(0x76); ArraySet(Octets);
                Increment(at);
                End();
            });
            // Padding may discard only zero bits. Reject noncanonical aliases.
            Get(pending); Number(1); Get(count); Op(0x74); Add(-1); Op(0x71); FailIf(5);
            Get(result);
        }
    }
}
