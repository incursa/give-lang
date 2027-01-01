// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.Library;
using Monad.MapExecution;

internal static class MembershipCilChecks
{
    private delegate int Kernel(long[] input, out long value);

    internal static void Run()
    {
        const string set = "n==0 || n==3 || n==11 || n==63";
        string Chain(int count) => string.Join(" || ", Enumerable.Range(0, count).Select(i => $"n=={i}"));
        Check($"return if({set}){{7}}else{{8}};", 1);
        Check($"return if({set}){{7}}else{{8}};", 1, narrow: true);
        Check($"var match={set};return if(match){{1}}else{{0}} + if(match){{4}}else{{2}};", 1);
        Check($"return if({Chain(16)}){{7}}else{{8}};", 1);
        Check($"return if({Chain(17)}){{7}}else{{8}};", 0);
        Check($"return if({Chain(3)}){{7}}else{{8}};", 0);
        Check($"return if({set}){{7}}else{{if(n==2||n==4||n==6||n==8){{1}}else{{2}}}};", 2);
        // True and false arms remain lazy, even inside the selected expression.
        Check($"return if(n<0){{Require(n!=-1,n)}}else{{if({set}){{10}}else{{1/n}}}};", 1);
        Check($"return if({set}){{1/n}}else{{10}};", 1);
        Check($"var p=1/n;return if({set}){{10}}else{{11}};", 0, serial: true);

        // The input slot comes from the load, even if the first literal
        // is 63. Each subsequent equality may have its own orientation.
        Check("return if(63==n||3==n||11==n||0==n){7}else{8};", 1);
        Check("return if(63==n||n==3||11==n||n==0){7}else{8};", 1, narrow: true);
        Check("return if(n==0||3==n||11==n||63==n){1/n}else{Require(n!=5,8)};", 1);
        Check("return if(0==n||3==n||11==n||3==n){7}else{8};", 0);
        Check("return if(0==n||3==n||11==n||64==n){7}else{8};", 0);
        Check("return if(0==n||(3==n||(11==n||63==n))){7}else{8};", 1);
        Check("return if((0==n||3==n)||(11==n||63==n)){7}else{8};", 1);
        Check("return if(0==n||3==n||11==n||Require(n!=5,63)==n){7}else{8};", 0);
        Check("return if(0==p.x||3==p.y||11==p.x||63==p.x){7}else{8};", 0, pair: true);
        Check("var h=0==n||3==n;var a=h||11==n||63==n;return if(a){if(h){1}else{2}}else{3};", 0);

        // Nested joins may feed another join, but no inner value may escape.
        const string grouped = "(n==0||3==n)||(n==11||63==n)";
        Check($"return if({grouped}){{1/n}}else{{Require(n!=5,8)}};", 1, narrow: true);
        Check($"var hit={grouped};return if(hit){{1}}else{{2}}+if(hit){{3}}else{{4}};", 1);
        Check($"return if(n<0){{1}}else{{if({grouped}){{2}}else{{3}}}};", 1);
        Check("return if((n==0||(n==3||n==11))||n==63){7}else{8};", 1);
        Check("var r=n==11||n==63;var a=(n==0||n==3)||r;return if(a){if(r){1}else{2}}else{3};", 0);
        Check("var r=n==11||n==63;var a=(n==0||n==3)||r;return if(r){1}else{if(a){2}else{3}};", 0);
        Check("return if((n==0||n==3)||(n==11||n==3)){7}else{8};", 0);
        Check("return if((n==0||n==3)||(n==11||n==64)){7}else{8};", 0);
        Check("return if((n==0||n==3)||(n==11&&n==63)){7}else{8};", 0);
        Check("return if((n==0||n==3)||(n==11||n==Require(n!=5,63))){1/n}else{8};", 0);
        Check("return if((p.x==0||p.x==3)||(p.y==11||p.x==63)){7}else{8};", 0, pair: true);
        Check("var v=if(n==0){1}else{n};return if((v==0||v==3)||(v==11||v==63)){7}else{8};", 0);
        Check("return if((n==0||n==3)||(n==1/(n-3)||n==Require(n!=5,63))){7}else{8};", 0);
        string Right(int n) => n == 0 ? "n==0" : $"n=={n}||({Right(n-1)})";
        Check($"return if({Right(15)}){{7}}else{{8}};", 1);
        Check($"return if({Right(16)}){{7}}else{{8}};", 0);

        Check("return if(n==1||n==3||n==3||n==4){7}else{8};", 0);
        Check("return if(n==0||n==3||n==11||n==64){7}else{8};", 0);
        Check("return if(n==0||n==3||n==11||n==-1){7}else{8};", 0);
        Check("return if(n==0||n!=3||n==11||n==63){7}else{8};", 0);
        Check("return if(n!=0 && n!=3 && n!=11 && n!=63){7}else{8};", 0);
        Check("return if(n==0||n==3||n==11||n==1/(n-1)){7}else{8};", 0);
        Check("return if(n==0||n==3||n==11||n==Require(n!=5,63)){7}else{8};", 0);
        // Another consumer of an intermediate match needs its original value.
        const string partial = "var hit=n==0||n==3;var all=hit||n==11||n==63;";
        Check(partial + "return if(all){if(hit){1}else{2}}else{3};", 0);
        Check(partial + "return if(hit){1}else{if(all){2}else{3}};", 0);
        Check("var v=if(n==0){1}else{n};return if(v==0||v==3||v==11||v==63){7}else{8};", 0);
        Check("return if(p.x==0||p.y==3||p.x==11||p.y==63){7}else{8};", 0, pair: true);
        Check($"var sum=0;for(var i=0;i<2;i++){{sum=sum+1;}}return if({set}){{sum}}else{{n}};",
            0, narrow: true);
    }

