// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Give.Generated;
using Give.Generated.WriterValues;

var metadata = new Message(channel: 5);
ReadOnlySpan<byte> sample = stackalloc byte[] { 0, 0x48, 0x69, 0 };
Span<byte> output = stackalloc byte[8];
output.Fill(0xcc);
int status = Writer.Run(metadata, sample[1..3], output[1..], out int written);
Check(status == 0 && written == 4 &&
    output.SequenceEqual((ReadOnlySpan<byte>)[0xcc, 5, 2, 0x48, 0x69, 0xcc, 0xcc, 0xcc]));
Console.WriteLine(Convert.ToHexString(output.Slice(1, written)));

// Three bytes of length follow the channel for a 64 KiB payload.
byte[] payload = new byte[65536];
payload[0] = 0x80;
payload[^1] = 0xff;
byte[] buffer = new byte[payload.Length + 4];
Check(Writer.Run(metadata, payload, buffer.AsSpan(1), out written) == 6 && written == 0);
Check(buffer.AsSpan().IndexOfAnyExcept((byte)0) == -1);
Check(Writer.Run(metadata, payload, buffer, out written) == 0 && written == buffer.Length);
Check(buffer.AsSpan(0, 4).SequenceEqual((ReadOnlySpan<byte>)[5, 0x80, 0x80, 4]));
Check(buffer.AsSpan(4).SequenceEqual(payload));
Console.WriteLine($"Wrote {written} bytes including {payload.Length} payload bytes.");

static void Check(bool ok)
{
    if (!ok) throw new InvalidDataException("Unexpected payload writer result.");
}
