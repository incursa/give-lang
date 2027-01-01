// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Keep the source of the closed record layout visible. The reference can
// use an explicit type, a typed local or a later declaration of B<int>.
internal static partial class Corpus
{
    internal static IEnumerable<Edit> Layouts()
    {
        const string pack = Box + "B<T> W<T>(T x){return B<T>(x);}";
        const string main = "public int main(){return ";
        const string tail = "int F(int n,int s){if(n<=0){return s;}return ";
        const string end = ");}" + main + "F(1,0);}";
        const string option = "Optional(true,7).value";

        foreach (var (name, source, result) in new[]
        {
            ("recover", "Recover(1,2)", 1),
            ("option", option, 7),
            ("attempt", "Attempt(7).value", 7),
            ("error", "Attempt(1/0).error", 2),
            ("absent", "Optional(false,7/0).value", 0)
        })
        {
            yield return Change("layout-" + name, pack + main + "W<int>(" + source + ").x;}",
                [Value(result)], ("inferred", "GV2084", "W<int>", "#W"));
        }

        yield return Change("layout-bool", pack + main + "if(W<bool>(Optional(true,true).value).x){1}else{0};}",
            [Value(1)], ("inferred", "GV2084", "W<bool>", "#W"));
        yield return Change("layout-text", pack + main + "Length(W<string>(Optional(true,\"🚲\").value).x);}",
            [Value(2)], ("inferred", "GV2084", "W<string>", "#W"));
        yield return Change("layout-pair", Pair + "R<A,C> M<A,C>(A x,C y){return R<A,C>(x,y);}" +
            main + "M<int,int>(1/0,Attempt(7).value).b;}",
            [Value(7)], ("inferred", "GV2084", "M<int,int>", "#M"));

        // These controls keep W itself implicit. Remove the type on the
        // local, or the unrelated declaration after the caller.
        const string local = " y=" + option + ";return ";
        yield return Change("layout-local", pack + "public int main(){int" + local + "W(y).x;}",
            [Value(7)], ("var", "GV2084", "int" + local, "var" + local + "#"));
        const string call = "W(" + option + ").x;}";
        yield return Change("layout-later", pack + main + Gap + call + "B<int> U(B<int> x){return x;}",
            [Value(7)], ("removed", "GV2084", call + "B<int> U(B<int> x){return x;}", "#" + call));

        // In a bounded self-call the reference reports the outer transfer.
        foreach (var (name, source) in new[] { ("attempt", "Attempt(7).value"), ("option", option) })
            yield return Change("layout-tail-" + name, pack + tail + "F(n-1,W<int>(" + source + ").x" + end,
                [Value(7)], ("inferred", "MS5110", "F(n-1,W<int>", "#F(n-1,W"));
    }
}
