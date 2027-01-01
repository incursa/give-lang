// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.Library;

internal static partial class NumericChecks
{
    private static void SharedProjections(Func<string,ScalarPlan> source)
    {
        long[][] inputs = [.. Enumerable.Range(-8, 18).Select(n => new long[] {n}),
            [int.MinValue], [int.MaxValue]];

        void Check(string body, Func<long, (int, long)> expected, int? loops = null)
        {
            var plan = source($"int main(int n){{{body}}}");
            Verify(plan, inputs, row => expected(row[0]));
            // The Metal visit budget is charged once per generated loop
            // back edge. Count sites, not conditional blocks or status checks.
            string shader = NumericMetal.Emit(plan);
            int sites = shader.Split("remaining--", StringSplitOptions.None).Length - 1;
            if (loops.HasValue && sites != loops)
                throw new Exception($"Expected {loops} loop sites, generated {sites} for {body}.");
        }

        // All alternatives read the same tuple. Neither of the two bad
        // fields may fail a request for another field of the same result.
        Check("""
            var a=7; var b=9; var c=2147483647; var d=1;
            for(var i=0;i<3;i++){
                a+=i; b+=2; c+=1; d=d/(i-i);
            }
            var first=if(n<0){a}else{b};
            var second=if(n==1){c}else{d};
            return if(n<=0){first}else{second};
            """, n => n switch { <0 => (0,10), 0 => (0,15), 1 => (1,0), _ => (2,0) }, 1);

        // A possibly failing top-level selector is evaluated first.
        const string shared = """
            var a=3; var b=5;
            var count=Require(n!=0,2);
            for(var i=0;i<count;i++){a+=1; b+=2;}
            """;
        Check(shared + "return if(8/n>0){a}else{b};",
            n => n == 0 ? (2,0) : (0,8/n > 0 ? 5 : 9), 1);

        // A nested test can beat the producer's failing header. A third
        // alternative may also skip that producer completely.
        Check(shared + "return if(n<0){a}else{if(8/n>0){a}else{b}};",
            n => n == 0 ? (2,0) : (0,n < 0 || 8/n > 0 ? 5 : 9));
        Check(shared + "return if(n<0){a}else{if(n==0){17}else{b}};",
            n => (0,n < 0 ? 5 : n == 0 ? 17 : 9));
        Check(shared + "return if(n>0){a}else{Require(2/n<=0,b)};",
            n => n == 0 ? (2,0) : (0,n > 0 ? 5 : 9));

        // Similar-looking producers with opposite domains have different
        // identities. Neither one runs on the other branch.
        Check("""
            var x=1; var y=2;
            var count=Require(n<0,2);
            for(var i=0;i<count;i++){x+=1;y+=2;}
            var a=1; var b=2;
            var other=Require(n>=0,2);
            for(var i=0;i<other;i++){a+=1;b+=2;}
            return if(n<0){x+y}else{a+b};
            """, _ => (0,9), 2);
    }
}
