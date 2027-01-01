// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

internal static partial class Corpus
{
    private static IEnumerable<Probe> Recursion()
    {
        const string total = "private int Tally(int left,int acc){" +
            "if(left<=0){return acc;}return Tally(left-1,acc+left);} ";
        const string next = "Tally(left-1,acc+left)";
        Sample[] sums = [new(int.MinValue, 3), new(0, 3), new(1, 4), new(5, 18), new(1024, 524803)];
        var down = Good("recursion/down", total + Return("Tally(n,3)"), sums);
        yield return down;
        yield return Bad(down, "stationary", next, "@Tally@(left,acc+left)", "MS5110");
        yield return Bad(down, "away", next, "@Tally@(left+1,acc+left)", "MS5110");
        yield return Bad(down, "zero-step", next, "@Tally@(left-0,acc+left)", "MS5110");
        yield return Bad(down, "not-tail", next, "1+@Tally@(left-1,acc+left)", "MS5110");
        yield return Bad(down, "argument", next, "Tally(left-1,@true@)", "MS5108");
        yield return Bad(down, "caller-type", "Tally(n,3)", "Tally(n,@true@)", "MS5108");
        yield return Bad(down, "caller-arity", "Tally(n,3)", "@Tally@(n)", "MS5107");

        // The return arm and the statement form have the same progress proof.
        yield return Good("recursion/forward", Return("Tally(n,3)") +
            " private int Tally(int left,int acc){" +
            "return if(left>0){(Tally((left-1),acc+left))}else{acc};}", sums);
        const string choice = "if(left<=0){acc}else{Tally(left-1,acc+left)}";
        const string start = "private int Tally(int left,int acc){return ";
        yield return Good("recursion/expression", start + choice + ";} " + Return("Tally(n,3)"), sums);
        yield return Good("recursion/grouped", start + "(" + choice + ");} " + Return("Tally(n,3)"), sums);
        yield return Good("recursion/generic", Id + total + Return("Id(Tally(n,3))"), sums,
            new Substitution("Id(Tally(n,3))", "int"));
        yield return Good("recursion/scoped", total + Body(
            "var seed=3;var visit=(int count)=>Tally(count,seed);return visit(n);"), sums);
        yield return Good("recursion/loop", total + Body(
            "var result=0;for(var i=0;i<n;i++){result=result+Tally(i,1);}return result;"),
            [new(-1, 0), new(0, 0), new(1, 1), new(3, 7), new(5, 25)]);

        // A transfer reads every argument from the previous parameter bindings.
        yield return Good("recursion/rotate",
            "private int Rotate(int a,int k,int b,int c){" +
            "if(k>0){return Rotate(b,k-1,c,a);}else{return a*100+b*10+c;}} " +
            Return("Rotate(1,n,2,3)"),
            [new(-1, 123), new(0, 123), new(1, 231), new(2, 312), new(3, 123), new(17, 312)]);

        var up = Good("recursion/stride",
            "private int Scan(int pos,int stop,int sum){" +
            "return if(pos<stop){Scan(pos+2,stop,sum+pos)}else{sum};} " + Return("Scan(1,n,0)"),
            [new(-3, 0), new(1, 0), new(2, 1), new(3, 1), new(4, 4), new(8, 16), new(9, 16)]);
        yield return up;
        yield return Bad(up, "moving-stop", "Scan(pos+2,stop,sum+pos)",
            "@Scan@(pos+2,stop+1,sum+pos)", "MS5110");

        var capped = Good("recursion/guard",
            "private int Fill(int left,int used){" +
            "return if(left>0&&used<6){Fill(left-1,used+2)}else{used};} " + Return("Fill(n,0)"),
            [new(0, 0), new(1, 2), new(3, 6), new(8, 6)]);
        yield return capped;
        yield return Bad(capped, "unsafe-or", "left>0&&used<6){Fill",
            "left>0||used<6){@Fill@", "MS5110");

        yield return Good("recursion/overflow",
            "private int Reach(int pos,int stop){" +
            "if(pos>=stop){return pos;}return Reach(pos+3,stop);} " + Return("Reach(n,2147483647)"),
            [new(int.MaxValue, int.MaxValue), new(int.MaxValue-3, int.MaxValue),
             new(int.MaxValue-2, 0, 1), new(int.MaxValue-1, 0, 1)]);
        yield return Good("recursion/dormant",
            "private int Keep(int left,int sum,int unused){" +
            "if(left<=0){return sum;}return Keep(left-1,sum+1,1/(left-left));} " +
            Return("Keep(n,7,1/(n-n))"), [new(-1, 7), new(0, 7), new(1, 8), new(5, 12)]);

        var chain = Good("recursion/dependency",
            "private int Outer(int x){return if(x<=0){0}else{Inner(x-1)};} " +
            "private int Inner(int k){return k;} " + Return("Outer(n)"),
            [new(-2, 0), new(0, 0), new(1, 0), new(9, 8)]);
        yield return chain;
        yield return Bad(chain, "mutual", "return k;", "return @Outer@(k);", "MS5110");
    }
}
