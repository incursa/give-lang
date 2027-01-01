// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Give.Generated;
using Give.Generated.Values;
using Give.Generated.WriterValues;

Span<byte> storage = stackalloc byte[10];
storage.Fill(0xCC);
Span<byte> destination = storage[1..^1];
var first = new Sample(channel: 5, measurement: 65076, hasQuality: true, quality: 240);
// This reading has no quality byte. The unused value is outside the byte range.
var second = new Sample(channel: 2, measurement: 7, hasQuality: false, quality: -1);

Check(Writer.Run(first, destination, out int n) == 0 && n == 4);
Check(Writer.Run(second, destination[n..(n + 3)], out int m) == 0 && m == 3);
ReadOnlySpan<byte> expected = [0xCC, 0x85, 0x34, 0xFE, 0xF0, 2, 7, 0, 0xCC, 0xCC];
Check(storage.SequenceEqual(expected));
Console.WriteLine(Convert.ToHexString(destination[..(n + m)]));

Check(Records.Run(destination[..(n + m)], out Reading a) == 0 && a.consumed == n &&
    a.channel == first.channel && a.measurement == first.measurement && a.hasQuality && a.quality == first.quality);
Check(Records.Run(destination[n..(n + m)], out Reading b) == 0 && b.consumed == m &&
    b.channel == second.channel && b.measurement == second.measurement && !b.hasQuality && b.quality == 0);
Console.WriteLine($"Read back {a.measurement} and {b.measurement}");

// Reuse a populated buffer. Even a late failure must preserve every byte.
Check(Writer.Run(first, destination[..3], out n) == 6 && n == 0 && storage.SequenceEqual(expected));
var invalid = new Sample(1, 0, true, 256);
Check(Writer.Run(invalid, destination, out n) == 1 && n == 0 && storage.SequenceEqual(expected));
Check(Writer.Run(invalid, destination[..1], out n) == 1 && n == 0 && storage.SequenceEqual(expected));
Check(Writer.Run(new Sample(128, 0, true, -1), destination, out n) == 4 && n == 0 && storage.SequenceEqual(expected));
Check(Writer.Run(first, destination[..4], out n) == 0 && n == 4 && storage.SequenceEqual(expected));
Console.WriteLine("Short buffer and invalid readings left storage unchanged. Retry succeeded.");

static void Check(bool ok)
{
    if (!ok) throw new InvalidDataException("Unexpected sensor result.");
}
