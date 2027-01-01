// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;

try
{
#if COMPILED
    if (args.Length != 0) throw new InvalidDataException("Provide comma-separated integer rows on stdin.");
    const string unsigned = PublishedCells.Unsigned;
    if (unsigned.Length is < 1 or > 65 || unsigned.AsSpan().ContainsAnyExcept('0', '1'))
        throw new InvalidDataException("Expected one signedness flag per numeric input and one for the result.");
    static int Run(long[] input, out long result) => Give.Generated.Numeric.Run(input, out result);
#else
    if (args.Length != 1) throw new InvalidDataException("Expected a checked scalar plan.");
    var reference = new Checked(args[0]);
    string unsigned = reference.Unsigned;
    int Run(long[] input, out long result) => reference.Run(input, out result);
#endif
    // Bound storage even if a malformed line has no terminator. Emit a single
    // invalid-input outcome and resynchronize at the next line.
    using var input = Console.OpenStandardInput();
    var bytes = new byte[8192];
    var line = new byte[2049];
    // The synchronous kernel snapshots its inputs. Reuse the transport array
    // only after a complete row has overwritten every cell.
    var cells = new long[unsigned.Length - 1];
    int length = 0;
    int count;
    while ((count = input.Read(bytes)) != 0)
    {
        foreach (byte b in bytes.AsSpan(0, count))
        {
            if (b == '\n') { Row(); length = 0; }
            else if (length < line.Length) line[length++] = b;
            else length = line.Length + 1;
        }
    }
    if (length > 0) Row();
    return 0;

    // One flag per input followed by the result flag. The kernel takes
    // raw 64-bit cells, but CSV always uses the declared mathematical value.
    static bool Parse(ReadOnlySpan<byte> field, bool isUnsigned, out long value)
    {
        const NumberStyles style = NumberStyles.AllowLeadingSign;
        if (!isUnsigned) return long.TryParse(field, style, CultureInfo.InvariantCulture, out value);
        bool valid = ulong.TryParse(field, style, CultureInfo.InvariantCulture, out ulong word);
        value = unchecked((long)word);
        return valid;
    }

    void Row()
    {
        if (length > 0 && length <= line.Length && line[length - 1] == '\r') length--;
        if (length > 2048) { Console.WriteLine("5,0"); return; }
        var row = line.AsSpan(0, length);
        int arity = row.IsEmpty ? 0 : row.Count((byte)',') + 1;
        if (arity != cells.Length) { Console.WriteLine("5,0"); return; }
        for (int i = 0; i < cells.Length; i++)
        {
            int end = row.IndexOf((byte)',');
            var field = end < 0 ? row : row[..end];
            if (field.Contains((byte)0) || !Parse(field, unsigned[i] == '1', out cells[i]))
            {
                Console.WriteLine("5,0");
                return;
            }
            if (end >= 0) row = row[(end + 1)..];
        }
        int status = Run(cells, out long result);
        Console.WriteLine(unsigned[^1] == '1'
            ? string.Create(CultureInfo.InvariantCulture, $"{status},{unchecked((ulong)result)}")
            : string.Create(CultureInfo.InvariantCulture, $"{status},{result}"));
    }
}
catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}
