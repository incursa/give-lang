// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Library;

public static partial class BrowserWasm
{
    private sealed partial class Writer
    {
        // Element zero is the UTF-16 length. Remaining elements are scalar
        // values so Give indexing never splits a surrogate pair.
        private void Width(int text) { As(text, Scalars); Number(0); ArrayGet(Scalars); }
        private void Count(int text) { Length(text, Scalars); Add(-1); }
        private void Point(int text, int i) { As(text, Scalars); Get(i); Add(1); ArrayGet(Scalars); }
        private void WidthOf(int point) { Get(point); Number(0xffff); Op(0x4b); Add(1); }

        private void CheckPoint(int point, int status)
        {
            Get(point); Number(0x10ffff); Op(0x4b); FailIf(status);
            Get(point); Add(-0xd800); Number(0x800); Op(0x49); FailIf(status);
        }

        private bool TextOperation(string name)
        {
            switch (name)
            {
                case "character": case "CodePoint":
                    Value(0); int point = Save();
                    CheckPoint(point, name == "character" ? 5 : 3);
                    if (name == "character") Get(0);
                    else { WidthOf(point); Get(point); Op(0xfb, 8, Scalars, 2); }
                    return true;
                case "Length": Width(0); Box(); return true;
                case "CodePointCount": Count(0); Box(); return true;
                case "CodePointAt":
                    Value(1); Count(0); Op(0x4f); FailIf(3);
                    As(0, Scalars); Value(1); Add(1); ArrayGet(Scalars); Box(); return true;
                case "CodePointRange":
                    Value(1); int first = Save();
                    Value(2); int end = Save();
                    Get(first); Get(end); Op(0x4b); FailIf(3);
                    Get(end); Count(0); Op(0x4b); FailIf(3);
                    Substring(first, end); return true;
                case "Concat":
                    Width(0); Width(1); Op(0x6a); int size = Save();
                    Get(size); Number(Limit); Op(0x4b); FailIf(5);
                    Length(0, Scalars); Count(1); Op(0x6a); NewArray(Scalars); int result = Save(Ref);
                    As(result, Scalars); Number(0); Get(size); ArraySet(Scalars);
                    As(result, Scalars); Number(1); As(0, Scalars); Number(1); Count(0); ArrayCopy(Scalars);
                    As(result, Scalars); Length(0, Scalars); As(1, Scalars); Number(1); Count(1); ArrayCopy(Scalars);
                    Get(result); return true;
                case "textEqual":
                    Length(0, Scalars); int length = Save();
                    Get(length); Length(1, Scalars); Op(0x47);
                    If(); Number(0); Box(); Op(0x0f); End();
                    Each(length, i =>
                    {
                        Element(0, i, Scalars); Element(1, i, Scalars); Op(0x47);
                        If(); Number(0); Box(); Op(0x0f); End();
                    });
                    Number(1); Box(); return true;
                case "Utf8": EncodeUtf8(); return true;
                case "DecodeUtf8": DecodeUtf8(); return true;
                case "Base64": EncodeBase64(); return true;
                case "Unbase64": DecodeBase64(); return true;
                case "Unhex": Unhex(); return true;
                case "Hex": Hex(); return true;
                case "FormatInt": FormatInt(); return true;
                case "ParseInt": ParseInt(); return true;
                case "Trim": Trim(); return true;
                case "white":
                    foreach (int scalar in new[] { 32, 0xa0, 0x1680, 0x2028, 0x2029, 0x202f, 0x205f, 0x3000, 0xfeff })
                    {
                        Get(0); Number(scalar); Op(0x46); If(); Number(1); Op(0x0f); End();
                    }
                    Get(0); Add(-9); Number(5); Op(0x49);
                    Get(0); Add(-0x2000); Number(11); Op(0x49, 0x72); return true;
                default: return false;
            }
        }

        private void Substring(int first, int end)
        {
            Get(end); Get(first); Op(0x6b); int count = Save();
            Get(count); Add(1); NewArray(Scalars); int result = Save(Ref);
            As(result, Scalars); Number(1); As(0, Scalars); Get(first); Add(1); Get(count); ArrayCopy(Scalars);
            int width = Local();
            Each(count, i =>
            {
                Point(result, i); int cp = Save();
                Get(width); WidthOf(cp); Op(0x6a); Set(width);
            });
            As(result, Scalars); Number(0); Get(width); ArraySet(Scalars);
            Get(result);
        }

        private void Trim()
        {
            int first = Local();
            Count(0); int end = Save();
            foreach (bool reverse in new[] { false, true })
            {
                Op(2, 0x40, 3, 0x40);
                Get(first); Get(end); Op(0x4f, 0x0d, 1);
                As(0, Scalars); Get(reverse ? end : first);
                if (!reverse) Add(1);
                ArrayGet(Scalars); Host("white", "i", "i"); Op(0x45, 0x0d, 1);
                Increment(reverse ? end : first, reverse ? -1 : 1);
                Op(0x0c, 0); End(); End();
            }
            Substring(first, end);
        }

