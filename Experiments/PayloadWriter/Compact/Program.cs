// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Give.Generated;
using Give.Generated.WriterValues;

ReadOnlySpan<byte> data = "Hi"u8;
Span<byte> result = stackalloc byte[8];
result.Fill(0xcc);
int status = Writer.Run(new Envelope(id: 300UL), data, result[1..], out int written);
Check(status == 0 && written == 5 &&
    result.SequenceEqual((ReadOnlySpan<byte>)[0xcc, 0xac, 0x02, 2, 0x48, 0x69, 0xcc, 0xcc]));
Console.WriteLine(Convert.ToHexString(result.Slice(1, written)));

// The longest identifier needs ten bytes and the payload size needs three.
var header = new Envelope(ulong.MaxValue);
byte[] payload = new byte[65536];
payload[0] = 0x61;
payload[^1] = 0x62;
byte[] output = new byte[payload.Length + 13];
Check(Writer.Run(header, payload, output.AsSpan(1), out written) == 6 && written == 0);
Check(output.AsSpan().IndexOfAnyExcept((byte)0) == -1);
Check(Writer.Run(header, payload, output, out written) == 0 && written == output.Length);
Check(output.AsSpan(0, 9).IndexOfAnyExcept((byte)0xff) == -1);
Check(output.AsSpan(9, 4).SequenceEqual((ReadOnlySpan<byte>)[1, 0x80, 0x80, 4]));
Check(output.AsSpan(13).SequenceEqual(payload));
Console.WriteLine($"Wrote {written} bytes for identifier {ulong.MaxValue}.");

static void Check(bool ok)
{
    if (!ok) throw new InvalidDataException("Unexpected compact message.");
}
