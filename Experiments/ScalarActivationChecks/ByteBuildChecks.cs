// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using Bcl = Monad.Runtime.Library;

internal static class ByteBuildChecks
{
    private static int checks;
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("Byte construction: " + label);
        checks++;
    }
    private static T Throws<T>(Action use) where T : Exception
    {
        try { use(); }
        catch (T error) { checks++; return error; }
        throw new Exception($"Byte construction: expected {typeof(T).Name}");
    }

    internal static void Run()
    {
        Growth();
        RandomAccess();
        Programs();
        Console.WriteLine($"PASS immutable byte construction {checks} checks");
    }

    private static void Growth()
    {
        var work = new ByteConstruction();
        object packet = Array.Empty<byte>();
        var octets = Enumerable.Range(0, 251).Select(i => new byte[] { (byte)i }).ToArray();
        var saved = new List<(object Packet, int Size)>();
        for (int i = 0; i < Bcl.MaxUnits; ++i)
        {
            if (i % 65537 == 0) saved.Add((packet, i));
            var b = octets[i % octets.Length];
            packet = (i & 1) == 0 ? BytePieces.Join(packet, b, work) : BytePieces.Join(b, packet, work);
        }
        saved.Add((packet, Bcl.MaxUnits));
        Check(work.Joins == Bcl.MaxUnits && work.PackedBytes <= BytePieces.PageSize * work.Joins &&
            work.Finishes == 0, "both ends copy at most one page");
        foreach (var (mark, size) in saved)
        {
            byte[] bytes = mark is byte[] raw ? raw : ((BytePieces)mark).ToArray();
            int center = size / 2;
            Check(bytes.Length == size && (mark is not BytePieces p || p.Height < 32), "bounded index");
            for (int i = 0; i < size; i++)
            {
                int at = i % 2 == 0 ? center + i / 2 : center - i / 2 - 1;
                if (bytes[at] != i % 251) throw new Exception("Old prefix was modified");
            }
        }
        var whole = (BytePieces)packet;
        Throws<InvalidDataException>(() => BytePieces.Join(whole, octets[0]));
        Throws<InvalidDataException>(() => BytePieces.Join(octets[0], whole));
        Throws<InvalidDataException>(() => BytePieces.Replace(whole, -1, 256));
        Throws<InvalidDataException>(() => BytePieces.Replace(whole, Bcl.MaxUnits, 256));
        Throws<OverflowException>(() => BytePieces.Replace(whole, 0, 256));
        Throws<ArgumentOutOfRangeException>(() => whole.Slice(1, int.MaxValue));
        Throws<ArgumentOutOfRangeException>(() => whole.Slice(int.MaxValue, 1));
        Check(whole.Slice(whole.Length, 0) is ReadOnlyMemory<byte> { IsEmpty: true }, "empty at end");
        var changed = (BytePieces)BytePieces.Replace(whole, 42, whole.At(42) ^ 255, work);
        Check(changed.At(42) == (whole.At(42) ^ 255) && work.Replacements == 1, "copy one byte");
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Check(Throws<OperationCanceledException>(() => whole.ToArray(stop.Token)).CancellationToken == stop.Token,
            "canceled materialization");
        var range = (BytePieces.Window)whole.Slice(11, 999);
        Throws<InvalidDataException>(() => range.At(range.Length));
        Throws<ArgumentOutOfRangeException>(() => range.Slice(-1, 1));
        Throws<ArgumentOutOfRangeException>(() => range.Slice(0, 1000));
        using var it = new IterationCursor(new(default, new(11)), "Window", range);
        for (int i = 0; i < 11; ++i)
            Check(it.MoveNext(out var value) && (int)value == whole.At(i + 11), "cursor page boundary");
        Throws<IterationLimitException>(() => it.MoveNext(out _));
    }

    private static void RandomAccess()
    {
        var random = new Random(351078);
        byte[] Bytes(int n) { var data = new byte[n]; random.NextBytes(data); return data; }
        byte[] expected = Bytes(65537);
        object packet = expected.ToArray();
        var work = new ByteConstruction();
        var history = new List<(object Packet, byte[] Data)>();
        for (int i = 0; i < 8192; ++i)
        {
            if (i % 256 == 0) history.Add((packet, expected.ToArray()));
            int index = random.Next(expected.Length);
            var b = (byte)random.Next(256);
            packet = BytePieces.Replace(packet, index, b, work);
            expected[index] = b;
            if (i % 17 == 0)
            {
                byte[] a = Bytes(random.Next(90)), c = Bytes(random.Next(252));
                var add = BytePieces.Join(a, c, work);
                bool before = random.Next(2) == 0;
                packet = before ? BytePieces.Join(add, packet, work) : BytePieces.Join(packet, add, work);
                expected = before ? [.. a, .. c, .. expected] : [.. expected, .. a, .. c];
            }
            if (packet is not BytePieces value) continue;
            int first = random.Next(expected.Length), length = random.Next(Math.Min(180, expected.Length - first) + 1);
            var slice = value.Slice(first, length);
            var data = slice is BytePieces.Window w ? w.Retain(default, null) : ((ReadOnlyMemory<byte>)slice).ToArray();
            Check(data.AsSpan().SequenceEqual(expected.AsSpan(first, length)) && value.Height < 32 &&
                value.At(index) == expected[index], "random window and patch");
        }
        history.Add((packet, expected));
        foreach (var (old, data) in history)
            Check((old is byte[] array ? array : ((BytePieces)old).ToArray()).AsSpan().SequenceEqual(data),
                "independent history");
        Check(work.PackedBytes <= BytePieces.PageSize * (work.Replacements + work.Joins) && work.Finishes == 0,
            "no eager flatten");
    }

    private static void Programs()
    {
        ScalarPlan Test(string function, params (byte[] Input, object Result)[] cases)
        {
            var file = new SourceText("namespace Wire; public " + function, "Wire.gv");
            var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(file));
            if (result.Scalar == null) throw new Exception(function + "\n" + string.Join("\n", result.Diagnostics));
            var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(result.Scalar.Write()));
            var package = EntryPackage.Read(new GivePackage([file], entries: ["Wire.main"]).Model.Write());
            var entry = package.Link(["Wire.main"], [])["Wire.main"];
            var runner = new EntryRunner(entry, (_, _) => throw new Exception());
            var asyncRunner = new AsyncEntryRunner(entry, (_, _, _) => throw new Exception());
            foreach (var (input, expected) in cases)
            {
                byte[] snapshot = input.ToArray();
                void Verify(Func<object> run)
                {
                    object value;
                    try { value = run(); }
                    catch (Exception error) when (ScalarRunner.Classify(error) is { } fault) { value = fault; }
                    if (value is byte[] bytes && expected is byte[] answer)
                    {
                        Check(bytes.SequenceEqual(answer), function);
                        if (bytes.Length > 0) bytes[0] ^= 255;
                    }
                    else Check(expected.Equals(value), function + " got " + value);
                    Check(input.SequenceEqual(snapshot), "input isolation");
                }
                Verify(() => ScalarRunner.RunChecked(plan, input));
                Verify(() => ScalarRunner.Run(plan, input));
                Verify(() => runner.RunChecked([input]));
                Verify(() => runner.Run([input]));
                Verify(() => asyncRunner.RunCheckedAsync([input]).GetAwaiter().GetResult());
                Verify(() => asyncRunner.RunAsync([input]).GetAwaiter().GetResult());
            }
            return plan;
        }

        byte[] packet = Enumerable.Range(0, 1024).Select(x => (byte)(x % 251)).ToArray();
        var framed = Test("""
            bytes main(bytes payload) {
                var frame = Utf8("...");
                foreach (var b in payload) { frame = ConcatBytes(frame, Byte(b)); }
                return ReplaceByte(frame, 0, ByteCount(payload) % 251);
            }
            """, ([], new byte[] { 0, 46, 46 }), (packet, (byte[])[20, 46, 46, .. packet]));
        var counts = new ByteConstruction();
        var session = new IterationSession(default, new(packet.Length)) { ByteWork = counts };
        var output = (byte[])ScalarRunner.RunWithProof(framed, packet, null, session);
        Check(output.Length == 1027 && counts.Joins == 1024 && counts.Finishes == 1 &&
            counts.FinishedBytes == 1027 && counts.Replacements == 1, "one final output");
        Throws<IterationLimitException>(() => ScalarRunner.Run(framed, packet, default, new(1023)));
        var trace = ScalarRunner.TraceChecked(framed, packet[..65]);
        Check(!trace.Truncated && trace.Events[^1].Value == "68 bytes" &&
            trace.Events.Count(e => e.Operation == "ConcatBytes") == 65, "exact recorded operations");
        byte[] doubled = [.. packet, .. packet];
        Test("bytes main(bytes a) { var b = ConcatBytes(a,a); return Retain(Slice(Slice(b,5,2017),17,1090)); }",
            (packet, doubled[22..1112]), ([], ScalarFailure.Bounds));
        Test("int main(bytes a) { var b=ConcatBytes(a,a); var n=0; foreach(var x in b){ n+=x; } return n; }",
            (packet, doubled.Sum(x => (int)x)), ([], 0));
        Test("int main(bytes a) { var b=ConcatBytes(a,a); return ByteCount(Slice(b,11,1536))+ByteAt(b,1024); }",
            (packet, 1536), ([], ScalarFailure.Bounds));
        Test("int main(bytes a) { var b=ConcatBytes(a,a); return ByteAt(Slice(b,11,1536),1536); }",
            (packet, ScalarFailure.InvalidValue));
        Test("int main(bytes a) { var b=ConcatBytes(a,a); return ByteAt(ReplaceByte(b,1024,42),1024)+ByteAt(b,1024); }",
            (packet, 42), ([], ScalarFailure.InvalidValue));
        Test("int main(bytes a) { return ByteCount(ReplaceByte(ConcatBytes(a,a),0,256)); }",
            (packet, ScalarFailure.Overflow), ([], ScalarFailure.InvalidValue));
        Test("bytes main(bytes a) { return Recover(ReplaceByte(ConcatBytes(a,a),0,256),a); }", (packet, packet));
        Test("int main(bytes a) { return ByteCount(ConcatBytes(a,a)); }",
            (new byte[Bcl.MaxUnits / 2], Bcl.MaxUnits), (new byte[Bcl.MaxUnits / 2 + 1], ScalarFailure.InvalidValue));
        Test("int main(bytes a) { return Recover(ByteCount(ConcatBytes(a,a)),77); }",
            (new byte[Bcl.MaxUnits / 2 + 1], 77));

        byte[] text = Encoding.UTF8.GetBytes("\uFEFFa📐b\0");
        var field = Test("string main(bytes a) { return DecodeUtf8(Retain(Slice(a, 1, ByteCount(a)-2))); }",
            ((byte[])[255, .. text, 193], "\uFEFFa📐b\0"), ([255,255], ""),
            ([255,0xf0,0x9f,0x92,255], ScalarFailure.InvalidValue), ([0], ScalarFailure.Bounds));
        byte[] raw = [255, .. text, 193];
        var rangeCounts = new ByteConstruction();
        object ConvertField(ScalarPlan code) =>
            ScalarRunner.RunWithProof(code, raw, null, new(default, null) { ByteWork = rangeCounts });
        Check(ConvertField(field).Equals("\uFEFFa📐b\0") && rangeCounts.BorrowedBytes == text.Length,
            "borrow just the contiguous field");
        var encoded = Test("""
            string main(bytes a) {
                var field=Retain(Slice(a, 1, ByteCount(a)-2));
                return Hex(field) + Base64(field);
            }
            """, (raw, Convert.ToHexStringLower(text) + Convert.ToBase64String(text)));
        ConvertField(encoded);
        Check(rangeCounts.BorrowedBytes == 2 * text.Length, "one borrow for both encoders");
        var escaped = Test("bytes main(bytes a) { return Retain(Slice(a, 1, ByteCount(a)-2)); }", (raw, text));
        var copy = (byte[])ConvertField(escaped);
        Check(copy.SequenceEqual(text) && rangeCounts.BorrowedBytes == 2 * text.Length, "returned Retain owns bytes");
        var index = Test("""
            string main(bytes a) {
                var field=Retain(Slice(a, 1, ByteCount(a)-2));
                return Hex(field) + FormatInt(ByteCount(field));
            }
            """, (raw, Convert.ToHexStringLower(text) + text.Length));
        ConvertField(index);
        Check(rangeCounts.BorrowedBytes == 2 * text.Length, "mixed uses retain an owned snapshot");
        Test("string main(bytes a) { return Recover(DecodeUtf8(Retain(Slice(a,1,2))),\"bad\"); }",
            ([0, 195, 153], "Ù"), ([0, 195, 0], "bad"), ([], "bad"));
        Test("string main(bytes a) { return Hex(Retain(Slice(a,0,ByteCount(a)))); }",
            (new byte[Bcl.MaxUnits / 2 + 1], ScalarFailure.InvalidValue));
        Test("string main(bytes a) { return Base64(Retain(Slice(a,0,ByteCount(a)))); }",
            (new byte[3 * Bcl.MaxUnits / 4 + 1], ScalarFailure.InvalidValue));
        Test("string main(bytes a) { return DecodeUtf8(ConcatBytes(a,a)); }",
            (Encoding.UTF8.GetBytes(new string('a', 81)), new string('a', 162)), ([255, 255], ScalarFailure.InvalidValue));
    }
}
