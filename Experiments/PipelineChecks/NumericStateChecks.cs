// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

internal static partial class NumericChecks
{
    private static void NumericState(Func<string,ScalarPlan> source)
    {
        long[][] inputs = [.. Enumerable.Range(-20, 52).Select(n => new long[] {n}),
            [int.MinValue], [int.MaxValue - 1L], [int.MaxValue]];
        void Check(string body) => Verify(source($"int main(int n){{{body}}}"), inputs);

        // A strict left recurrence demands every nested reduction. The
        // count and unrelated failed field must not get ahead of that read.
        Check("""
            var subtotal=if(n==-2){1/(n+2)}else{n};
            var count=0;
            for(var i=0;i<4;i++){
                count=count+1;
                for(var j=0;j<3;j++){
                    subtotal=subtotal + Require(n!=-2, 8/(j+n));
                }
            }
            return subtotal+count;
            """);

        // The result of a positive inner fold must pass through the
        // same producer on either selection. Propagate only that fact.
        // The middle transform can have zero visits.
        foreach (bool stop in new[] { false, true })
            Check("""
                var seed=n;
                var sum=0;
                var steps=if(n<0){0}else{n%5};
                for(var i=0;i<4;i++){
                    var x=0;
                    var y=0;
                    for(var j=0;j<2;j++){
                        seed=seed+1;
                        x=seed-2;
                        y=if(j==1){30/(n-i)}else{seed};
                    }
                    for(var k=0;k<steps;k++){
                        x=x+1;
                        y=y+x;
                    }
                    for(var q=0;q<2;q++){
                        sum=sum+if(q==0){x}else{y};
                    }
                    STOP
                }
                return sum;
                """.Replace("STOP", stop ? "if(sum==0 && i==3){break;}" : ""));

        // Invalid initial fields and updates may be hidden or overwritten.
        // A failed predecessor may also be needed several visits later.
        Check("""
            var x=4/(n-n);
            var y=n;
            for(var i=0;i<3;i++){
                if(i==1){x=20;}
                y+=1;
            }
            if(n==2){return x;}
            return y;
            """);
        Check("""
            var x=n;
            var y=15;
            for(var i=0;i<4;i++){
                if(i==0){x=n/(n-n);}
                if(i==1){y=x+1;}
                if(i==2){x=77;}
            }
            if(n<0){return y;}
            return x;
            """);
        // Both failed. The first requested field decides the result.
        Check("""
            var a=n;
            var b=1;
            for(var i=0;i<2;i++){
                a=Require(n<0,a);
                b=2147483647+b;
            }
            if(n==1){return a+b;}
            if(n==2){return b+a;}
            return a;
            """);
        // A stop condition reads state before publishing the new fields.
        Check("""
            var next=0;
            var total=0;
            for(var i=0;i<5;i++){
                if(next>3){break;}
                total=total+n;
                next=10/(n-i);
            }
            return total;
            """);
        // Snapshot updates are simultaneous, including self-copies.
        Check("""
            var x=n;
            var y=1;
            var z=2;
            for(var i=0;i<7;i++){
                var old=x;
                x=y;
                y=z;
                z=old;
            }
            return x+y*2+z*3;
            """);
        // An unused recurrence has no live projection or required edge.
        Check("""
            var answer=5;
            var spare=0;
            for(var i=0;i<7;i++){
                answer+=n;
                spare=spare+1/(n-i);
            }
            return answer;
            """);
        Check("""
            var position=0;
            var total=0;
            while(position<n && total<10){
                if(position==2){position+=2;continue;}
                if(position==6){return 100+total;}
                total++;
                position++;
            }
            return total;
            """);
        Check("""
            var x=0;
            var y=n;
            var flag=false;
            for(var i=0;i<5;i++){
                flag=!flag;
                if(flag){x=y;}
                y=if(n==i){1/(i-n)}else{x+i};
            }
            return if(n==2){y}else{x};
            """);
    }
}
