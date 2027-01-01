// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Json;
using Give.Offline;
using Monad.Computation;
using Monad.MapExecution;

internal static class Cases
{
    // Reject runaway test output independently of the program's own failures.
    private sealed class Capture() : MemoryStream
    {
        private void Check(int count)
        {
            if (Length + count > 1 << 20) throw new IOException("Test output exceeds 1 MiB.");
        }
        public override void Write(ReadOnlySpan<byte> bytes) { Check(bytes.Length); base.Write(bytes); }
        public override void Write(byte[] bytes, int offset, int count) { Check(count); base.Write(bytes, offset, count); }
        public override void WriteByte(byte value) { Check(1); base.WriteByte(value); }
    }

    public static void Run(Session program, string path)
    {
        var document = JsonElement.Parse(Session.ReadFile(path, 1 << 20),
            new JsonDocumentOptions { AllowDuplicateProperties = false });
        if (document.GetPropertyCount() != 2 || document.GetProperty("schema").GetString() != "give.tests.v1" ||
            document.GetProperty("cases").GetArrayLength() is < 1 or > 256)
            throw new InvalidDataException("Expected 1..256 give.tests.v1 cases.");
        int number = 0;
        foreach (var item in document.GetProperty("cases").EnumerateArray())
        {
            number++;
            try { Check(program, item); }
            catch (Exception e) when (e is InvalidDataException or InvalidOperationException or IOException
                or KeyNotFoundException or FormatException)
            {
                throw new InvalidDataException($"{path}, case {number}: {e.Message}");
            }
        }
        Session.Info($"PASS {path} ({number} cases)");
    }

    private static void Check(Session program, JsonElement item)
    {
        if (item.GetPropertyCount() != (program.IsConsole ? 3 : 2)) throw new InvalidDataException("Invalid case fields.");
        string input = item.GetProperty("input").GetString() ?? throw new InvalidDataException("Missing input.");
        object? value = program.TakesInteger ? Integral.Read("int", input.Trim(' ', '\r', '\n', '\t')) : null;
        string expected;
        if (item.TryGetProperty("failure", out var failure))
        {
            expected = failure.GetString() ?? "";
            if (!Enum.IsDefined(typeof(ScalarFailure), expected)) throw new InvalidDataException("Unknown failure.");
        }
        else if (program.IsConsole)
        {
            var code = item.GetProperty("exit").GetInt32();
            if (code is < 0 or > 125) throw new InvalidDataException("Invalid exit.");
            expected = Integral.Format(code);
        }
        else
        {
            expected = item.GetProperty("value").GetString() ?? "";
            if (Integral.Format(Integral.Read("int", expected)) != expected)
                throw new InvalidDataException("Expected a canonical decimal value.");
        }
        string? output = program.IsConsole ? item.GetProperty("stdout").GetString()
            ?? throw new InvalidDataException("Missing stdout.") : null;
        using var bytes = new MemoryStream(Encoding.UTF8.GetBytes(input));
        using var capture = new Capture();
        string actual;
        try { actual = Integral.Format(program.Execute(value, bytes, capture)); }
        catch (Exception e) when (ScalarRunner.Classify(e) is { } fault) { actual = fault.ToString(); }
        if (expected != actual) throw new InvalidDataException($"Expected {expected}, got {actual}.");
        if (output != null && !capture.ToArray().AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(output)))
        {
            static string Describe(string text) => JsonSerializer.Serialize(text.Length > 120 ? text[..120] + "…" : text);
            throw new InvalidDataException($"Expected stdout {Describe(output)}, got {Describe(Encoding.UTF8.GetString(capture.ToArray()))}.");
        }
    }
}
