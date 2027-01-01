// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.Library;

public static partial class BrowserWasm
{
    private sealed partial class Writer
    {
        private const int Header = 44;

        private static int PortId(string port) => port switch
        {
            "bool" => 1, "int" => 2, "char" => 3, "text" => 4, "bytes" => 5,
            "bit" => 6, "sbyte" => 7, "byte" => 8, "short" => 9, "ushort" => 10,
            "uint" => 11, "long" => 12, "ulong" => 13, "lines" => 14,
            _ => throw Unsupported($"cannot encode column {port}")
        };

        private static int CellWidth(string port) => port switch
        {
            "bool" or "bit" => 1,
            "char" or "text" or "bytes" or "lines" => 4,
            _ => Integral.Width(port) / 8
        };

        private bool ColumnPrimitive(string name)
        {
            switch (name)
            {
                case "readPage": ColumnPage(PageAccess.Read); return true;
                case "decodePage": ColumnPage(PageAccess.Decode); return true;
                case "editRow": ColumnPage(PageAccess.Edit); return true;
                case "raw":
                    Test(0, Column); Op(0x45); If(); Get(0); Op(0x0f); End();
                    foreach (string candidate in columns.Keys)
                    {
                        Field(0, Column, 0); Number(PortId(candidate)); Op(0x46);
                        If(); Get(0); Host("encode." + candidate, "r"); Op(0x0f); End();
                    }
                    Op(0); return true;
                case "read32":
                    for (int part = 0; part < 4; part++)
                    {
                        As(0, Octets); Get(1); Add(part); ArrayGet(Octets);
                        if (part > 0) { Number(part * 8); Op(0x74, 0x72); }
                    }
                    return true;
                case "write32":
                    for (int part = 0; part < 4; part++)
                    {
                        As(0, Octets); Get(1); Add(part); Get(2);
                        if (part > 0) { Number(part * 8); Op(0x76); }
                        ArraySet(Octets);
                    }
                    return true;
            }
            if (name.StartsWith("decode.", StringComparison.Ordinal)) { DecodeColumn(name[7..]); return true; }
            if (name.StartsWith("encode.", StringComparison.Ordinal)) { EncodeColumn(name[7..]); return true; }
            if (!ColumnOperation.TryParse(name, out string op, out string port)) return false;
            Get(0); Host("decode." + port, "r"); int column = Save(Ref);
            Field(column, Column, 3); int count = Save();
            if (op == "ColumnCount") { Get(count); Box(); return true; }
            bool append = op == "ColumnAppend";
            int index = count;
            if (!append)
            {
                Value(1); index = Save();
                Get(index); Get(count); Op(0x4f); FailIf(3);
            }
            Field(column, Column, 2); int pages = Save(Ref);
            if (op == "ColumnGet")
            {
                Row(pages, index, count);
                if (port == "text") Host("DecodeUtf8", "r");
                if (port == "lines") Host("decodeLines", "r");
                return true;
            }
            EditColumn(port, append, column, count, index, pages);
            return true;
        }

        // Variable cells hold their encoded bytes. Check the new extent
        // before copying any pages, even when reusing an existing row.
        private void EditColumn(string port, bool append, int column, int count, int index, int pages)
        {
            int value = append ? 1 : 2;
            if (port == "text") { Get(value); Host("Utf8", "r"); value = Save(Ref); }
            if (port == "bytes") { Raw(value); value = Save(Ref); }
            if (port == "lines") { Get(value); Host("encodeLines", "r"); value = Save(Ref); }
            Field(column, Column, 1);
            if (append) Add(CellWidth(port));
            if (port is "text" or "bytes" or "lines")
            {
                if (!append) { Row(pages, index, count); Cast(Octets); Op(0xfb, 15, 0x6b); }
                Length(value, Octets); Op(0x6a);
            }
            int length = Save();
            Get(length); Number(Limit); Op(0x4b); FailIf(5);
            Get(count); if (append) Add(1);
            int next = Save();
            Number(PortId(port)); Get(length);
            Get(pages); Get(index); Get(next); Get(count); Get(value); Host("editRow", "riiir");
            Get(next); Struct(Column);
        }

