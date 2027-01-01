// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Text;

namespace Monad.Runtime;

/// <summary>One UTF-8 reader per borrowed Console input stream. A line ends
/// at LF or CR. Skip an optional LF only when another read is demanded.</summary>
public sealed class ConsoleInput(Stream input)
{
    private bool afterCr, eof;
    private Rune? pending;

    public bool HasLine => Peek() != null;
    public int Read() => Take()?.Value ?? -1;

    public string ReadLine()
    {
        var line = new StringBuilder();
        int bytes = 0;
        Span<char> chars = stackalloc char[2];
        while (Take() is { } scalar)
        {
            if (scalar.Value == '\n') return line.ToString();
            bytes += scalar.Utf8SequenceLength;
            if (bytes > Library.MaxUnits)
                throw new InvalidDataException("Console input line exceeds 1 MiB.");
            line.Append(chars[..scalar.EncodeToUtf16(chars)]);
        }
        if (bytes == 0) throw new InvalidDataException("Console.ReadLine reached end of input.");
        return line.ToString();
    }

    private Rune? Take()
    {
        var next = Peek();
        pending = null;
        return next;
    }

    private Rune? Peek()
    {
        if (pending != null || eof) return pending;
        int next = input.ReadByte();
        // A bare CR submits immediately. Waiting to inspect the next
        // byte here could deadlock a prompt/response conversation.
        if (afterCr && next == '\n') next = input.ReadByte();
        afterCr = next == '\r';
        if (next < 0)
        {
            eof = true;
            return null;
        }
        if (next < 128) return pending = new Rune(afterCr ? '\n' : next);
        Span<byte> bytes = stackalloc byte[4];
        for (int length = 1; length <= bytes.Length && next >= 0; length++)
        {
            bytes[length - 1] = (byte)next;
            var status = Rune.DecodeFromUtf8(bytes[..length], out var rune, out _);
            if (status == OperationStatus.Done) return pending = rune;
            if (status != OperationStatus.NeedMoreData) break;
            next = input.ReadByte();
        }
        throw new InvalidDataException("Invalid UTF-8 in console input.");
    }
}
