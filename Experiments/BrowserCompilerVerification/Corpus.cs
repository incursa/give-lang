// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// The answers here are fixed by the source contract. Neither compiler supplies them.
internal sealed record Call(int[] Args, int Status, int Value);
internal sealed record Sample(string Name, string Body, params Call[] Calls);
internal sealed record Rejection(string Name, string Code, string Marked, Sample? Repair = null);

internal static partial class Corpus
{
    internal const string Header = "namespace Trial;\r\n";
    private const int Min = int.MinValue, Max = int.MaxValue;

    private static Call Value(int answer, params int[] args) => new(args, 0, answer);
    private static Call Overflow(params int[] args) => new(args, 1, 0);
    private static Call Division(params int[] args) => new(args, 2, 0);
    private static Call Bounds(params int[] args) => new(args, 3, 0);

    // Check the intermediate independently, even if the final sum fits.
    private static Call[] Products()
    {
        List<Call> rows = [];
        foreach (int x in new[] { Min, -46341, -1, 0, 46340, 46341, Max })
        foreach (int y in new[] { -1, 0, 1, 2, 46341 })
        foreach (int z in new[] { Min, -1, 0, 1, Max })
        {
            long product = (long)x * y, sum = product + z;
            rows.Add(product is < Min or > Max || sum is < Min or > Max
                ? Overflow(x, y, z) : Value((int)sum, x, y, z));
        }
        return [.. rows];
    }

    // q = trunc(x / y). The identity x - q*y uses a checked quotient.
    // In contrast the primitive remainder is zero for Min % -1.
    private static Call[] Remainders(bool quotient)
    {
        List<Call> rows = [];
        foreach (int x in new[] { Min, -29, -1, 0, 1, 29, Max })
        foreach (int y in new[] { Min, -6, -1, 0, 1, 6, Max })
            rows.Add(y == 0 ? Division(x, y)
                : quotient && x == Min && y == -1 ? Overflow(x, y)
                : Value((int)((long)x % y), x, y));
        return [.. rows];
    }

    internal static IEnumerable<Sample> Programs()
    {
        yield return new("constant", "public int main(){return 8193 - 65;}", Value(8128));
        yield return new("product", "public int main(int x,int y,int z){return x*y+z;}", Products());
        yield return new("factored", """
            public int main(int x,int y,int z){var p=Product(x,y);return CombineTerms(p,z);}
            int CombineTerms(int a,int b){return a+b;}
            int Product(int a,int b){return a*b;}
            """, Products());
        yield return new("quotient", "public int main(int a,int b){return a-(a/b)*b;}", Remainders(true));
        yield return new("remainder", "public int main(int a,int b){return a%b;}", Remainders(false));
        yield return new("nested-operands", """
            public int main(int a,int b,int c,int d){return (a-b)*(c+d) - (a+b)/(c-d);}
            """, Value(18, 6, 2, 4, 1), Value(-19, -4, 1, 3, 1), Division(5, 2, 3, 3),
            Overflow(Min, 1, 0, 0), Overflow(Max, 0, 2, 2), Division(0, 0, 0, 0));
        yield return new("preserve-group", "public int main(int n){return n+(3-3);}",
            Value(Max, Max), Value(Min, Min), Value(0, 0));
        yield return new("checked-group", "public int main(int n){return (n+3)-3;}",
            Overflow(Max), Overflow(Max-2), Value(Max-3, Max-3), Value(Min, Min));
        yield return new("require-gate", "public int main(int n){return Require(n!=0,18/n);}",
            Contract(0), Value(-6, -3), Value(9, 2), Value(0, Min));
        yield return new("fault-order", """
            public int main(int n,int count){
                var shifted=4 << count;
                var ratio=7/n;
                return if (count<0) { shifted+ratio } else { ratio+shifted };
            }
            """, Bounds(0, -1), Division(0, 32), Bounds(1, 32), Value(7, 1, 31), Value(11, 2, 1));
        yield return new("shift-bits", """
            public int main(int x,int count){return (x >>> count) ^ (x >> count);}
            """, Value(0, -1, 0), Value(Min, -1, 1), Value(-2, Min, 31), Value(0, Max, 31),
            Bounds(0, -1), Bounds(0, 32), Bounds(-7, Min), Bounds(-7, Max));
        yield return new("guarded-division", """
            bool Test(int n){return n!=0 && (n<0 || 40/n>=5);}
            public int main(int n){return if (Test(n)) { 18/n } else { 42 };}
            """, Value(42, 0), Value(-4, -4), Value(0, Min), Value(2, 8), Value(42, 9));
        yield return new("selected-fault", """
            public int main(int v,int choose){
                var q=v / -1;
                var invalid=17 << choose;
                return if (choose==32) { q } else { invalid };
            }
            """, Overflow(Min, 32), Bounds(Min, -1), Value(17, Min, 0), Value(-7, 7, 32));
        yield return new("nominal-forward", """
            public int main(int n,int count) {
                var row=Row(n==0,8/n,4 << count);
                return Decide(count,row,n);
            }
            int Decide(int count,Row r,int n){return if (r.empty) {n+count} else {r.amount};}
            record Row {bool empty; int amount; int spare;}
            """, Value(32, 0, 32), Value(-4, -2, 32), Value(2, 3, -1), Value(0, Min, Min));
        yield return new("two-records", """
            record Pair { int left; int right; }
            int Read(Pair a,int delta,Pair b){return (b.right - a.left) + delta;}
            public int main(int n){Pair p=Pair(n,7/n); return Read(p,2,Pair(n*2,8));}
            """, Value(10, 0), Value(3, 7), Value(10-Max, Max), Overflow(Min));
        yield return new("distinct-bindings", """
            int Keep(int good,int bad){return good;}
            public int main(int n){var k=Keep(12,9/n);return k * k - Keep(n,2 << n);}
            """, Value(144, 0), Value(145, -1), Value(112, 32), Overflow(Min));
        yield return new("record-result", """
            record Row { int amount; }
            Row Wrap(int x){return Row(x);}
            public int main(int n){return Wrap(n).amount;}
            """, Value(32, 32), Value(Min, Min));
        yield return new("assignment", "public int main(int n){var x=n; x=x*2; return x;}",
            Value(-6, -3), Overflow(Max));
        yield return new("update-intermediate", """
            public int main(int n){var x=n;var original=x;x+=2;x--;return x-original;}
            """, Value(1, Min), Value(1, -2), Value(1, Max-2), Overflow(Max-1), Overflow(Max));
        yield return new("saved-demand", """
            public int main(int n,int useOld){
                var x=36/n;
                var old=x;
                x=7;
                return if (useOld!=0) {old+x} else {x};
            }
            """, Value(7, 0, 0), Division(0, 1), Value(-5, -3, 1), Value(7, Min, 1));
        yield return new("rotate-demand", """
            record Triple {int a; int b; int c;}
            Triple Rotate(Triple t){return Triple(t.b,t.c,t.a);}
            public int main(int n,int count,int mode){
                var t=Triple(n,12/n,4 << count);
                var saved=t;
                t=Rotate(t);
                return if (mode==0) {t.c-saved.a} else {if (mode==1) {t.a} else {t.b}};
            }
            """, Value(0, 0, 32, 0), Value(0, Max, 32, 0), Division(0, 32, 1),
            Value(-4, -3, -1, 1), Bounds(0, -1, 2), Value(8, 0, 1, 2));
        yield return new("name-context", """
            record Totals {int Sum;}
            int sum(Totals t,int delta){return t.Sum+delta;}
            public int main(int n){return sum(Totals(n),3);}
            """, Value(3, 0), Value(Min+3, Min), Overflow(Max));
        yield return new("text-value", "public int main(int n){return Length(\"abc\")+n;}",
            Value(6, 3), Overflow(Max));
        yield return new("unicode-projection",
            "public int main(int n){var s=\"A\U0001F680e\u0301\";return CodePointAt(s,n);}", Bounds(-1), Value(65, 0), Value(0x1F680, 1), Value(101, 2), Value(0x301, 3), Bounds(4));
        yield return new("scoped-loop", """
            public int main(int stop){
                var total=0;
                for(var i=-1;i<stop;i++){
                    if(i==0){var term=8;total+=term;}
                    else{var term=8/i;total+=term;}
                }
                return total;
            }
            """, Value(0, -2), Value(0, -1), Value(-8, 0), Value(0, 1), Value(8, 2), Value(14, 4));
        yield return new("selected-limit", """
            public int main(int d,int useTotal){
                var total=3;
                for(var i=0;i<4/d;i++){total+=i;}
                return if (useTotal!=0) {total} else {9};
            }
            """, Value(9, 0, 0), Division(0, 1), Value(9, 1, 1), Value(4, 2, 1), Value(3, -1, 1));
        yield return new("utf16-edit-a", "/*\U0001F680*/\r\npublic int main(int n){ // draft\nreturn n+13;}",
            Value(13, 0), Overflow(Max), Value(0, -13));
        yield return new("utf16-edit-b", "/*\U0001F680*/\r\npublic int main(int n){ // draft\nreturn n-13;}",
            Value(-13, 0), Value(Max-13, Max), Overflow(Min));
    }

