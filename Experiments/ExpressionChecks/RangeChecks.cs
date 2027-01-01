// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// Exercise proposed half-open byte ranges through ordinary Give functions.
// The host oracle uses System.Index and System.Range, independently of Offset.
internal static class RangeChecks
{
    public static void Run()
    {
        string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "ByteWindow.gv"));
        var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(source, "ByteWindow.gv")));
        if (result.Scalar == null || !result.Diagnostics.IsEmpty)
            throw new Exception(string.Join("\n", result.Diagnostics));
        var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(result.Scalar.Write()));
        var brackets = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "BracketWindow.gv")), "BracketWindow.gv")));
        if (brackets.Scalar == null) throw new Exception(string.Join("\n", brackets.Diagnostics));
        var indexed = ScalarPlan.Read(Encoding.UTF8.GetBytes(brackets.Scalar.Write()));
        int valid = 0, bounds = 0;
        foreach (int length in Enumerable.Range(0, 9))
        {
            byte[] buffer = [.. Enumerable.Range(0, length).Select(i => (byte)(255 - i))];
            int[] offsets = [int.MinValue, -1, .. Enumerable.Range(0, length + 2), int.MaxValue];
            var endpoints = offsets.SelectMany(n => new[] { (n, false), (n, true) }).ToArray();
            foreach (var (a, fromEndA) in endpoints)
            foreach (var (b, fromEndB) in endpoints)
            {
                byte[]? expected;
                try
                {
                    var range = new Range(new Index(a, fromEndA), new Index(b, fromEndB));
                    expected = buffer[range];
                    valid++;
                }
                catch (ArgumentOutOfRangeException) { expected = null; bounds++; }
                var request = new PublishedRecord("Request", new Dictionary<string, object>
                {
                    ["source"] = buffer, ["start"] = Endpoint(a, fromEndA), ["end"] = Endpoint(b, fromEndB)
                });
                foreach (var candidate in new[] { plan, indexed })
                foreach (bool guided in new[] { false, true })
                {
                    object actual;
                    try { actual = guided ? ScalarRunner.Run(candidate, request) : ScalarRunner.RunChecked(candidate, request); }
                    catch (Exception e) when (expected == null && ScalarRunner.Classify(e) == ScalarFailure.Bounds)
                    { continue; }
                    if (expected == null || actual is not byte[] bytes || !expected.SequenceEqual(bytes))
                        throw new Exception($"Incorrect slice of {length} at ({a},{fromEndA})..({b},{fromEndB})");
                    if (bytes.Length > 0 && ReferenceEquals(buffer, bytes))
                        throw new Exception("Aliased input");
                }
            }
        }
        // These controls use the normal failure classifier, including the
        // older ByteAt convention that saved artifacts must keep.
        Check("if (n == 0) { 7 } else { ByteAt(Slice(Byte(1), n, 2), 0) }", 0, 7);
        Check("ByteAt(Slice(Byte(1), n, 2), 0)", 0, ScalarFailure.Bounds);
        Check("ByteAt(Slice(Byte(1), n, 1), 0)", 0, 1);
        Check("ByteAt(Slice(Byte(1), n, 1), 0)", 1, ScalarFailure.Bounds);
        Check("ByteAt(Byte(1), n)", 1, ScalarFailure.InvalidValue);
        Check("ByteCount(Slice(Slice(Unhex(\"01020304\"), 1, 2), n, 0))", 2, 0);
        Check("ByteCount(Slice(Slice(Unhex(\"01020304\"), 1, 2), n, 0))", 3, ScalarFailure.Bounds);
        Check("ByteCount(Slice(Byte(1), n+1, 0))", int.MaxValue, ScalarFailure.Overflow);
        Check("Byte(7)[n]", 0, 7);
        Check("Unhex(\"10203040\")[^(n ^ 0 + 1)..][0]", 1, ScalarFailure.Bounds);
        Check("Unhex(\"10203040\")[^((n ^ 0) + 1)..][0]", 1, 48);
        Check("Byte(7)[^n]", 1, 7);
        Check("Byte(7)[n]", int.MinValue, ScalarFailure.Bounds);
        Check("Byte(7)[^n]", int.MinValue, ScalarFailure.Bounds);
        Check("Byte(7)[^n]", 0, ScalarFailure.Bounds);
        Check("ByteCount(Byte(7)[n..^0])", 1, 0);
        Check("ByteCount(Byte(7)[^n..])", int.MinValue, ScalarFailure.Bounds);
        Check("ByteCount(Byte(7)[..^n])", int.MinValue, ScalarFailure.Bounds);
        Check("ByteCount(Byte(7)[n..2147483647])", int.MinValue, ScalarFailure.Bounds);
        Check("ByteCount(Byte(7)[2147483647..n])", int.MinValue, ScalarFailure.Bounds);
        Check("ByteCount(Byte(7)[n + 1..])", int.MaxValue, ScalarFailure.Overflow);
        Check("Unhex(\"01020304\")[1..^1][..][^n]", 1, 3);
        Check("if (n == 0) { 7 } else { Byte(1)[^n] }", 0, 7);
        Console.WriteLine($"PASS byte window, {valid} valid and {bounds} bounds cases per mode, explicit and bracket syntax");
    }

    private static void Check(string expression, int input, object expected)
    {
        var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText($"int main(int n){{return {expression};}}")));
        var plan = result.Scalar ?? throw new Exception(string.Join("\n", result.Diagnostics));
        foreach (bool guided in new[] { false, true })
        {
            object value;
            try { value = guided ? ScalarRunner.Run(plan, input) : ScalarRunner.RunChecked(plan, input); }
            catch (Exception e) when (expected is ScalarFailure failure && ScalarRunner.Classify(e) == failure)
            { continue; }
            if (!value.Equals(expected)) throw new Exception($"{expression} gave {value}, expected {expected}");
        }
    }

    private static PublishedRecord Endpoint(int distance, bool fromEnd) =>
        new("Endpoint", new Dictionary<string, object> { ["fromEnd"] = fromEnd, ["distance"] = distance });
}
