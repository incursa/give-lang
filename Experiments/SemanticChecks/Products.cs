// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// S03 / FE08. Read the live slot of a unary or binary product. A constant
// in the other slot makes accidental argument swaps visible.
internal static class Products
{
    public static IEnumerable<Probe> Cases()
    {
        const string declarations = "namespace Types;private T Id<T>(T x){return x;}" +
            "private record Box<T>{T v;}private record Pair<A,B>{A left;B right;}" +
            "public int main(int n){";
        foreach (var (name, recipe) in new[]
        {
            ("box", "B"), ("boxes", "BB"), ("pair", "L"), ("box-pair", "LB"),
            ("pair-box", "BL"), ("pairs", "LL"), ("right", "BR"), ("mixed", "LRBLRB")
        })
        {
            string type = "int", value = "n", path = "";
            foreach (char kind in recipe)
            {
                (type, value, path) = kind switch
                {
                    'B' => ($"Box<{type}>", $"Box<{type}>({value})", ".v" + path),
                    'L' => ($"Pair<{type},int>", $"Pair<{type},int>({value},37)", ".left" + path),
                    'R' => ($"Pair<int,{type}>", $"Pair<int,{type}>(41,{value})", ".right" + path),
                    _ => throw new InvalidOperationException("Unknown type constructor.")
                };
            }
            foreach (bool local in new[] { false, true })
            foreach (bool infer in new[] { false, true })
            {
                string id = $"product/{name}/{(local ? "local" : "direct")}/{(infer ? "infer" : "explicit")}";
                string binding = local ? $"{type} product={value};" : "";
                string call = infer ? "Id" : $"Id<{type}>";
                string source = declarations + binding + $"return {call}({(local ? "product" : value)}){path};}}";
                yield return new(id, source, [new(-1, -1), new(0, 0), new(7, 7)], Inferred: infer ? type : null);
            }
        }
    }
}