        // A caller may supply arbitrary bytes. Validate the whole column,
        // including later cells, before trusting even its count or first row.
        private void DecodeColumn(string port)
        {
            int id = PortId(port);
            Test(0, Column); If();
            Field(0, Column, 0); Number(id); Op(0x47); FailIf(5);
            Get(0); Op(0x0f); End();
            if (usesPieces) { Raw(0); Set(0); }
            Length(0, Octets); int length = Save();
            Get(length); Number(Header); Op(0x49); FailIf(5);
            Data(Octets, columns[port]); int expected = Save(Ref);
            Number(Header - 4); int prefix = Save();
            Each(prefix, i =>
            {
                Element(0, i, Octets); Element(expected, i, Octets); Op(0x47); FailIf(5);
            });
            Get(0); Get(prefix); Host("read32", "ri", "i"); int n = Save();
            int width = CellWidth(port);
            Get(n); Get(length); Add(-Header); Number(width); Op(0x6e, 0x4b); FailIf(5);
            Number(Rows); NewArray(Cells); int pages = Save(Ref);
            Number(Header); int at = Save();
            int page = Local(Ref);
            Each(n, i =>
            {
                InPage(i); Op(0x45); If();
                Get(pages); Get(i); Get(n); Host("decodePage", "rii"); Set(page);
                End();
                Get(at); Add(width); Get(length); Op(0x4b); FailIf(5);
                if (width == 8)
                {
                    As(page, Cells); InPage(i);
                    Get(0); Get(at); Host("read32", "ri", "i"); Op(0xad);
                    Get(0); Get(at); Add(4); Host("read32", "ri", "i"); Op(0xad);
                    Long(32); Op(0x86, 0x84); Struct(WideWord); ArraySet(Cells);
                    Increment(at, width);
                    return;
                }
                if (width == 1) Element(0, at, Octets);
                else if (width == 2)
                {
                    Element(0, at, Octets);
                    As(0, Octets); Get(at); Add(1); ArrayGet(Octets); Number(8); Op(0x74, 0x72);
                }
                else { Get(0); Get(at); Host("read32", "ri", "i"); }
                if (port == "sbyte") Op(0xc0);
                if (port == "short") Op(0xc1);
                int value = Save();
                Increment(at, width);
                if (port is "bool" or "bit") { Get(value); Number(1); Op(0x4b); FailIf(5); }
                if (port == "char") CheckPoint(value, 5);
                As(page, Cells); InPage(i);
                if (port is "text" or "bytes" or "lines")
                {
                    Get(value); Get(length); Get(at); Op(0x6b, 0x4b); FailIf(5);
                    Get(value); NewArray(Octets); int row = Save(Ref);
                    As(row, Octets); Number(0); As(0, Octets); Get(at); Get(value); ArrayCopy(Octets);
                    if (port == "text") { Get(row); Host("DecodeUtf8", "r"); Drop(); }
                    if (port == "lines") { Get(row); Host("decodeLines", "r"); Drop(); }
                    Get(at); Get(value); Op(0x6a); Set(at);
                    Get(row);
                }
                else { Get(value); Box(); }
                ArraySet(Cells);
            });
            Get(at); Get(length); Op(0x47); FailIf(5);
            Number(id); Get(length); Get(pages); Get(n); Struct(Column);
        }

        private void EncodeColumn(string port)
        {
            Field(0, Column, 1); NewArray(Octets); int output = Save(Ref);
            Field(0, Column, 2); int pages = Save(Ref);
            Field(0, Column, 3); int n = Save();
            As(output, Octets); Number(0); Data(Octets, columns[port]); Number(0); Number(Header); ArrayCopy(Octets);
            Get(output); Number(Header - 4); Get(n); Host("write32", "rii", "");
            Number(Header); int at = Save();
            int page = Local(Ref);
            Each(n, i =>
            {
                InPage(i); Op(0x45); If();
                Get(pages); Get(i); Get(n); Host("readPage", "rii"); Set(page);
                End();
                As(page, Cells); InPage(i); ArrayGet(Cells); int value = Save(Ref);
                int width = CellWidth(port);
                if (width <= 2)
                {
                    for (int part = 0; part < width; part++)
                    {
                        As(output, Octets); Get(at); Value(value);
                        if (part != 0) { Number(8); Op(0x76); }
                        ArraySet(Octets); Increment(at);
                    }
                }
                else if (width == 8)
                {
                    for (int part = 0; part < 2; part++)
                    {
                        Get(output); Get(at); Field(value, WideWord, 0);
                        if (part != 0) { Long(32); Op(0x88); }
                        Op(0xa7); Host("write32", "rii", ""); Increment(at, 4);
                    }
                }
                else if (port is "int" or "uint" or "char")
                {
                    Get(output); Get(at); Value(value); Host("write32", "rii", ""); Increment(at, 4);
                }
                else
                {
                    Length(value, Octets); int size = Save();
                    Get(output); Get(at); Get(size); Host("write32", "rii", ""); Increment(at, 4);
                    As(output, Octets); Get(at); As(value, Octets); Number(0); Get(size); ArrayCopy(Octets);
                    Get(at); Get(size); Op(0x6a); Set(at);
                }
            });
            Get(output);
        }
    }
}
