// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Give.Generated;
using Give.Generated.Values;

// Two readings surrounded by bytes outside the supplied window.
ReadOnlySpan<byte> storage = stackalloc byte[] { 0xFF, 0x85, 0x34, 0xFE, 0xF0, 2, 7, 0, 0xFF };
ReadOnlySpan<byte> remaining = storage[1..^1];

while (!remaining.IsEmpty)
{
    int status = Records.Run(remaining, out Reading reading);
    if (status != 0 || reading.consumed <= 0 || reading.consumed > remaining.Length)
        throw new InvalidDataException($"Cannot advance the sensor input (status {status}).");

    string quality = reading.hasQuality ? reading.quality.ToString() : "absent";
    Console.WriteLine($"Channel {reading.channel}, value {reading.measurement}, quality {quality}, consumed {reading.consumed}");
    remaining = remaining[reading.consumed..];
}

// The fourth byte exists in storage but is outside this span.
int truncated = Records.Run(storage.Slice(1, 3), out Reading incomplete);
if (truncated != 3 || incomplete.consumed != 0 || incomplete.channel != 0 ||
    incomplete.measurement != 0 || incomplete.hasQuality || incomplete.quality != 0)
    throw new InvalidDataException("Expected bounds failure and a cleared result.");
Console.WriteLine($"Truncated reading, status {truncated}");
