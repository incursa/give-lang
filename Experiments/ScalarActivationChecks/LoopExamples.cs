// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class BlockLifetimeChecks
{
    private static void LoopExamples()
    {
        static EntryRunner Open(string entry, params string[] sources)
        {
            static SourceText Read(string file) =>
                new(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "loops", file)), file);
            var app = new GivePackage([.. sources.Select(Read)], entries: [entry]);
            var package = EntryPackage.Read(app.Model.Write());
            return new(package.Link([entry], [])[entry], (_, _) => throw new Exception("unexpected host"));
        }

        static void Expect(EntryRunner entry, object[] args, object expected, string label)
        {
            foreach (bool reference in new[] { true, false })
            {
                object result;
                try { result = reference ? entry.RunChecked(args) : entry.Run(args); }
                catch (Exception e) when (ScalarRunner.Classify(e) is { } failure) { result = failure; }
                Check(result.Equals(expected), $"{label}, checked={reference}, expected {expected}, got {result}");
            }
        }

        var orders = Open("Orders.main", "Orders.gv");
        Expect(orders, [0], 0, "empty orders");
        Expect(orders, [12], 5 * (12 * 13 / 2 - 1), "free first row");
        var bins = Open("Bins.Nested", "Bins.gv");
        Expect(bins, [5, 0], 0, "no bins");
        Expect(bins, [313, 3], 3 * 313 * 314 / 2, "repeated row capture");

        var sets = Open("Sets.PageCount", "Bitsets.gv", "BitOperations.gv");
        Expect(sets, [0, 0, 999], 0, "empty bitset");
        Expect(sets, [0, 2, 999], 27, "two intersected words");
        Expect(sets, [int.MaxValue, 1, 0], ScalarFailure.Overflow, "bit index overflow");

        var codec = Open("Single.main", "Single.gv", "BitOperations.gv", "Endian.gv",
            "TypedEndian.gv", "Reinterpret.gv", "VarInt.gv");
        // The empty first record takes five wire bytes. The next takes
        // eight, including a two-byte integer and two payload bytes.
        byte[] rows = new byte[82];
        rows[41] = 3;
        rows[42] = 128;
        rows[66] = 2;
        rows[67] = 0x34;
        rows[68] = 0x12;
        static ulong Mix(ulong hash, ulong value) => unchecked((hash ^ value) * 1099511628211UL);
        const ulong item = 3UL ^ 128UL ^ (2UL << 16) ^ 0x1234UL;
        ulong hash = Mix(Mix(Mix(Mix(14695981039346656037UL, 13), 0), item), 13);
        Expect(codec, [rows], hash, "wire length and ordered checksum");
        rows[66] = 16;
        Expect(codec, [rows], ScalarFailure.Contract, "oversized second payload");
        Expect(codec, [new byte[42]], ScalarFailure.Contract, "incomplete record");
    }
}
