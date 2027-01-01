// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Monad.AcceleratorHost;

// The console stream can silently accept a write to a closed pipe.
// Check each write before starting another graph. The host inherits
// the standard output handle and must leave it open.
internal sealed class WindowsOutput : Stream
{
    private const int StdOutputHandle = -11;
    private readonly nint handle = GetStdHandle(StdOutputHandle);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint GetStdHandle(int id);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool WriteFile(nint handle, in byte first, int count, out int written, nint overlapped);

    public override void Write(ReadOnlySpan<byte> bytes)
    {
        while (!bytes.IsEmpty)
        {
            if (!WriteFile(handle, in MemoryMarshal.GetReference(bytes), bytes.Length, out int written, 0))
                throw new IOException("Console write failed.", new Win32Exception(Marshal.GetLastPInvokeError()));
            if (written == 0) throw new IOException("Console write made no progress.");
            bytes = bytes[written..];
        }
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        Write(buffer.AsSpan(offset, count));
    }

    public override void Flush() { }
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override bool CanRead => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
