// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Mark the exact failing use with @...@. A syntax error cannot pass a
// binding test, nor can a diagnostic on an adjacent use of the same name.
internal static class Refusals
{
    public static Probe Reject(string id, string marked, string code, string phase = "bind")
    {
        string[] parts = marked.Split('@');
        if (parts.Length != 3) throw new ArgumentException("Mark one diagnostic span.", nameof(marked));
        return new(id, string.Concat(parts), [], new(phase, code, parts[0].Length, parts[1]));
    }

    public static IEnumerable<Probe> Cases()
    {
        const string head = "namespace Reject;";
        const string main = "public int main(int n){";
        const string id = "private T Id<T>(T x){return x;}";
        const string left = "private T Left<T>(T x,T y){return x;}";
        const string foo = "private record Foo{int value;}";
        const string xs = "var rows=Append(Foo[](),Foo(n));";
        const string value = "public int main(int n){return n;}";

        yield return Reject("reject/unknown", head + id + main +
            "return if(true){n}else{Id(@unknown@)};}", "MS5105");
        yield return Reject("reject/conflict", head + left + main +
            "return @Left@(n,false);}", "GV2084");
        yield return Reject("reject/missing", head + "private T[] Empty<T>(){return T[]();}" + main +
            "return Count(@Empty@());}", "GV2084");
        yield return Reject("reject/nominal", head + foo + "private record Bar{int value;}" + left + main +
            "return @Left@(Foo(n),Bar(n)).value;}", "GV2084");
        yield return Reject("reject/closed", head + "private record Box<T>{T item;}" + left + main +
            "return @Left@(Box<int>(n),Box<bool>(true)).item;}", "GV2084");
        yield return Reject("reject/wrong-index", head + foo + main + xs +
            "return rows[@false@].value;}", "GV2032");
        yield return Reject("reject/missing-field", head + foo + main + xs +
            "return rows[0].@absent@;}", "MS5100");
        yield return Reject("reject/update", head + foo + main + xs +
            "return ReplaceAt(rows,0,@n@)[0].value;}", "MS5108");
        yield return Reject("reject/untaken", head + main +
            "return if(false){@unknown@}else{n};}", "MS5105");
        yield return Reject("reject/open-arithmetic", head +
            "private T Bad<T>(T x){return @x@+x;}" + value, "GV2082");
        yield return Reject("reject/iteration", head +
            "private T Last<T>(T[] xs,T z){T r=z;foreach(T a in ((xs))){@xs@=Append(xs,a);}return r;}" +
            value, "GV2082");
        yield return Reject("reject/stability", head + main +
            "var end=n;var i=0;while(i<@end@){i++;end--;}return i;}", "GV2034");
        yield return Reject("reject/progress", head + main +
            "var i=0;while(i<n){if(i<8){@continue@;}i++;}return i;}", "GV2139");
        yield return Reject("reject/cycle", head +
            "private int Walk(int n){return if(n<=0){1}else{@Walk@(n)};}" + main +
            "return Walk(n);}", "MS5110");
        yield return Reject("reject/layout", head + "private record Node{@Node[]@ items;}" +
            value, "GV2087");
    }
}
