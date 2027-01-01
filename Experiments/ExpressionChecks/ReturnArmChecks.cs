// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

internal static class ReturnArmChecks
{
    private static SyntaxTree Parse(string code) => SyntaxTree.ParseGiveText(new(code, "Arms.gv"));

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception("Return arm: " + detail);
    }

    private static void Reject(string body, string code)
    {
        var tree = Parse("int main(int n){" + body + "}");
        var binding = DataCompiler.BindGive(tree);
        Check(binding.Diagnostics.Any(d => d.Code == code) && binding.Plan().Scalar == null,
            body + "\n" + string.Join("\n", binding.Diagnostics));
    }

    public static void Run()
    {
        // Preserve the source marker through terminal chains. Only a shorthand
        // return opens a block at the return keyword itself.
        const string chain = "if(n<0) /* sign */ return -n; else if(n==0){return 9;} else\r\nreturn n;";
        string code = "int main(int n){" + chain + "}";
        var tree = Parse(code);
        var arms = tree.Root.DescendantNodes().OfType<ReturnArmSyntax>().Where(a => a.IsShorthand).ToArray();
        Check(tree.Diagnostics.IsEmpty && tree.MissingTokens.IsEmpty && tree.ToFullString() == code &&
            arms.Length == 2 && arms.All(a => code.AsSpan(a.Span.Start, a.Span.Length).StartsWith("return ")),
            "projected arms");
        var guard = Parse("int main(int n){if(n==0)return 0;return 1;}");
        var block = guard.Root.DescendantNodes().OfType<BlockSyntax>().Single(b => b.Name.Kind == TokenKind.Return);
        Check(block.Statements is [TransferSyntax { Kind: Transfer.Return } t] &&
            t.Name == block.Name && block.Span == t.Span, "implicit block");
        Check(!SyntaxTree.ParseText("int main(int n){if(n<0)return 0;else return n;}").Diagnostics.IsEmpty,
            "changed the earlier parser profile");
        var old = Parse("int main(int n){if(n<0){return -n;}else{return n;}}");
        Check(old.Diagnostics.IsEmpty && old.Root.Functions.Single().ConditionalReturn is
            { Then.IsShorthand: false, Else.IsShorthand: false }, "braced projection");
        var broken = Parse("int main(int n){if(n==0)return;else return 2;}int Next(int n){return n;}");
        Check(broken.Diagnostics.Any(d => d.Code == "MS2004") && broken.Root.Functions.Last().Name.Text == "Next",
            "missing expression swallowed a declaration");

        // Compare checks scalar and retained execution, guided and checked.
        int[] rows = [-2, 0, 1, 2, 3, 5];
        BlockChecks.Compare(chain, rows, n => n == 0 ? 9 : Math.Abs(n));
        BlockChecks.Compare("return Pick<int>(n,n,1);", rows, n => n > 0 ? n : 1,
            definitions: "T Pick<T>(T a,int n,T b){if(n>0)return a;else return b;}");
        BlockChecks.Compare("if(n==0) return 7; return 12/n;", rows, n => n == 0 ? 7 : 12/n);
        BlockChecks.Compare("if(n!=0){return n;}else return 1/n;", rows,
            n => n == 0 ? typeof(DivideByZeroException) : n);
        BlockChecks.Compare("if(n==0) return if(n<1){2}else{1/n}; else return n;", rows, n => n == 0 ? 2 : n);

        foreach (bool named in new[] { false, true })
        {
            string prefix = named ? "int q=12/n;" : "";
            string q = named ? "q" : "12/n";
            BlockChecks.Compare(prefix + $"if(n==0||{q}<3) return 7; return {q};", rows,
                n => n == 0 || 12/n < 3 ? 7 : 12/n);
            BlockChecks.Compare(prefix + $"if(n!=0&&{q}>3) return {q}; else return 7;", rows,
                n => n != 0 && 12/n > 3 ? 12/n : 7);
        }

        BlockChecks.Compare("""
            for(int i=0;i<n;i++){
                if(i==0||12/i>3) continue; else return i;
            }
            return 0;
            """, rows, n => n > 4 ? 4 : 0);
        BlockChecks.Compare("""
            int sum=0;
            for(int i=0;i<n;i++){
                if(i==0) continue;
                for(int j=0;j<n;j++){
                    if(j==0) continue;
                    if(j>2) break;
                    if(i==2){if(j==1) return sum; else return 1/0;}
                    sum+=1;
                }
            }
            return sum;
            """, rows, n => n <= 1 ? 0 : n == 2 ? 1 : 2);
        BlockChecks.Compare("""
            var f=(int x)=>{if(x<0) return -x; return x;};
            if(n<0){int y=f(n); if(y>0) return y;}
            int y=n+1;
            return y;
            """, rows, n => n < 0 ? -n : n+1);

        Reject("if(n==0) return 1;", "GV2040");
        Reject("if(n==0) return 1; else return 2; return 3;", "GV2041");
        Reject("if(false) return missing; return 3;", "MS5105");
        Reject("if(n==0){int y=1;return y;}else return y;", "MS5105");
        Reject("if(n==0) return false; return n;", "MS5109");
        Reject("if(n==0) return 1 else return 2;", "MS2001");
        Reject("int x=0;if(n==0) x=1;return x;", "MS2001");
        Reject("if(n==0) return 0;else int x=0;return n;", "MS2001");
        Reject("if(n==0) if(n>0) return 3;else return 1;return 0;", "MS2001");
        Reject("for(int i=0;i<n;i++) return 1;return 0;", "MS2001");
        Console.WriteLine("PASS Give single-return branches, nested exits, scope and short-circuit demand");
    }
}
