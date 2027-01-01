// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.Library;

internal static partial class TypedChecks
{
    private static void ObservationCases(Action<string, EntryPackage, object[][]> check)
    {
        void Run(string name, string code, params int[] inputs) =>
            check(name, Package("namespace Sample; " + code, BrowserEntry),
                inputs.Select(i => new object[] { i }).ToArray());

        Run("attempt-result", """
            int Read(IntResult item) {
                return if (item.ok != 0) { item.value } else { 0 - item.error };
            }
            public int main(int n) { return Read(Attempt(24/n)); }
            """, -1, 0, 1, 2, int.MinValue);
        Run("attempt-all", """
            public int main(int n) {
                return Attempt(n+1).error + 10*Attempt(24/n).error +
                    100*Attempt((int)1[n]).error + 1000*Attempt(Require(n>0,n)).error +
                    10000*Attempt((char)n).error;
            }
            """, int.MinValue, -1, 0, 1, 31, 32, 0xd800, 0x110000, int.MaxValue);
        Run("bit-access", "public int main(int n){return (int)(-2)[n];}",
            int.MinValue, -1, 0, 1, 31, 32, int.MaxValue);
        Run("bit-invert", "public int main(int n){return (int)~(bit)n;}", -1, 0, 1, 2);
        Run("bit-access-end", "public int main(int n){return (int)(-2)[^n];}",
            int.MinValue, -1, 0, 1, 31, 32, 33, int.MaxValue);
        Run("bit-replace", "public int main(int n){return (-1).WithBit(n,0);}", -1, 0, 1, 31, 32);
        Run("bit-replace-end", "public int main(int n){return 0.WithBit(^n,1);}", -1, 0, 1, 31, 32, 33);
        Run("attempt-default", """
            public int main(int n) {
                var saved=Attempt(60/n);
                return saved.error*100 + saved.value;
            }
            """, 0, -4, 5);
        Run("attempt-later-demand", """
            public int main(int n) {
                var original=10/n;
                return Recover(original,11) + original;
            }
            """, 0, 1, 2);
        Run("fallback-lazy", "public int main(int n){return Recover(80/n,14/(n-1));}",
            0, 1, 4);
        Run("fallback-fault", "public int main(int n){return Recover(80/n,2147483647+1);}",
            0, 1, 2);
        Run("optional-predicate", "public int main(int n){return Optional(4/n>0,12/(n-1)).value;}",
            -1, 0, 1, 2, 4, 10);
        Run("optional-handler", """
            int Read(IntOption v){return if(v.hasValue!=0){v.value}else{-1};}
            public int main(int n){return Read(Optional(n!=0,60/n));}
            """, -1, 0, 1, 15);
        Run("optional-bytes", "public bytes main(int n){return Optional(n>=0,Byte(n)).value;}",
            -1, 0, 1, 255, 256);
        Run("optional-text", "public bytes main(int n){return Utf8(Optional(n>=0,CodePoint(n)).value);}",
            -1, 0, 65, 0xd800, 0x1f3b8);
        Run("optional-flag", "public int main(int n){return if(Optional(n!=0,6/n>0).value){1}else{0};}",
            -1, 0, 1, 6, 7);
        Run("optional-char", "public int main(int n){return (int)Optional(n>=0,(char)n).value;}",
            -1, 0, 65, 0xd800, 0x1f3b8);
        Run("attempt-bytes", "public bytes main(int n){return Attempt(Byte(n)).value;}", -1, 0, 255, 256);
        Run("attempt-text", "public bytes main(int n){return Utf8(Attempt(CodePoint(n)).value);}",
            -1, 0, 65, 0x10ffff, 0x110000);

        const string pair = """
            record Pair {int first; int second;}
            Pair Make(int n){return Pair(7,8/n);}
            """;
        Run("record-recover", pair + """
            public int main(int n){return Recover(Make(n),Pair(42,1/(n-2))).first;}
            """, 0, 1, 2);
        Run("record-recover-second", pair + """
            public int main(int n){return Recover(Make(n),Pair(42,1/0)).first;}
            """, 0, 1, 2);
        Run("record-fault-order", pair + """
            public int main(int n){return Attempt(Pair(2147483647+n,1/0)).error;}
            """, -1, 0, 1, int.MaxValue);
        Run("resolve-record", pair + """
            int Good(Pair item){return item.first+item.second;}
            int Bad(int error){return 0-error;}
            public int main(int n){return Resolve(Attempt(Make(n)),Good,Bad);}
            """, 0, 1, 2);
        Run("record-projection", pair + """
            public int main(int n){return Attempt(Make(n)).value.first;}
            """, 0, 2);
        Run("nested-recovery", pair + """
            record Box { Pair item; int count; }
            public int main(int n) {
                var result=Attempt(Box(Make(n),9));
                return if(result.ok){result.value.item.second}else{result.error};
            }
            """, -1, 0, 2);
        Run("nested-record-gate", pair + """
            record Box { Pair item; int count; }
            public int main(int n) {
                var result=Attempt(Make(n));
                return Attempt(Box(result.value,9)).error;
            }
            """, 0, 2);
        Run("validated-record", """
            record Size { int value; requires Valid; }
            bool Valid(int value){return value>0;}
            public int main(int n){return Recover(Size(n),Size(9)).value;}
            """, -2, 0, 3);
        Run("recover-call", """
            int Read(int n){return 1/n;}
            public int main(int n){return Recover(Read(n),8);}
            """, 0, 1);
        Run("recover-serial-order", pair + """
            public serial int main(int n){var prior=1/n;return Recover(Make(n),Pair(9,7)).first;}
            """, 0, 2);

        // Each next field depends on a delayed field in the preceding
        // activation. A handler inside that chain must see its own failure.
        Run("recursive-recovery", """
            int CountDown(int left,int value) {
                if(left<=0){return value;}
                return CountDown(left-1,Recover(value,10)+1);
            }
            public int main(int n){return CountDown(n,1/0);}
            """, -1, 0, 1, 63, 64, 65, 127, 255, 1025, 4096);
        Run("recursive-swap", """
            int Swap(int first,int left,int second) {
                if(left<=0){return first;}
                return Swap(second,left-1,first);
            }
            public int main(int n){return Swap(41,n,17);}
            """, -1, 0, 1, 2, 63, 64, 65, 4097);
        Run("recursive-stride", """
            int Advance(int current,int end) {
                if(current>=end){return current;}
                return Advance(current+2,end);
            }
            public int main(int n){return Advance(n,2147483647);}
            """, int.MaxValue-2, int.MaxValue-1, int.MaxValue);
        Run("recursive-unused", """
            int Advance(int remaining,int good,int unused) {
                if(remaining<=0){return good;}
                return Advance(remaining-1,good+1,1/(remaining-remaining));
            }
            public int main(int n){return Advance(n,17,1/(n-n));}
            """, -1, 0, 1, 64, 4096);
        Run("recursive-propagation", """
            int CountDown(int left,int value) {
                if(left<=0){return value;}
                return CountDown(left-1,value+1);
            }
            public int main(int n){return Attempt(CountDown(n,2147483646)).error;}
            """, -1, 0, 1, 2, 63, 64, 65, 511, 4096);

        // Only the frontend can establish progress. The target consumes
        // the resulting finite iteration and never legitimizes a call cycle.
        try
        {
            _ = Package("""
                namespace Sample;
                int Loop(int left) { if(left<=0){return 0;} return Loop(left); }
                public int main(int n) { return Loop(n); }
                """, BrowserEntry);
            throw new Exception("Accepted a nondecreasing self-call.");
        }
        catch (InvalidDataException error) when (error.Message.Contains("MS5110", StringComparison.Ordinal)) { }

        static Plan Call(string callee) => Plan.Create([
            new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
            new(2, Form.Apply, "call." + callee, "int", [1], [], [])
        ], 2);
        foreach (string next in new[] { BrowserEntry, "Sample.Other" })
        {
            try
            {
                var cycle = new EntryPackage([new(BrowserEntry, Call(next)), new("Sample.Other", Call(BrowserEntry))],
                    [BrowserEntry]);
                _ = BrowserWasm.EmitStandalone(cycle, BrowserEntry);
                throw new Exception("Published a recursive call cycle.");
            }
            catch (InvalidDataException error) when (error.Message.StartsWith("Cycle at ", StringComparison.Ordinal)) { }
        }
    }
}
