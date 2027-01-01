// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

internal static partial class Corpus
{
    private static IEnumerable<Probe> Generics()
    {
        Sample[] widths = [new(-4, -6), new(2, 0), new(11, 9), new(int.MinValue, 0, 1)];
        const string span = "private record Span{int start;int end;} ";
        const string width = "private int Width(Span s){return s.end-s.start;} ";

        // Same value arrives as a scalar, projection, helper result or record.
        yield return Good("generic/scalar", Id + Return("Id(n-2)"), widths, new Substitution("Id(n-2)", "int"));
        yield return Good("generic/projection", span + Id + Return("Id(Span(2,n).end)-2"), widths,
            new Substitution("Id(Span(2,n).end)", "int"));
        yield return Good("generic/grouped", span + width + Id + Return("Id(((Width(Span(2,n)))))"), widths,
            new Substitution("Id(((Width(Span(2,n)))))", "int"));
        yield return Good("generic/explicit", span + width + Id + Return("Width(Id<Span>(Span(2,n)))"), widths);
        yield return Good("generic/forward", span + Return("Width(Id(Span(2,n)))") + width + Id, widths,
            new Substitution("Id(Span(2,n))", "Span"));
        yield return Good("generic/member", Id +
            "private record Token{int end;operation int Width(){return self.end-2;}} " +
            Return("Id(Token(n).Width())"), widths, new Substitution("Id(Token(n).Width())", "int"));

        var same = Good("generic/same", "private T First<T>(T x,T y){return x;} " + Return("First(n,1/n)"),
            [new(-8, -8), new(0, 0), new(2, 2)], new Substitution("First(n,1/n)", "int"));
        yield return same;
        yield return Bad(same, "mismatch", "First(n,1/n)", "@First@(n,true)", "GV2084");
        yield return Bad(same, "arity", "First(n,1/n)", "@First@(n)", "GV2084");

        const string bin = "private record Bin{int start;int end;} ";
        var nominal = Good("generic/nominal", span + bin + "private T Last<T>(T a,T b){return b;} " +
            Return("Last(Span(0,0),Span(2,n)).end"),
            [new(-3, -3), new(4, 4)], new Substitution("Last(Span(0,0),Span(2,n))", "Span"));
        yield return nominal;
        yield return Bad(nominal, "foreign", "Last(Span(0,0),Span(2,n))", "@Last@(Span(0,0),Bin(2,n))", "GV2084");

        var dual = Good("generic/two-types", Id + Return("if(Id(n>0)){Id(n)}else{0}"),
            [new(-1, 0), new(0, 0), new(8, 8)], new("Id(n>0)", "bool"), new("Id(n)", "int"));
        yield return dual;
        yield return Bad(dual, "unknown", "Id(n)}", "Id(@missing@)}", "MS5105");

        const string box = "private record Box<T>{T value;} ";
        yield return Good("generic/nested", box + Id + Return("Id(Box<Box<int>>(Box<int>(n))).value.value"),
            [new(-2, -2), new(11, 11)], new Substitution("Id(Box<Box<int>>(Box<int>(n)))", "Box<Box<int>>"));
        var indexed = Good("generic/indexed", Id + Return("Id(Append(int[](),n)[0])"),
            [new(-1, -1), new(42, 42)], new Substitution("Id(Append(int[](),n)[0])", "int"));
        yield return indexed;
        // T can be the element of an owned array. The array itself needs a T[] slot.
        yield return Bad(indexed, "bare-array", "Id(Append(int[](),n)[0])", "@Id@(Append(int[](),n))[0]", "GV2084");
        yield return Good("generic/collection", "private T[] Keep<T>(T[] xs){return xs;} " +
            Return("Keep(Append(int[](),n))[0]"), [new(-1, -1), new(42, 42)],
            new Substitution("Keep(Append(int[](),n))", "int"));
    }

    private static IEnumerable<Probe> Loops()
    {
        var count = Good("loop/count", Body("var sum=0;for(var i=0;i<n;i++){sum=sum+i;}return sum;"),
            [new(-2, 0), new(0, 0), new(1, 0), new(4, 6), new(11, 55)]);
        yield return count;
        yield return Bad(count, "scope", "return sum", "return @i@", "MS5105");
        yield return Bad(count, "update-index", "sum=sum+i", "@i@=sum+i", "GV2035");
        yield return Bad(count, "bound", "i<n", "i<@true@", "GV2034");
        yield return Bad(count, "changing-bound", "i<n", "i<@sum@", "GV2034");
        yield return Bad(count, "state-type", "sum=sum+i", "sum=@false@", "MS5109");

        yield return Good("loop/range", Body("var s=3;for(int i=-2;i<n;i++){s=s+i;}return s;"),
            [new(-5, 3), new(-2, 3), new(-1, 1), new(0, 0), new(4, 6)]);
        yield return Good("loop/break-continue", Body(
            "var s=0;for(var i=0;i<n;i++){if(i==1){continue;}if(i==4){break;}s=s*10+i;}return s;"),
            [new(0, 0), new(2, 0), new(3, 2), new(4, 23), new(20, 23)]);
        yield return Good("loop/return", Body("for(var i=0;i<5;i++){if(i==n){return i+10;}}return -1;"),
            [new(-1, -1), new(0, 10), new(4, 14), new(5, -1)]);
        yield return Good("loop/nested", Body(
            "var a=0;for(var i=0;i<n;i++){for(var j=0;j<i;j++){a=a+i+j;}}return a;"),
            [new(0, 0), new(1, 0), new(2, 1), new(3, 6), new(4, 18)]);
        yield return Good("loop/overflow", Body(
            "var x=n;for(var i=0;i<2;i++){x=x+1;}return x;"),
            [new(3, 5), new(int.MaxValue-2, int.MaxValue), new(int.MaxValue-1, 0, 1)]);

        const string rows = "var xs=Append(Append(int[](),n),3);";
        Sample[] pack = [new(-2, -17), new(0, 3), new(4, 43)];
        var each = Good("loop/foreach", Body(rows + "var r=0;foreach(var item in (xs)){r=r*10+item;}return r;"), pack);
        yield return each;
        yield return Bad(each, "leak", "return r", "return @item@", "MS5105");
        yield return Bad(each, "scalar", "in (xs)", "in @n@", "GV2034");
        yield return Good("loop/while", Body(rows +
            "var i=0;var r=0;while(i<Count(xs)){r=r*10+xs[i];i=i+1;}return r;"), pack);
        yield return Good("loop/index-fault", Body(rows +
            "var r=0;for(var i=0;i<n;i++){r=r+xs[i];}return r;"),
            [new(-1, 0), new(1, 1), new(2, 5), new(3, 0, 3)]);

        const string last = "private T Tail<T>(T[] xs,T seed){var r=seed;foreach(var x in (xs)){r=x;}return r;} ";
        yield return Good("loop/generic-record", "private record Token{int kind;} " + last +
            Body("var xs=Append(Token[](),Token(n));return Tail(xs,Token(0)).kind;"),
            [new(-7, -7), new(0, 0), new(99, 99)], new Substitution("Tail(xs,Token(0))", "Token"));
        yield return Good("loop/generic-empty", last + Return("Tail(int[](),n)"),
            [new(-8, -8), new(0, 0), new(9, 9)], new Substitution("Tail(int[](),n)", "int"));
    }
}