    private static void Check(string body, int masks, bool narrow = false, bool serial = false, bool pair = false)
    {
        string type = narrow ? "int" : "long";
        string source = (pair ? "record P{long x;int y;} " : "") + (serial ? "serial " : "") +
            $"{type} main(" + (pair ? "P p" : type + " n") + "){" + body + "}";
        var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(source, "Membership.gv")));
        var original = result.Scalar ?? throw new Exception(source + string.Join(", ", result.Diagnostics));
        var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(original.Write()));
        var method = Assembly.Load(Cil.EmitNumeric(plan)).GetType("Give.Generated.Numeric")!.GetMethod("Run")!;
        var instructions = FixedEditCilChecks.Decode(method.GetMethodBody()!.GetILAsByteArray()!).ToArray();
        int actual = instructions.Count(op => op == OpCodes.Shr_Un);
        if (actual != masks) throw new Exception($"{source} expected {masks} membership masks, got {actual}.");
        var run = method.CreateDelegate<Kernel>();
        long[] edges = [long.MinValue, int.MinValue, -64, -1, 64, 67, 127, int.MaxValue,
            1L << 32, (1L << 32) + 3, long.MaxValue];
        foreach (long n in edges.Concat(Enumerable.Range(0, 64).Select(i => (long)i)))
        {
            int other = 63 - (int)(n & 63);
            object input = pair ? new PublishedRecord("P", new Dictionary<string, object> { ["x"] = n, ["y"] = other })
                : narrow ? (object)(int)n : n;
            (int, long) expected;
            if (narrow && (int)n != n) expected = (5, 0);
            else
            {
                try { expected = (0, Convert.ToInt64(ScalarRunner.RunChecked(plan, input))); }
                catch (OverflowException) { expected = (1, 0); }
                catch (DivideByZeroException) { expected = (2, 0); }
                catch (ContractException) { expected = (4, 0); }
            }
            int status = run(pair ? [n, other] : [n], out long value);
            if ((status, value) != expected)
                throw new Exception($"{source} at {n} expected {expected}, got {(status, value)}");
        }
    }
}
