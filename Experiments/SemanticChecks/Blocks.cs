// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// S16 and FE06. Only the position of the update and the spelling of the
// stable source vary. The counted loop and the array have different sizes.
internal static class Blocks
{
    public static IEnumerable<Probe> Cases()
    {
        const string head = "namespace Schedule;private int[] Pass(int[] a){return a;}" +
            "public int main(int n){var xs=Append(Append(int[](),n),31);var result=0;";
        foreach (var (producer, source) in new[] { ("local", "xs"), ("group", "((xs))"), ("call", "Pass(xs)") })
        foreach (bool extra in new[] { false, true })
        {
            string update = (extra ? "var unused=0;" : "") + $"int width=Count({source});result+=width;";
            foreach (var (scope, body, zero, three) in new[]
            {
                ("function", update, 2, 2),
                ("nested", "{" + update + "}", 2, 2),
                ("branch", "if(n>0){" + update + "}", 0, 2),
                ("counted", "for(var i=0;i<n;i++){" + update + "}", 0, 6),
                ("each", "foreach(var item in xs){" + update + "}", 4, 4),
                ("exit", "if(n==0){return 19;}" + update, 19, 2)
            })
                yield return new($"block/{scope}/{producer}/{(extra ? "unused" : "plain")}",
                    head + body + "return result;}", [new(0, zero), new(3, three)]);
        }
        yield return Refusals.Reject("reject/scope", head +
            "{int width=Count(xs);}return @width@;}", "MS5105");
    }
}
