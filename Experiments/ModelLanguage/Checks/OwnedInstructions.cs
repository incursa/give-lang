// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.ModelLanguage;

namespace ModelLanguageChecks;

internal static partial class Program
{
    // Independent examples for every new primitive opcode. In this small
    // shape all counts, type tags and references fit in one byte.
    private static void CheckInstructions()
    {
        string[] names = ["i32", "i64", "bool", "text", "bytes", "lines"];
        static byte TypeOf(object value) => value switch
        {
            int => 0, long => 1, bool => 2, string => 3, byte[] => 4, string[] => 5,
            _ => throw new InvalidOperationException()
        };
        static bool Same(object? value, object expected) => (value, expected) switch
        {
            (byte[] a, byte[] b) => a.SequenceEqual(b),
            (string[] a, string[] b) => a.SequenceEqual(b),
            _ => Equals(value, expected)
        };
        void Test(byte code, string name, object[] input, object expected)
        {
            string parameters = string.Join(", ", input.Select((v, i) => $"%{i + 1}: {names[TypeOf(v)]}"));
            byte count = (byte)input.Length, last = (byte)(count + 1), type = TypeOf(expected);
            byte[] refs = [.. Enumerable.Range(1, count).Select(i => (byte)i)];
            string arguments = string.Join(", ", refs.Select(i => $"%{i}"));
            var model = Assemble($"""
                give.model.0 checked.owned.1
                export X.f({parameters}) -> {names[type]}
                  %{last}: {names[type]} = {name}({arguments})
                  result %{last}
                end
                """);
            byte[] fixture = [.. "GML\0"u8, 2, 0, 0, 1, 3, .. "X.f"u8, 1, count, .. input.Select(TypeOf),
                type, 1, code, type, count, .. refs, last, 0];
            Require(CompactModel.Write(model).SequenceEqual(fixture), $"Changed instruction encoding for {name}.");
            foreach (var decoded in OwnedForms(model))
            foreach (bool guided in new[] { false, true })
            {
                var result = Execute(Pure(decoded, "X.f"), input, guided);
                Require(result.Fault == null && Same(result.Value, expected), $"Incorrect {name} ({result}).");
            }
        }

        Test(17, "not", [true], false);
        Test(18, "same", [long.MaxValue, long.MaxValue], true);
        Test(19, "different", [false, true], true);
        Test(20, "nonzero", [long.MinValue], 1);
        Test(21, "const64", [-1, 0], -4294967296L);
        Test(22, "div.checked", [-7, 2], -3);
        Test(23, "mod.checked", [long.MinValue, -1L], 0L);
        Test(24, "rotate.left", [int.MinValue, 1], 1);
        Test(25, "rotate.right", [1L, 1], long.MinValue);
        Test(26, "shl", [1, 31], int.MinValue);
        Test(27, "shr", [-2L, 1], -1L);
        Test(28, "ushr", [-1, 1], int.MaxValue);
        Test(29, "bit.and", [5, 3], 1);
        Test(30, "bit.or", [5L, 3L], 7L);
        Test(31, "bit.xor", [5, 3], 6);
        byte[] data = [0, 255];
        Test(32, "byte.checked", [255], new byte[] { 255 });
        Test(33, "byte.at", [data, 1], 255);
        Test(34, "byte.count", [data], 2);
        Test(35, "byte.replace", [data, 1, 3], new byte[] { 0, 3 });
        Test(36, "bytes.concat", [data, data], new byte[] { 0, 255, 0, 255 });
        Require(data is [0, 255], "Byte operations changed a caller buffer.");
        byte[] guitar = [240, 159, 142, 184];
        Test(37, "utf8", ["🎸"], guitar);
        Test(38, "utf8.decode", [guitar], "🎸");
        Test(39, "hex", [data], "00ff");
        Test(40, "unhex", ["00ff"], data);
        Test(41, "base64", [data], "AP8=");
        Test(42, "unbase64", ["AP8="], data);
        Test(43, "scalar", [0x1f3b8], "🎸");
        Test(44, "scalar.at", ["🎸x", 1], 120);
        Test(45, "scalar.count", ["🎸x"], 2);
        Test(46, "utf16.length", ["🎸x"], 3);
        Test(47, "trim", ["\t Ada \u00a0"], "Ada");
        Test(48, "concat", ["x", "\0"], "x\0");
        Test(49, "i32.parse", ["-2147483648"], int.MinValue);
        Test(50, "i32.format", [int.MaxValue], "2147483647");
        string[] lines = ["b", "a"];
        Test(51, "lines.split", ["b\r\na"], lines);
        Test(52, "lines.trim", [new[] { " b", "a\t" }], lines);
        Test(53, "lines.nonempty", [new[] { "", "b", "", "a" }], lines);
        Test(54, "lines.distinct", [new[] { "b", "a", "b" }], lines);
        Test(55, "lines.sort", [lines], new[] { "a", "b" });
        Test(56, "lines.reverse", [lines], new[] { "a", "b" });
        Test(57, "lines.join", [lines], "b\na");
        Test(58, "lines.append", [lines, lines], new[] { "b", "a", "b", "a" });
        Test(59, "lines.count", [lines], 2);
        Require(lines is ["b", "a"], "Line operations changed a caller array.");

        // The second field of X.P follows a nested two-leaf product. Its
        // projection is offset 2, never its declaration ordinal 1.
        var record = Assemble("""
            give.model.0 checked.owned.1
            record X.A(x: i32, y: i32)
            record X.P(a: X.A, b: text)
            export X.f(%1: i32, %2: text) -> text
              %3: X.A = make(%1, %1)
              %4: X.P = make(%3, %2)
              %5: text = field b(%4)
              result %5
            end
            """);
        byte[] compact = [.. "GML\0"u8, 2, 2,
            1, 88, 1, 65, 2, 1, 120, 0, 1, 121, 0,
            1, 88, 1, 80, 2, 1, 97, 6, 1, 98, 3,
            0, 1, 3, .. "X.f"u8, 1, 2, 0, 3, 3, 3,
            60, 6, 2, 1, 1, 60, 7, 2, 3, 2, 61, 3, 2, 1, 4, 5, 0];
        Require(CompactModel.Write(record).SequenceEqual(compact), "Changed nested record or projection encoding.");
        foreach (var decoded in OwnedForms(record))
        foreach (bool guided in new[] { false, true })
            Require(Execute(Pure(decoded, "X.f"), [42, "ok"], guided) == new Outcome("ok"), "Nested field offset.");
        Console.WriteLine("PASS owned instruction codes 17–61, independent bytes and both execution paths");
    }
}
