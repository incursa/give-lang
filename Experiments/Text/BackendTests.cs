// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

namespace Monad.Text;

internal static class BackendTests
{
    public static void Test()
    {
        static TextStep Call(string name, int left, int? right = null) => new(name, left, right, default);
        static void Check(TextPlan plan, string expected)
        {
            if (Emit.Cil(plan)(" λ ") != expected || !Emit.Wasm(plan).AsSpan().SequenceEqual(Emit.Wasm(plan)))
                throw new Exception("Text backend results differ.");
        }
        Check(new([], 0), " λ ");
        Check(new([Call("Trim", 0), Call("Utf8", 1), Call("Hex", 2), Call("Concat", 3, 1)], 4), "cebbλ");
        Check(new([.. Enumerable.Range(0, 256).Select(i => Call("Trim", i))], 256), "λ");
        TextPlan[] invalid = [
            new([], 1), new([Call("Hex", 0)], 1), new([Call("Trim", 1)], 1),
            new([Call("Concat", 0)], 1), new([Call("Trim", 0, 0)], 1),
            new([Call("Utf8", 0)], 1), new([Call("Missing", 0)], 1)
        ];
        foreach (var plan in invalid)
        {
            try { Emit.Wasm(plan); throw new Exception("Invalid text plan accepted."); }
            catch (InvalidDataException) { }
        }
    }
}
