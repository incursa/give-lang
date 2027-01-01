// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Targets;

public static class ChoiceWasm
{
    // The host has matched the signed comparison, literal fast arm and checked slow arm.
    public static byte[] Emit(int threshold, int fastValue)
    {
        const long ready = 1L << 32, blocked = 2L << 32, checkFailed = 3L << 32;
        List<byte> body = [0]; // No locals beyond the three parameters.

        void ReturnIf(long result)
        {
            body.AddRange([0x04, 0x40, 0x42]); // if (empty block type), i64.const
            Signed(body, result);
            body.AddRange([0x0f, 0x0b]); // return, end
        }

        // Return before inspecting either second-input parameter.
        body.AddRange([0x20, 0, 0x41]); // local.get number, i32.const
        Signed(body, threshold);
        body.Add(0x48); // i32.lt_s
        ReturnIf(ready | unchecked((uint)fastValue));

        body.AddRange([0x20, 1, 0x45]); // secondState == 0
        ReturnIf(0);
        body.AddRange([0x20, 1, 0x41, 1, 0x47]); // secondState != 1
        ReturnIf(blocked);

        body.AddRange([0x20, 2, 0x45]); // check fails only for zero
        ReturnIf(checkFailed);
        body.Add(0x42); // i64.const
        Signed(body, ready);
        // Zero-extension keeps negative i32 payloads out of the tag bits.
        body.AddRange([0x20, 2, 0xad, 0x84, 0x0b]); // local.get, i64.extend_i32_u, i64.or, end

        const byte i32 = 0x7f, i64 = 0x7e;
        List<byte> module = [0, 0x61, 0x73, 0x6d, 1, 0, 0, 0];
        void Section(byte id, List<byte> payload)
        {
            module.Add(id);
            Sized(module, payload);
        }

        Section(1, [1, 0x60, 3, i32, i32, i32, 1, i64]);
        Section(3, [1, 0]); // function 0 uses type 0
        Section(7, [1, 4, .. "poll"u8, 0, 0]);
        List<byte> code = [1];
        Sized(code, body);
        Section(10, code);
        return module.ToArray();
    }

    private static void Sized(List<byte> destination, List<byte> payload)
    {
        int length = payload.Count;
        while (length >= 0x80)
        {
            destination.Add((byte)((length & 0x7f) | 0x80));
            length >>= 7;
        }
        destination.Add((byte)length);
        destination.AddRange(payload);
    }

    private static void Signed(List<byte> bytes, long value)
    {
        // Both i32.const and i64.const use signed LEB128.
        while (true)
        {
            int chunk = (int)(value & 0x7f);
            value >>= 7;
            bool last = value == ((chunk & 0x40) == 0 ? 0 : -1);
            bytes.Add((byte)(last ? chunk : chunk | 0x80));
            if (last) return;
        }
    }
}
