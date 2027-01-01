// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class PayloadWriterChecks
{
    private static void CompactWriter(SourceText[] sources, EntryRunner retained)
    {
        // Use the production files twice. The retained package binds source
        // units. The writer links a scalar consumer to the two libraries.
        var binary = GiveModule.Create("Give.Binary", [sources[1], sources[2]]);
        var samples = GiveModule.CreateWithImports("Samples", [sources[3]], [binary], new());
        var consumer = SyntaxTree.ParseGiveText(new SourceText(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Write.gv")), "Write.gv"));
        var analysis = samples.LinkWithImports(consumer, [binary], new()).Plan();
        var plan = analysis.Scalar ?? throw new Exception(string.Join(", ", analysis.Diagnostics));
        var write = Emit<ulong>(plan, maxStores: 20);

        // A pure frame with no 64 KiB application contract. Its two
        // canonical loops qualify for direct writing, including the length.
        var pair = binary.Link(SyntaxTree.ParseGiveText(new SourceText("""
            namespace Archive;
            import Give.Binary;
            public record Chunk { bytes data; ulong number; }
            public bytes main(Chunk x) {
                var first = WriteVarUInt64(x.number);
                var size = WriteVarUInt64((ulong)ByteCount(x.data));
                return ConcatBytes(first, ConcatBytes(size, x.data));
            }
            """, "Chunk.gv"))).Plan().Scalar!;
        var fast = Emit<ulong>(pair, maxStores: 4, expectedWidths: 2);

        var ids = new SortedSet<ulong> { 0, 1, 300, ulong.MaxValue - 1, ulong.MaxValue };
        for (int bits = 7; bits < 64; bits += 7)
        {
            ulong boundary = 1UL << bits;
            ids.Add(boundary - 1);
            ids.Add(boundary);
            ids.Add(boundary + 1);
        }
        foreach (int length in new[] { 0, 1, 2, 126, 127, 128, 129, 16383, 16384, 16385, 65535, 65536 })
        {
            byte[] data = Data(length);
            foreach (ulong id in ids)
            {
                byte[] expected = Compact(id, data);
                if (!expected.SequenceEqual((byte[])retained.RunChecked([id, data])))
                    throw new Exception($"Compact entry disagreement at {id}, {length}.");
                Check(plan, write, id, data, 0, expected);
                Check(pair, fast, id, data, 0, expected);
            }
        }
        Check(plan, write, 0UL, Data(65537), 4);
        var exact = Data(Monad.Runtime.Library.MaxUnits - 4);
        Check(pair, fast, 0UL, exact, 0, Compact(0, exact));
        Check(pair, fast, 128UL, exact, 5);
        Check(pair, fast, 0UL, Data(Monad.Runtime.Library.MaxUnits + 1), 5);
        Check(plan, write, ulong.MaxValue, Data(Monad.Runtime.Library.MaxUnits + 1), 5);

        // 10 bytes of identifier, two of size and 128 of payload. The
        // checked result decides overlap, not the maximum generated length.
        foreach (var run in new[] { write, fast })
        foreach (var (start, room, want) in new[] { (0, 140, 0), (0, 160, 0), (1, 140, 7),
            (140, 139, 6), (267, 140, 7), (268, 140, 0) })
        {
            var buffer = Data(410);
            var copy = buffer.ToArray();
            if (want == 0) Compact(ulong.MaxValue, copy[140..268]).CopyTo(copy, start);
            int status = run(ulong.MaxValue, buffer.AsSpan(140, 128), buffer.AsSpan(start, room), out int written);
            if (status != want || written != (want == 0 ? 140 : 0) || !copy.SequenceEqual(buffer))
                throw new Exception($"Compact aliasing failed at {start} with {room} bytes.");
        }
    }

    // Independent arithmetic reference. The library uses shifts and masks.
    private static byte[] Compact(ulong number, byte[] payload)
    {
        var result = new List<byte>();
        void Digits(ulong n)
        {
            while (n >= 128)
            {
                result.Add((byte)(128 + n % 128));
                n /= 128;
            }
            result.Add((byte)n);
        }
        Digits(number);
        Digits((ulong)payload.Length);
        result.AddRange(payload);
        return result.ToArray();
    }

    private static void WriterLoops()
    {
        const string input = "public record Item { int value; bytes payload; } public bytes main(Item m) ";
        // A different radix, visit count, nonempty UTF-8 seed and stop.
        var decimalDigits = Compile("namespace Test;" + input + """
            {
                var data = Utf8("é");
                var left = m.value;
                for (var i = 0; i < 4; i++) {
                    data = ConcatBytes(data, Byte(48 + left % 10));
                    left = left / 10;
                    if (left == 0) { break; }
                }
                return ConcatBytes(data, m.payload);
            }
            """);
        var digits = Emit<int>(decimalDigits, maxStores: 6);
        foreach (int n in new[] { 0, 1, 9, 10, 123, 7000, 12345, int.MaxValue })
        {
            byte[] tail = Data(3);
            byte[] expected = [0xc3, 0xa9, .. n.ToString(System.Globalization.CultureInfo.InvariantCulture)
                .Reverse().Take(4).Select(c => (byte)c), .. tail];
            Check(decimalDigits, digits, n, tail, 0, expected);
        }

        // Start with a borrowed prefix. At the exact size limit a skipped
        // suffix adds nothing. On a longer run the second append must fail
        // before demanding the third visit's division by zero.
        var seeded = Compile("namespace Test;" + input + """
            {
                var data = m.payload;
                var left = m.value;
                for (var i = 0; i < 3; i++) {
                    data = ConcatBytes(data, Byte(2 / (2 - i)));
                    left = left - 1;
                    if (left < 0) { break; }
                }
                return data;
            }
            """);
        var seededWriter = Emit<int>(seeded, maxStores: 3);
        var almostFull = Data(Monad.Runtime.Library.MaxUnits - 1);
        Check(seeded, seededWriter, 0, almostFull, 0, [.. almostFull, 1]);
        Check(seeded, seededWriter, 1, almostFull, 5);
        Check(seeded, seededWriter, 2, almostFull, 5);
        Check(seeded, seededWriter, 1, [9], 0, [9, 1, 2]);
        Check(seeded, seededWriter, 2, [9], 2);

        // When the suffix reads its own prefix we must keep the visit's
        // original value and size available for that second consumer.
        var counting = Compile("namespace Test;" + input + """
            {
                var data = Utf8("");
                var left = m.value;
                for (var i = 0; i < 4; i++) {
                    data = ConcatBytes(data, Byte(ByteCount(data)));
                    left = left - 1;
                    if (left == 0) { break; }
                }
                return ConcatBytes(data, m.payload);
            }
            """);
        var count = Emit(counting);
        Check(counting, count, 2, [9], 0, [0, 1, 9]);
        Check(counting, count, 4, [], 0, [0, 1, 2, 3]);

        // An inner break keeps that visit's byte. The next row must
        // capture its own index and start from the previous row's bytes.
        const string rows = "namespace Test;" + input + """
            {
                var data = Utf8("");
                for (var i = 0; i < 2; i++) {
                    if (i == 0 && m.value < 0) { continue; }
                    for (var j = 0; j < 2; j++) {
                        data = ConcatBytes(data, Byte(10 * i + j));
                        if (j == 0 && m.value == i) { break; }
                    }
                    if (m.value == 0) { break; }
                }
                return ConcatBytes(data, m.payload);
            }
            """;
        var nested = Compile(rows);
        if (!nested.Functions.Values.Any(f => f.Steps.Any(s => Iteration.StepName(s.Activity.Name) != null)))
            throw new Exception("Expected a nested loop in the writer plan.");
        var grid = Emit(nested);
        Check(nested, grid, -1, [9], 0, [10, 11, 9]);
        Check(nested, grid, 0, [9], 0, [0, 9]);
        Check(nested, grid, 1, [9], 0, [0, 1, 10, 9]);
        Check(nested, grid, 2, [9], 0, [0, 1, 10, 11, 9]);

        // Only the very last cell would produce 256. A break can skip it.
        // Otherwise Check verifies zero writes even with room for the prefix.
        var lastFault = Compile(rows.Replace("10 * i + j", "245 + 10 * i + j"));
        var shifted = Emit(lastFault);
        Check(lastFault, shifted, 0, [9], 0, [245, 9]);
        Check(lastFault, shifted, 1, [9], 0, [245, 246, 255, 9]);
        Check(lastFault, shifted, 2, [9], 1);
        Check(lastFault, shifted, -1, [9], 1);

        // The same append with an extra, mandatory predecessor. Give's
        // conditional digit omits the division for positive inputs. An
        // independently edited plan demands it even on that branch.
        var contingent = Compile("namespace Test;" + input + """
            {
                var data = Utf8("");
                var left = m.value;
                for (var i = 0; i < 4; i++) {
                    var trap = 1 / (i - 1);
                    var digit = if (left < 0) { trap } else { i };
                    data = ConcatBytes(data, Byte(digit));
                    left = left - 1;
                    if (left == 0) { break; }
                }
                return ConcatBytes(data, m.payload);
            }
            """);
        Check(contingent, Emit(contingent), 2, [9], 0, [0, 1, 9]);
        var (name, step) = contingent.Functions.Single();
        var division = step.Steps.Single(s => s.Activity.Name == "Div").Activity;
        if (!division.Guards.IsEmpty) throw new Exception("Need a dormant unguarded division.");
        var orderedStep = Plan.Create([.. step.Steps.Select(s => s.Activity.Name == "ConcatBytes"
            ? s.Activity with { After = [.. s.Activity.After, division.Id] } : s.Activity)], step.Result);
        var ordered = new ScalarPlan(contingent.Body, [new(name, orderedStep)]);
        var after = Emit(ordered);
        Check(ordered, after, 1, [9], 0, [0, 9]);
        Check(ordered, after, 2, [9], 2);

        // The byte for visit zero fails, but its field is lazy. A later
        // stopping signal can preempt it, even on the final allowed visit.
        var faults = Compile("namespace Test;" + input + """
            {
                var data = Utf8("");
                var left = m.value;
                for (var i = 0; i < 3; i++) {
                    data = ConcatBytes(data, Byte(300 + i));
                    left = left / (m.value - i);
                    if (left == 0) { break; }
                }
                return if (m.value < 0) { m.payload } else { ConcatBytes(data, m.payload) };
            }
            """);
        var control = Emit(faults);
        Check(faults, control, -1, [2], 0, [2]);
        Check(faults, control, 0, [], 2);
        Check(faults, control, 1, [], 2);
        Check(faults, control, 2, [], 2);
        Check(faults, control, 3, [], 1);

        const string append = "{var b=Utf8(\"\");for(var i=0;i<BOUND;i++){b=ConcatBytes(b,Byte(i));}return ConcatBytes(b,m.payload);}";
        Reject(input + append.Replace("BOUND", "m.value"));
        Reject(input + append.Replace("BOUND", "2147483647"), "GV3011");
        var empty = Compile("namespace Test;" + input + append.Replace("BOUND", "0"));
        Check(empty, Emit(empty), 0, [1, 2], 0, [1, 2]);
    }
}
