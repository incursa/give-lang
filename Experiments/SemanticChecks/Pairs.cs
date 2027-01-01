// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Each substitution is the single edit in docs/specs/semantic-probes.md.
// The expected result is a property of the source, independent of either runner.
internal static class Pairs
{
    private const string Id = "private T Id<T>(T x){return x;} ";
    private const string Main = "public int main(int n)";
    private const string Foo = "record Foo { int v; operation int Get(){return self.v;} } ";
    private const string Choice = "if(n<=0){1}else{Walk(n-1)}";

    private sealed record Pair(string Name, string Pattern, string A, string B, int Expected = 7);

    private static Pair Infer(string name, string body) => new(name, Id + body, "Id<int>", "Id");

    private static IEnumerable<Pair> Comparisons()
    {
        yield return Infer("method", Foo + Main + "{return @(Foo(n).Get());}");
        yield return Infer("recovery", Main + "{return @(Recover(n,1));}");
        yield return Infer("static", "static class Tools{int Echo(int m){return m;}}" +
            Main + "{return @(Tools.Echo(n));}");
        yield return Infer("returned-field", Main + "{return @(Attempt(n).value);}");
        yield return Infer("call-local", Main + "{var f=(int i)=>i;return @(f(n));}");
        yield return Infer("fold", "private int Step(int s,int i){return s+1;}" +
            Main + "{return @(Fold(n,0,Step));}");
        yield return Infer("nested", Foo + Main + "{return @(if(n>0){Foo(n).Get()}else{0});}");
        yield return Infer("contract", Main + " requires (@(n)>0){return n;}");
        yield return Infer("ensures", Main + " ensures (@(result)==n){return n;}");
        yield return Infer("static-body", "static class Tools{int Echo(int m){return @(m);}}" +
            Main + "{return Tools.Echo(n);}");
        yield return Infer("lambda", Main + "{var f=(int m)=>@(m);return f(n);}");
        yield return Infer("member", "record Row{int v;operation int Get(){return @(self.v);}}" +
            Main + "{return Row(n).Get();}");
        yield return new("operator", Id +
            "record Cost{int v;public static Cost operator +(Cost a,Cost b){return Cost(a.v+b.v);}}" +
            Main + "{return @(Cost(n)+Cost(0)).v;}", "Id<Cost>", "Id");
        yield return new("product", Id + "private record Box<T>{T v;} " +
            Main + "{Box<Box<int>> x=Box<Box<int>>(Box<int>(n));return @(x).v.v;}", "Id<Box<Box<int>>>", "Id");
        yield return new("open-call", Id + "private T Pick<T>(T a){return @(a);}" +
            Main + "{return Pick<int>(n);}", "Id<T>", "Id");
        yield return new("unused", "private T Pick<T>(T x,T y,int n){@ return if(n>0 && n<8){x}else{y};}" +
            Main + "{return Pick<int>(n,0,n);}", "var extra=x;", "");
        yield return new("count", Main +
            "{var xs=Append(int[](),n);var i=0;while(i<Count(@)){i++;}return i;}", "xs", "(xs)", 1);
        yield return new("text", Main +
            "{var s=\"abc\";var i=0;while(i<Length(@)){i++;}return i;}", "s", "(s)", 3);
        yield return new("tail", "private int Walk(int n){return @;}" + Main +
            "{return Walk(n);}", Choice, "(" + Choice + ")", 1);
        yield return Infer("field", Foo + Main + "{return @(Foo(n).v);}");
        yield return new("loop", Foo +
            "private T Last<T>(T[] xs,T z){T r=z;foreach(T a in @){r=a;}return r;}" +
            Main + "{return Last<Foo>(Append(Foo[](),Foo(n)),Foo(0)).v;}", "xs", "((xs))");
        yield return new("paren", Main + "{return @;}", Groups(64), Groups(65));
    }

    private static string Groups(int depth) => new string('(', depth) + "n" + new string(')', depth);

    public static IEnumerable<Probe> Cases()
    {
        var pairs = Comparisons().ToArray();
        if (pairs.Length != 22) throw new InvalidOperationException("Expected 22 specification pairs.");
        foreach (var pair in pairs)
        {
            if (pair.Pattern.Count(c => c == '@') != 1 || pair.A == pair.B)
                throw new InvalidOperationException($"Missing single substitution for {pair.Name}");
            foreach (var (side, replacement) in new[] { ("A", pair.A), ("B", pair.B) })
            {
                string source = "namespace Demo; " + pair.Pattern.Replace("@", replacement, StringComparison.Ordinal);
                yield return new($"pair/{pair.Name}/{side}", source, [new(7, pair.Expected)]);
            }
        }
    }
}
