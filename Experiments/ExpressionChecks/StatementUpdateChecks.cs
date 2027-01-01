// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

internal static class StatementUpdateChecks
{
    public static void Run()
    {
        int[] inputs = [-33, -2, 0, 1, 5, 31];
        foreach (var (op, eval) in new (string, Func<int, int>)[] {
            ("++", n => n + 1), ("--", n => n - 1),
            ("+=2*4", n => n + 8), ("-=2+3", n => n - 5), ("*=1+2", n => n * 3),
            ("/=1+2", n => n / 3), ("%=-3", n => n % -3),
            ("&=10", n => n & 10), ("|=5", n => n | 5), ("^=9", n => n ^ 9),
            ("<<=1+1", n => n << 2), (">>=1+2", n => n >> 3), (">>>=1+3", n => n >>> 4)
        })
            BlockChecks.Compare("int x=n;x" + op + ";return x;", inputs, n => eval(n));

        BlockChecks.Compare("int x=n;var old=x;x+=x*2;return old*10+x;", inputs, n => n*13);
        BlockChecks.Compare("string s=\"x\";s+=n+2;return s;", inputs,
            n => "x" + (n+2).ToString(System.Globalization.CultureInfo.InvariantCulture), "string");
        BlockChecks.Compare("var x=n;for(int i=0;i<3;i++){x+=i+1;}return x;", inputs, n => n+6);
        BlockChecks.Compare("var v=n;if(n>0){v--;}else{v++;}return v;", inputs, n => n>0 ? n-1 : n+1);
        BlockChecks.Compare("var x=n;{var n2=x+1;x+=n2;}return x;", inputs, n => 2*n+1);
        BlockChecks.Compare("var x=n;x++;return x;", [int.MaxValue], _ => typeof(OverflowException));
        BlockChecks.Compare("var x=n;x--;return x;", [int.MinValue], _ => typeof(OverflowException));
        BlockChecks.Compare("var x=n;x/=n;return x;", [0], _ => typeof(DivideByZeroException));
        BlockChecks.Compare("var x=n;if(n==1){x/=0;}return 7;", [1, 2], _ => 7);
        BlockChecks.Compare("var x=n;return x + +n - -n;", inputs, n => n*3);

        // In expression position these remain two pre-existing unary signs.
        BlockChecks.Compare("var x=n;return ++x + --x + x;", inputs, n => 3*n);

        foreach (string body in new[] {
            "n++;return n;", "var x=n;return x++;", "var x=n;++x;return x;",
            "var x=n;return (x+=1);", "var x=n;x+ =1;return x;", "var x=n;x- -;return x;",
            "var x=n;x+++2;return x;", "var x=n;x+=;return x;", "var s=\"x\";s++;return n;",
            "var xs=Append(int[](),n);xs[0]+=n;return n;", "for(var i=0;i<n;i++){i++;}return n;",
            "var x=n;var f=(int y)=>{x+=y;return x;};return f(n);"
        })
        {
            string source = "int main(int n){" + body + "}";
            var tree = SyntaxTree.ParseGiveText(new(source, "Updates.gv"));
            if (tree.ToFullString() != source || DataCompiler.BindGive(tree).Diagnostics.IsEmpty)
                throw new Exception("Accepted invalid update or lost syntax in " + source);
        }
        Console.WriteLine("PASS 13 local update statements, checked failures, scopes, lazy use and invalid positions");
    }
}
