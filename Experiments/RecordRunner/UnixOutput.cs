// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.ComponentModel;
using System.Runtime.InteropServices;

// Write to the inherited open file description. A FileStream over a
// seekable fd uses positioned writes, leaving the parent's cursor behind.
// Opening a .NET Console writer can also initialize a terminal on stdin,
// even if stdout and stderr are redirected. Never own or close the fd.
internal sealed class UnixOutput(int descriptor) : Stream
{
    [DllImport("libc", EntryPoint = "write", SetLastError = true)]
    private static extern nint WriteNative(int fd, in byte first, nuint length);

    public override void Write(ReadOnlySpan<byte> bytes)
    {
        const int Interrupted = 4; // EINTR on Darwin and Linux
        while (!bytes.IsEmpty)
        {
            nint written = WriteNative(descriptor, in MemoryMarshal.GetReference(bytes), (nuint)bytes.Length);
            if (written < 0)
            {
                int error = Marshal.GetLastPInvokeError();
                if (error == Interrupted) continue;
                throw new IOException("Console write failed.", new Win32Exception(error));
            }
            if (written == 0) throw new IOException("Console write made no progress.");
            bytes = bytes[(int)written..];
        }
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        Write(buffer.AsSpan(offset, count));
    }

    public override void WriteByte(byte value) => Write([value]);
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
