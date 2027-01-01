// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

internal static partial class Corpus
{
    private static IEnumerable<Probe> Lambdas()
    {
        var shift = Good("lambda/typed", Body("var shift=(int x)=>x+3;return shift(n);"),
            [new(-4, -1), new(0, 3), new(8, 11), new(int.MaxValue, 0, 1)]);
        yield return shift;
        yield return Bad(shift, "type", "shift(n)", "shift(@true@)", "MS5108");
        yield return Bad(shift, "arity", "shift(n)", "@shift@()", "MS5107");
        yield return Bad(shift, "scope", "return shift(n)", "return @x@", "MS5105");
        yield return Bad(shift, "escape", "shift(n)", "@shift@", "GV2037");

        var capture = Good("lambda/capture", Body(
            "var baseCost=n;var before=()=>baseCost;baseCost=9;var after=()=>baseCost;return before()*10+after();"),
            [new(0, 9), new(3, 39), new(-2, -11)]);
        yield return capture;
        yield return Bad(capture, "write", "()=>baseCost;baseCost=9",
            "()=>{@baseCost@=1;return baseCost;};baseCost=9", "GV2043");

        var block = Good("lambda/block", Body(
            "var clamp=(int x)=>{if(x<0){return 0;}return x;};return clamp(n);"),
            [new(-5, 0), new(0, 0), new(7, 7)]);
        yield return block;
        yield return Bad(block, "return-type", "return x;", "@return false;@", "MS5109");
        yield return Bad(block, "missing-return", "{if(x<0){return 0;}return x;}",
            "{if(x<0){return 0;}@@}", "GV2040");

        yield return Good("lambda/bool", Body(
            "var sign=(bool yes,int x)=>if(yes){x}else{-x};return sign(n>=0,n);"),
            [new(-3, 3), new(3, 3), new(int.MinValue, 0, 1)]);
        yield return Good("lambda/demand", Body(
            "var risky=30/n;var read=()=>risky;return if(n==0){4}else{read()};"),
            [new(0, 4), new(3, 10), new(-3, -10)]);
        yield return Good("lambda/earlier", Body(
            "var mul=(int x)=>x*2;var add=(int y)=>mul(y)+1;return add(n);"),
            [new(-3, -5), new(0, 1), new(8, 17)]);
        yield return Good("lambda/record", "private record Token{int start;int end;} " + Body(
            "var width=(Token t)=>t.end-t.start;return width(Token(2,n));"),
            [new(1, -1), new(5, 3)]);
        yield return Good("lambda/result", Id + Body("var step=(int i)=>i+1;return Id(step(n));"),
            [new(-2, -1), new(0, 1), new(7, 8)], new Substitution("Id(step(n))", "int"));
        yield return Good("lambda/generic-body", Id + Body("var step=(int i)=>{return Id(i+1);};return step(n);"),
            [new(-2, -1), new(0, 1), new(7, 8)], new Substitution("Id(i+1)", "int"));

        var visit = Good("lambda/loop", Body(
            "var s=0;for(var i=0;i<n;i++){var next=()=>s*10+i;s=next();}return s;"),
            [new(0, 0), new(2, 1), new(4, 123)]);
        yield return visit;
        yield return Bad(visit, "break", "()=>s*10+i", "()=>{@break@;return i;}", "GV2042");
        yield return Bad(visit, "continue", "()=>s*10+i", "()=>{@continue@;return i;}", "GV2042");
    }

    private static IEnumerable<Probe> Predicates()
    {
        // The callback's argument is a position, including when the element is
        // a record. Only an inline predicate may occupy the callback slot.
        const string every = "private bool Every<T>(T[] xs,bool(int) test){" +
            "for(var i=0;i<Count(xs);i++){if(!test(i)){return false;}}return true;} ";
        const string values = "var xs=Append(Append(int[](),2),n);";
        var check = Good("function/index", every + Body(values +
            "return if(Every<int>(xs,(int j)=>xs[j]>j)){1}else{0};"),
            [new(-1, 0), new(1, 0), new(2, 1), new(9, 1)]);
        yield return check;
        yield return Bad(check, "input", "test(i)", "test(@false@)", "GV2082");
        yield return Bad(check, "result", "(int j)=>xs[j]>j", "@(int j)=>xs[j]@", "GV2036");
        yield return Bad(check, "parameter", "(int j)=>xs[j]>j", "@(bool j)=>@j", "GV2036");

        yield return Bad(check, "named", "return if(Every<int>(xs,(int j)=>xs[j]>j))",
            "var p=(int j)=>xs[j]>j;return if(@Every<int>(xs,p)@)", "GV2036");

        yield return Good("function/empty", every + Return(
            "if(Every<int>(int[](),(int j)=>1/(n-n)>j)){42}else{0}"),
            [new(0, 42), new(4, 42)]);
        yield return Good("function/short-circuit", every + Body(values +
            "return if(Every<int>(xs,(int j)=>n/(1-j)>0)){1}else{0};"),
            [new(-2, 0), new(0, 0), new(3, 0, 2)]);
        yield return Good("function/records", "private record Token{int kind;} " + every +
            Body("var xs=Append(Token[](),Token(n));var limit=4;" +
                "return if(Every<Token>(xs,(int j)=>xs[j].kind<limit)){7}else{9};"),
            [new(-2, 7), new(3, 7), new(4, 9)]);

        yield return Good("function/fold", "private int Step(int acc,int i){return acc+i;} " +
            Return("Fold(n,0,Step)"), [new(0, 0), new(1, 0), new(5, 10)]);
    }
}