    // '#' marks the expected first reference diagnostic in the original text.
    internal static readonly Rejection[] Invalid =
    [
        new("missing-value", "MS2004", "/*\U0001F680*/\r\npublic int main(){\n  return 3 * #;}"),
        new("missing-close", "MS2001", "public int main(int x){\r\nreturn (x-2#;}"),
        new("bad-token", "MS1001", "/*\U0001F4E6*/ public int main(){\r\n return 7 + /*\U0001F680*/ #@;}"),
        new("missing-eof", "MS2001", "public int main(){\n return 1; // end \U0001F680\r\n#"),
        new("broken-comment", "MS1002", "public int main(){return 3;}\r\n#/*open \U0001F680"),
        new("missing-operand", "MS2005", "int F(int x,int y){return x-y;}\npublic int main(){return F(1,#,3);}"),
        new("unknown-name", "MS5105", "public int main(int n){\r\n/*\U0001F680*/return n+#absent;}"),
        new("unselected-name", "MS5105", "public int main(int n){return if (true) {n} else {#absent};}"),
        new("duplicate-local", "MS5104", "public int main(int n){var y=n;\nvar #y=n+1;return y;}"),
        new("parameter-write", "GV2043", "public int main(int n){#n=n+1;return n;}"),
        new("loop-scope", "MS5105",
            "public int main(int n){var t=0;for(var k=1;k<n;k++){t+=k;}return t+#k;}"),
        new("wrong-arity", "MS5107", "int CombineTerms(int a,int b){return a+b;} public int main(){return #CombineTerms(7);}")
    ];

    // Isolate a reserved built-in name from the ordinary arity check.
    internal static readonly Rejection Reserved = new("reserved-sum", "MS5103",
        "int #Sum(int a,int b){return a+b;} public int main(){return Sum(7,3);}");

    // Older snapshots reject the nested field. Execute it on supporting builds.
    internal static readonly Sample[] Outside =
    [
        new("nested-record", """
            record Row { int amount; }
            record Invoice { #Row row; }
            public int main(int n){return Invoice(Row(n)).row.amount;}
            """, Value(-11, -11))
    ];
}