        private void FormatInt()
        {
            Value(0); int magnitude = Save();
            Get(magnitude); Number(0); Op(0x48); int negative = Save();
            Get(negative); If(); Number(0); Get(magnitude); Op(0x6b); Set(magnitude); End();
            // Unsigned division handles the magnitude of Int32.MinValue.
            Number(11); int at = Save();
            Number(11); NewArray(Scalars); int digits = Save(Ref);
            Op(3, 0x40);
            Increment(at, -1);
            As(digits, Scalars); Get(at); Get(magnitude); Number(10); Op(0x70); Add('0'); ArraySet(Scalars);
            Get(magnitude); Number(10); Op(0x6e); Tee(magnitude); Op(0x0d, 0); End();
            Get(negative); If(); Increment(at, -1);
            As(digits, Scalars); Get(at); Number('-'); ArraySet(Scalars); End();
            Number(11); Get(at); Op(0x6b); int n = Save();
            Get(n); Add(1); NewArray(Scalars); int text = Save(Ref);
            As(text, Scalars); Number(0); Get(n); ArraySet(Scalars);
            As(text, Scalars); Number(1); As(digits, Scalars); Get(at); Get(n); ArrayCopy(Scalars);
            Get(text);
        }

        private void ParseInt()
        {
            Count(0); int n = Save();
            Get(n); Op(0x45); FailIf(5);
            As(0, Scalars); Number(1); ArrayGet(Scalars); Number('-'); Op(0x46);
            int negative = Save();
            Get(n); Get(negative); Op(0x6b); int digits = Save();
            Get(digits); Op(0x45); FailIf(5);
            int value = Local();
            Each(digits, i =>
            {
                As(0, Scalars); Get(i); Get(negative); Op(0x6a); Add(1); ArrayGet(Scalars); Add(-'0');
                int d = Save();
                Get(d); Number(9); Op(0x4b); FailIf(5);
                Get(value); Number(214748364); Op(0x4b); FailIf(5);
                Get(value); Number(214748364); Op(0x46);
                Get(d); Get(negative); Add(7); Op(0x4b, 0x71); FailIf(5);
                Get(value); Number(10); Op(0x6c); Get(d); Op(0x6a); Set(value);
            });
            Get(negative); If(); Number(0); Get(value); Op(0x6b); Set(value); End();
            Get(0); Get(value); Box(); Host("FormatInt", "r"); Host("textEqual", "rr"); Unbox(); Op(0x45); FailIf(5);
            Get(value); Box();
        }

        private void Unhex()
        {
            Count(0); Number(1); Op(0x71); FailIf(5);
            Count(0); Number(1); Op(0x76); int n = Save();
            Get(n); NewArray(Octets); int result = Save(Ref);
            Each(n, i =>
            {
                As(result, Octets); Get(i);
                for (int part = 0; part < 2; part++)
                {
                    As(0, Scalars); Get(i); Number(2); Op(0x6c); Add(part + 1); ArrayGet(Scalars);
                    int ch = Save();
                    Get(ch); Add(-'0'); Number(10); Op(0x49); If(Int);
                    Get(ch); Add(-'0'); Else();
                    Get(ch); Number(32); Op(0x72); Add(-'a'); Tee(ch); Number(6); Op(0x4f); FailIf(5);
                    Get(ch); Add(10); End();
                    if (part == 0) { Number(4); Op(0x74); } else Op(0x72);
                }
                ArraySet(Octets);
            });
            Get(result);
        }

        private void Hex()
        {
            Raw(0); int input = Save(Ref);
            Length(input, Octets); int n = Save();
            Get(n); Number(Limit / 2); Op(0x4b); FailIf(5);
            Get(n); Number(2); Op(0x6c); int width = Save();
            Get(width); Add(1); NewArray(Scalars); int result = Save(Ref);
            As(result, Scalars); Number(0); Get(width); ArraySet(Scalars);
            Each(n, i =>
            {
                for (int part = 0; part < 2; part++)
                {
                    As(result, Scalars); Get(i); Number(2); Op(0x6c); Add(part + 1);
                    Element(input, i, Octets);
                    if (part == 0) { Number(4); Op(0x76); } else { Number(15); Op(0x71); }
                    int digit = Save();
                    Get(digit); Number(10); Op(0x49); If(Int); Get(digit); Add('0');
                    Else(); Get(digit); Add('a' - 10); End();
                    ArraySet(Scalars);
                }
            });
            Get(result);
        }
    }
}
