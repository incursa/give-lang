// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

internal static partial class Corpus
{
    private static IEnumerable<Probe> Collections()
    {
        const string pair = "var xs=Append(Append(int[](),n),3);";
        var values = Good("collection/append", Body(pair + "return Count(xs)*100+xs[0]*10+xs[^1];"),
            [new(-2, 183), new(0, 203), new(4, 243), new(int.MaxValue, 0, 1)]);
        yield return values;
        yield return Bad(values, "item", "int[](),n", "int[](),@false@", "MS5108");
        yield return Bad(values, "last-item", "Append(int[](),n),3", "Append(int[](),n),@false@", "MS5108");
        yield return Bad(values, "index", "xs[0]", "xs[@true@]", "GV2032");
        yield return Bad(values, "slice", "Count(xs)", "Count(@xs[0..1]@)", "GV2031");
        yield return Bad(values, "count-scalar", "Count(xs)", "Count(@n@)", "MS5108");

        const string prices = "var p=Append(Append(int[](),7),12);";
        yield return Good("collection/from-start", Body(prices + "return p[n];"),
            [new(-1, 0, 3), new(0, 7), new(1, 12), new(2, 0, 3)]);
        yield return Good("collection/from-end", Body(prices + "return p[^n];"),
            [new(-1, 0, 3), new(0, 0, 3), new(1, 12), new(2, 7), new(3, 0, 3)]);
        yield return Good("collection/empty", Body(
            "var xs=int[]();var s=n;foreach(int item in xs){s=s+1/(n-n);}return s+Count(xs);"),
            [new(-3, -3), new(0, 0), new(8, 8)]);
        // A scalar is a complete value. A record has a separately demanded
        // constructor, so counting it can leave even its only field dormant.
        yield return Good("collection/length", Return("Count(Append(int[](),12/n))"),
            [new(0, 0, 2), new(3, 1)]);
        const string cell = "private record Cell{int value;} ";
        yield return Good("collection/record-length", cell + Return("Count(Append(Cell[](),Cell(12/n)))"),
            [new(0, 1), new(3, 1)]);
        yield return Good("collection/record-value", cell + Return("Append(Cell[](),Cell(12/n))[0].value"),
            [new(0, 0, 2), new(3, 4)]);
        yield return Good("collection/record-replace", cell +
            Return("Count(ReplaceAt(Append(Cell[](),Cell(5)),n,Cell(1/0)))"),
            [new(-1, 0, 3), new(0, 1), new(1, 0, 3)]);
        yield return Good("collection/boolean", Body(
            "var xs=Append(Append(bool[](),n>0),n==0);return if(xs[0]){1}else{if(xs[1]){2}else{3}};"),
            [new(-3, 3), new(0, 2), new(5, 1)]);

        var update = Good("collection/replace", Body(prices +
            "var changed=ReplaceAt(p,1,n);return p[1]*10+changed[1];"),
            [new(-4, 116), new(0, 120), new(8, 128), new(int.MaxValue, 0, 1)]);
        yield return update;
        yield return Bad(update, "index", "ReplaceAt(p,1,n)", "ReplaceAt(p,@false@,n)", "GV2032");
        yield return Bad(update, "item", "ReplaceAt(p,1,n)", "ReplaceAt(p,1,@false@)", "MS5108");
        yield return Good("collection/replace-bound", Body(prices +
            "var changed=ReplaceAt(p,n,42);return changed[0]+changed[1];"),
            [new(-1, 0, 3), new(0, 54), new(1, 49), new(2, 0, 3)]);

        const string visit = "var r=0;foreach(int x in xs){r=r*10+x;}return r;";
        Sample[] digits = [new(-2, -17), new(0, 3), new(5, 53)];
        var typed = Good("collection/typed", Body(pair + visit), digits);
        yield return typed;
        yield return Bad(typed, "wrong-item", "foreach(int x", "foreach(@bool@ x", "GV2034");
        yield return Bad(typed, "write-item", "r=r*10+x", "@x@=r*10+x", "GV2035");
        yield return Bad(typed, "escape", "return r", "return @x@", "MS5105");

        // A visit reads from the sequence selected at loop entry. Rebinding the
        // source or capturing it before replacement must preserve that version.
        yield return Good("collection/snapshot", Body(pair +
            "var r=0;foreach(var x in xs){r=r*10+x;xs=ReplaceAt(xs,1,0);}return r;"), digits);
        yield return Good("collection/capture", Body(pair +
            "var get=(int i)=>xs[i];xs=ReplaceAt(xs,0,3);return get(0)*10+xs[0];"), digits);
        yield return Good("collection/transfer", Body(pair +
            "var r=0;foreach(var x in (xs)){if(x<0){continue;}if(x==0){break;}r=r*10+x;}return r;"),
            [new(-2, 3), new(0, 0), new(5, 53)]);
        yield return Good("collection/grow", Body(
            "var a=int[]();for(var i=0;i<n;i++){a=Append(a,i+1);}" +
            "return if(Count(a)==0){7}else{a[^1]+Count(a)};"),
            [new(-1, 7), new(0, 7), new(1, 2), new(4, 8)]);

        const string row = "private record Row{int amount;} ";
        const string rate = "private record Rate{int amount;} ";
        var nominal = Good("collection/nominal", row + rate + Return("Append(Row[](),Row(n))[0].amount"),
            [new(-3, -3), new(0, 0), new(7, 7)]);
        yield return nominal;
        yield return Bad(nominal, "foreign", "Row[](),Row(n)", "Row[](),@Rate(n)@", "MS5108");
        yield return Good("collection/record-capture", row + Body(
            "var xs=Append(Row[](),Row(n));var r=0;foreach(Row x in xs){var get=()=>x.amount;r=r+get();}return r;"),
            nominal.Samples);
        yield return Good("collection/sibling", "private record Line{int count;int average;} " + Body(
            "var xs=Append(Line[](),Line(n,12/n));return xs[^1].count;"), nominal.Samples);

        const string copy = "private T[] Copy<T>(T[] xs){" +
            "var ys=T[]();foreach(var item in xs){ys=Append(ys,item);}return ys;} ";
        const string make = "Copy(Append(Row[](),Row(n)))";
        yield return Good("collection/inferred-copy", row + copy + Return(make + "[0].amount"),
            nominal.Samples, new Substitution(make, "Row"));
        yield return Good("collection/nested-inference", row + copy + Id + Return("Id(" + make + "[0]).amount"),
            nominal.Samples, new(make, "Row"), new("Id(" + make + "[0])", "Row"));
        yield return Good("collection/empty-copy", copy + Return("Count(Copy(int[]()))+n"),
            nominal.Samples, new Substitution("Copy(int[]())", "int"));

        const string first = "private T First<T>(T[] xs,T missing){" +
            "return if(Count(xs)>0){xs[0]}else{missing};} ";
        const string find = "First(Append(int[](),n),1/(n-n))";
        var hit = Good("collection/lookup", first + Return(find), nominal.Samples,
            new Substitution(find, "int"));
        yield return hit;
        yield return Bad(hit, "conflict", find, "@First@(Append(int[](),n),false)", "GV2084");
        yield return Good("collection/miss", first + Return("First(int[](),12/n)"),
            [new(-2, -6), new(0, 0, 2), new(3, 4)], new Substitution("First(int[](),12/n)", "int"));
    }
}
