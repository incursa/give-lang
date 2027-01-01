// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// An implicit result or option can cross a private helper boundary. Check
// public visibility and generic substitution separately, with scalar controls.
internal static partial class Corpus
{
    internal static IEnumerable<Edit> Wrappers()
    {
        const string main = "public int main(){return ";
        foreach (var (name, declaration, expression, wrapper, payload, field) in new[]
        {
            ("option", "", "Optional(true,7)", "IntOption", "int", ""),
            ("result", "", "Attempt(7)", "IntResult", "int", ""),
            ("record", "record L{int x;}", "Attempt(L(7))", "LResult", "L", ".x")
        })
        {
            // Move the projection across the call. Passing the payload is
            // valid. Passing the entire wrapper must fail with GV2084.
            string projected = expression + ".value";
            string prefix = declaration + Keep + main;
            yield return Change(name + "-inferred-payload", prefix + "K(" + projected + ")" + field + ";}",
                [Value(7)], ("wrapper", "GV2084", "K(" + projected + ")", "#K(" + expression + ").value"));
            yield return Change(name + "-explicit-payload", prefix + "K<" + payload + ">(" + projected + ")" + field + ";}",
                [Value(7)], ("wrapper", "GV2084", "K<" + payload + ">(" + projected + ")",
                    "K<#" + wrapper + ">(" + expression + ").value"));

            yield return Change(name + "-private-return", declaration +
                "private " + wrapper + " F(){return " + expression + ";}" + main + "F().value" + field + ";}",
                [Value(7)], ("public", "GV4011", "private " + wrapper, "public #" + wrapper));
            yield return Change(name + "-private-parameter", declaration +
                "private int F(" + wrapper + " p){return p.value" + field + ";}" + main + "F(" + expression + ");}",
                [Value(7)], ("public", "GV4011", "private int F(", "public int F(#"));
        }

        yield return Change("option-unused-parameter",
            "private int F(" + Gap + "IntOption p){return 7;}" + main + "7;}", [Value(7)],
            ("public", "GV4011", "private int F(" + Gap, "public int F(" + Gap + "#"));
        yield return Change("option-shifted-type", Keep + main + "K<" + Gap + "int>(Optional(true,7).value);}",
            [Value(7)], ("wrapper", "GV2084", "int>(Optional(true,7).value)", "#IntOption>(Optional(true,7)).value"));
    }
}
