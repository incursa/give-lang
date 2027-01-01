// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Json;
using Monad.MapExecution;

namespace Monad.Library;

// The CLI and the folder test command use the same binding, limits, input
// decoder and comparison. Neither route accepts a host or a supplied plan.
internal sealed class ComponentCases(GiveComponent<object, object> component, int? calls = null, int? visits = null)
{
    private const int OutputUnits = 8 << 20;
    private readonly IterationOptions options = new(visits ?? 100000);

    internal sealed record Difference(int Index, string Mode, string Path, string Expected, string Actual);

    internal byte[] Invoke(object input, bool fullyChecked, out string? failure)
    {
        ScalarResult<object> result;
        try
        {
            result = component.TryRun(input, fullyChecked, iterations: options,
                callLimit: calls ?? 65536, outputLimit: OutputUnits);
        }
        catch (Exception e) when (e is IterationLimitException or EntryCallLimitException)
        {
            throw new InvalidDataException($"Host limit in {component.Name}. {e.Message}", e);
        }
        if (result is ScalarResult<object>.Failure error)
        {
            failure = error.Kind.ToString();
            return [];
        }
        failure = null;
        return ComponentValues.Write(component.Output, ((ScalarResult<object>.Success)result).Value);
    }

    internal (int Count, Difference? Mismatch) Compare(JsonElement tests)
    {
        string name = component.Name;
        if (tests.ValueKind != JsonValueKind.Object || tests.GetPropertyCount() != 2 ||
            !tests.TryGetProperty("schema", out var schema) || schema.ValueKind != JsonValueKind.String ||
            !schema.ValueEquals("give.tests.v1") || !tests.TryGetProperty("cases", out var items) ||
            items.ValueKind != JsonValueKind.Array || items.GetArrayLength() is < 1 or > 256)
            throw new InvalidDataException("Expected 1..256 give.tests.v1 cases.");
        int index = 0;
        foreach (var item in items.EnumerateArray())
        {
            string label = $"{name} case {++index}";
            if (item.ValueKind != JsonValueKind.Object || item.GetPropertyCount() != 2 ||
                !item.TryGetProperty("input", out var raw))
                throw new InvalidDataException($"{label} requires input and one value or failure.");
            var input = ComponentValues.Read(component.Input, raw, label + " input");
            string? expectedFailure = null;
            byte[] expected = [];
            if (item.TryGetProperty("value", out var value))
            {
                var product = ComponentValues.Read(component.Output, value, label + " value");
                expected = ComponentValues.Write(component.Output, product);
            }
            else if (item.TryGetProperty("failure", out var failure) && failure.ValueKind == JsonValueKind.String &&
                     Enum.IsDefined(typeof(ScalarFailure), failure.GetString()!))
                expectedFailure = failure.GetString();
            else throw new InvalidDataException($"{label} requires a value or a named Give failure.");

            foreach (bool reference in new[] { true, false })
            {
                byte[] actual = Invoke(input, reference, out var actualFailure);
                if (actualFailure == expectedFailure && expected.AsSpan().SequenceEqual(actual)) continue;
                string mode = reference ? "checked" : "prepared";
                if (actualFailure != null || expectedFailure != null)
                    return (items.GetArrayLength(), new(index, mode, "outcome",
                        expectedFailure ?? Preview(expected), actualFailure ?? Preview(actual)));
                return (items.GetArrayLength(), Locate(index, mode, expected, actual));
            }
        }
        return (index, null);
    }

    private static string Preview(byte[] data) => data.Length <= 160 ? Encoding.UTF8.GetString(data) :
        Encoding.UTF8.GetString(data.AsSpan(0, 156)) + "...";

    // Both values have been validated against the same shape and written
    // in declaration order. Find the first different leaf, including the
    // case of a union. A large identical prefix should never hide an error.
    private static Difference Locate(int index, string mode, byte[] expected, byte[] actual)
    {
        var a = ComponentValues.Parse(expected);
        var b = ComponentValues.Parse(actual);
        string path = "value";
        while (a.ValueKind == b.ValueKind)
        {
            if (a.ValueKind == JsonValueKind.Array)
            {
                int n = a.GetArrayLength(), m = b.GetArrayLength();
                if (n != m) return new(index, mode, path + ".length", n.ToString(), m.ToString());
                // Use forward enumerators. Repeated numeric indexing on a
                // JsonElement array can rescan variable-sized children.
                var left = a.EnumerateArray();
                var right = b.EnumerateArray();
                int i = 0;
                while (left.MoveNext() && right.MoveNext() && JsonElement.DeepEquals(left.Current, right.Current)) i++;
                if (i == n) break;
                (a, b) = (left.Current, right.Current);
                path += $"[{i}]";
            }
            else if (a.ValueKind == JsonValueKind.Object)
            {
                var left = a.EnumerateObject();
                var right = b.EnumerateObject();
                while (left.MoveNext() && right.MoveNext() && JsonElement.DeepEquals(left.Current.Value, right.Current.Value)) { }
                if (!left.Current.NameEquals(right.Current.Name)) break;
                path += "." + left.Current.Name;
                (a, b) = (left.Current.Value, right.Current.Value);
            }
            else break;
        }
        // The writer escapes non-ASCII text. Take the same window from
        // both canonical JSON strings and include the first differing byte.
        string expectedText = a.GetRawText(), actualText = b.GetRawText();
        int common = 0;
        while (common < expectedText.Length && common < actualText.Length &&
               expectedText[common] == actualText[common]) common++;
        int offset = common < 140 ? 0 : common - 64;
        string Excerpt(string text)
        {
            int end = Math.Min(text.Length, offset + 154);
            return (offset == 0 ? "" : "...") + text[offset..end] + (end == text.Length ? "" : "...");
        }
        return new(index, mode, path, Excerpt(expectedText), Excerpt(actualText));
    }
}
