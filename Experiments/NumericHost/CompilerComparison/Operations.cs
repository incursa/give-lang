// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace CompilerComparison;

// Only the comparison host and the persisted compiler reference this assembly.
// Neither needs a model reader, the reference frontend or the checked runner.
public abstract class Compiler
{
    public abstract string ModelHash();
    public abstract byte[] Compile(string source);
    public abstract int ErrorOffset(string source);
}

// The closed compiler uses integer flags and scalar character values. Keep
// private column snapshots separate from the bytes returned to the editor.
public static class Operations
{
    private static int Number(object value) => (int)value;
    private static int Flag(bool value) => value ? 1 : 0;

    public static object Same(object x, object y) => Flag(Equals(x, y));
    public static object Different(object x, object y) => Flag(!Equals(x, y));
    public static void Require(object test)
    {
        if (Number(test) == 0) throw new InvalidDataException("Compiler requirement failed.");
    }
    public static object Mod(object x, object y) => (int)((long)Number(x) % Number(y));
    public static object Shr(object x, object y) => Number(y) is >= 0 and < 32
        ? Number(x) >> Number(y) : throw new ArgumentOutOfRangeException(nameof(y));
    public static object Character(object x) =>
        Rune.IsValid(Number(x)) ? x : throw new ArgumentOutOfRangeException(nameof(x));
    public static object FormatInt(object x) => Number(x).ToString(CultureInfo.InvariantCulture);
    public static object FormatPrimitive(object x) => char.ConvertFromUtf32(Number(x));
    public static object Concat(object x, object y) => (string)x + (string)y;
    public static object Length(object x) => ((string)x).Length;
    public static object CodePointCount(object x)
    {
        int count = 0;
        foreach (var _ in ((string)x).EnumerateRunes()) count++;
        return count;
    }

    private static int Offset(string text, int index)
    {
        int offset = 0;
        foreach (var scalar in text.EnumerateRunes())
        {
            if (index-- == 0) return offset;
            offset += scalar.Utf16SequenceLength;
        }
        return index == 0 ? offset : throw new ArgumentOutOfRangeException(nameof(index));
    }

    public static object CodePointAt(object x, object y) =>
        char.ConvertToUtf32((string)x, Offset((string)x, Number(y)));
    public static object CodePointRange(object x, object y, object z) =>
        ((string)x)[Offset((string)x, Number(y))..Offset((string)x, Number(z))];
    public static object Byte(object x) => new byte[] { checked((byte)Number(x)) };
    public static object ByteCount(object x) => ((byte[])x).Length;
    public static object Utf8(object x) => Encoding.UTF8.GetBytes((string)x);
    public static object Unhex(object x) => Convert.FromHexString((string)x);
    public static object ConcatBytes(object x, object y) => (byte[])[.. (byte[])x, .. (byte[])y];

    public static object CountAppend(object count, object capacity) =>
        Number(count) < Number(capacity) ? checked(Number(count) + 1) : throw new InvalidDataException("Column full.");
    public static object CountReplace(object count, object index) =>
        Number(index) >= 0 && Number(index) < Number(count) ? count : throw new IndexOutOfRangeException();
    public static object ColumnAppend(object x, object y) => (object[])[.. (object[])x, y];
    public static object ColumnCount(object x) => ((object[])x).Length;
    public static object ColumnGet(object x, object y) => ((object[])x)[Number(y)];
    public static object ColumnSet(object x, object y, object z)
    {
        var copy = (object[])((object[])x).Clone();
        copy[Number(y)] = z;
        return copy;
    }

    // Capture the producer, not its current value. Passing an argument or
    // creating a record must not force a fault the consumer never needs.
    private sealed record Product(object[] Fields);
    public static object ProductOf(object[] fields) => new Product(fields);
    public static object Defer(object[] frame, Func<object[], object> producer) =>
        new Lazy<object>(() => producer(frame), isThreadSafe: false);
    public static object Force(object value) => value is Lazy<object> lazy ? lazy.Value : value;
    public static object Project(object product, int index) => Force(((Product)product).Fields[index]);
    public static void Complete(object value)
    {
        if (value is Product product)
            foreach (object field in product.Fields) Complete(Force(field));
    }

    // The step signature is (state, index or scalar, captures...). A range's
    // exclusive upper bound is also its first capture.
    public static object Iterate(object[] inputs, Func<object[], object[]> step) =>
        Visit(inputs, step, 0, Number(inputs[0]), null);
    public static object IterateRange(object[] inputs, Func<object[], object[]> step) =>
        Visit(inputs, step, Number(inputs[0]), Number(inputs[2]), null);
    public static object IterateText(object[] inputs, Func<object[], object[]> step) =>
        Visit(inputs, step, 0, ((string)inputs[0]).Length, (string)inputs[0]);

    private static object Visit(object[] inputs, Func<object[], object[]> step, int first, int limit, string? text)
    {
        object state = inputs[1];
        for (int i = first; i < limit;)
        {
            // A delayed field can still refer to an earlier iteration.
            var args = (object[])inputs.Clone();
            args[0] = state;
            if (text == null) args[1] = i++;
            else
            {
                var scalar = Rune.GetRuneAt(text, i);
                args[1] = scalar.Value;
                i += scalar.Utf16SequenceLength;
            }
            object[] result = step(args);
            state = result[1];
            if (Number(result[0]) != 0) break;
        }
        return state;
    }
}
