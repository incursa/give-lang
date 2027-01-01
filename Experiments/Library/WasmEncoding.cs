// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Library;

internal static class WasmEncoding
{
    internal static void Leb(List<byte> bytes, long value, bool signed = false)
    {
        // A negative unsigned length or index would sign-extend indefinitely.
        if (!signed && value < 0)
            throw new InvalidDataException($"Wasm requires a nonnegative length or index, received {value}.");
        while (true)
        {
            int chunk = (int)(value & 127);
            value >>= 7;
            bool last = value == (signed && (chunk & 64) != 0 ? -1 : 0);
            bytes.Add((byte)(last ? chunk : chunk | 128));
            if (last) return;
        }
    }
}
