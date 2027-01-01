// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Reference answers belong to the caller. A # in a valid case marks the
// only known refusal point on older compilers. Remove it before either run.
internal static partial class Corpus
{
    internal static IEnumerable<Sample> ParityPrograms()
    {
        // Transfer all three old values together. Visits 0 and 3 agree,
        // but sequential writes would lose the original first value.
        yield return new("tail-rotate", """
            int Turn(int a,int n,int b,int c){
                if(n<=0){return a;}
                return Turn(b,n-1,c,a);
            }
            public int main(int n){return Turn(-7,n,11,23);}
            """, Value(-7, -1), Value(-7, 0), Value(11, 1), Value(23, 2), Value(-7, 3),
            Value(-7, 99999), Value(11, 100000), Value(23, 100001));

        yield return new("tail-capped", """
            int Bill(int n,int paid,int cap){
                return if(n>0 && paid<cap){Bill(n-1,paid+3,cap)}else{paid};
            }
            public int main(int days,int cap){return Bill(days,2,cap);}
            """, Value(2, 0, 10), Value(2, 7, -1), Value(5, 1, 7),
            Value(8, 7, 7), Value(11, 3, 12), Value(11, 100, 11));

        // The terminal cursor is demanded even when the result ignores it.
        yield return new("tail-stride", """
            int Visit(int i,int stop,int seen){
                if(i>=stop){return seen;}
                return Visit(i+3,stop,seen+1);
            }
            public int main(int i,int stop){return Visit(i,stop,0);}
            """, Value(0, 8, 3), Value(1, 2, 3), Value(3, -3, 4),
            Value(1, Max-3, Max), Overflow(Max-2, Max), Overflow(Max-1, Max), Value(0, Max, Max));

        yield return new("tail-total", """
            int Total(int n,int carry){
                if(n<=0){return carry;}
                return Total(n-1,carry+n);
            }
            public int main(int n,int seed){return Total(n,seed);}
            """, Value(9, 0, 9), Value(7, 4, -3), Value(Max, 1, Max-1), Overflow(1, Max),
            Value(2147450880, 65535, 0), Overflow(65536, 0));

        yield return new("tail-dormant", """
            int Charge(int n,int rate,int balance){
                if(n<=0){return balance;}
                return Charge(n-1,rate,balance+rate);
            }
            public int main(int n,int d){return Charge(n,24/d,11);}
            """, Value(11, -1, 0), Value(11, 0, 0), Division(1, 0), Value(-1, 2, -4));

        // The caller projects a subrecord returned by a forward declaration.
        // A sibling can carry a distinct fault all the way through the helper.
        yield return new("nested-demand", """
            record Bill{#Line line;int extra;}
            record Line{int amount;int spare;}
            public int main(int d,int shift,int use){
                var bill=Make(d,shift);
                return if(use==0){bill.line.amount}else{if(use==1){bill.line.spare}else{bill.extra}};
            }
            Bill Make(int d,int shift){return Bill(Line(48/d,3<<shift),d+1);}
            """, Value(12, 4, 32, 0), Division(0, -1, 0), Bounds(0, 32, 1),
            Value(6, 0, 1, 1), Value(1, 0, -1, 2), Overflow(Max, 32, 2));

        yield return new("nested-swap", """
            record Bin{int count;int code;}
            record Shelf{#Bin near;Bin far;}
            Shelf Exchange(Shelf s){return Shelf(s.far,s.near);}
            public int main(int n){
                var s=Shelf(Bin(4,3),Bin(7,1));
                for(var i=0;i<n;i++){s=Exchange(s);}
                return s.near.count*10+s.far.code;
            }
            """, Value(41, -1), Value(41, 0), Value(73, 1), Value(41, 2), Value(73, 9));

        yield return new("nested-unicode", """
            record Word{string text;}
            record Badge{int prefix;#Word label;}
            Word SelectWord(Badge b){return b.label;}
            public int main(int i){
                return CodePointAt(SelectWord(Badge(1/i,Word("X🚲é"))).text,i);
            }
            """, Value(88, 0), Value(0x1F6B2, 1), Value(101, 2), Value(0x301, 3), Bounds(-1), Bounds(4));

        foreach (int depth in new[] { 2, 4, 8 })
        {
            var declarations = "record Layer0{int value;}";
            string construct = "Layer0(n)", path = ".value";
            for (int i = 1; i < depth; i++)
            {
                string marker = i == 1 ? "#" : "";
                declarations += $"record Layer{i}{{{marker}Layer{i-1} sub;}}";
                construct = $"Layer{i}({construct})";
                path = ".sub" + path;
            }
            yield return new($"nested-path-{depth}", declarations +
                $"public int main(int n){{return {construct}{path};}}",
                Value(Min, Min), Value(0, 0), Value(Max, Max));
        }

        const string identity = "#T Keep<T>(T item){return item;}";
        yield return new("generic-explicit", identity + "public int main(int n){return Keep<int>(n);}",
            Value(Min, Min), Value(-1, -1), Value(Max, Max));
        yield return new("generic-inferred", identity + "public int main(int n){return Keep(Keep(n+1));}",
            Value(1, 0), Value(Max, Max-1), Overflow(Max));
        yield return new("generic-two-types", identity + """
            public int main(int n){return if(Keep(n>0)){Keep(n)}else{Keep<int>(-3)};}
            """, Value(-3, -1), Value(-3, 0), Value(9, 9));
        yield return new("generic-record", identity + """
            record Chip{int key;int other;}
            public int main(int n){return Keep(Chip(n,8/n)).key;}
            """, Value(0, 0), Value(-3, -3), Value(Max, Max));
        yield return new("generic-choice", """
            #T Choose<T>(bool first,T a,T b){return if(first){a}else{b};}
            public int main(int n){return Choose(n==0,17,21/n);}
            """, Value(17, 0), Value(-7, -3), Value(0, Min));

        yield return new("optional-value", "public int main(int n){return #Optional(n!=0,27/n).value;}",
            Value(0, 0), Value(9, 3), Value(-9, -3));
        yield return new("optional-tag", "public int main(int n){return #Optional(n!=0,n+1).hasValue;}",
            Value(0, 0), Value(1, 2), Value(1, Max));
        yield return new("optional-payload", "public int main(int n){return #Optional(n>0,15/(n-1)).value;}",
            Value(0, -2), Value(0, 0), Division(1), Value(5, 4));
        yield return new("optional-predicate", "public int main(int n){return #Optional(1/n>0,7).value;}",
            Division(0), Value(0, -1), Value(7, 1), Value(0, 2));
        yield return new("optional-helper", """
            int #Extract(IntOption amount){return if(amount.hasValue!=0){amount.value}else{-9};}
            public int main(int n){return Extract(Optional(n!=0,32/n));}
            """, Value(-9, 0), Value(8, 4), Value(-16, -2));
        yield return new("optional-recover", """
            public int main(int n){return Recover(#Optional(n>=0,30/n).value,14);}
            """, Value(0, -1), Value(14, 0), Value(6, 5));
    }

    internal static IEnumerable<Rejection> ParityDiagnostics()
    {
        // Exercise the same invalid token unchanged and after two independent
        // UTF-16 shifts. CRLF and lone CR both become LF inside a textarea.
        Rejection[] edits =
        [
            new("tail-away", "MS5110",
                "int Step(int n){if(n<=0){return 1;}return #Step(n+2);}public int main(){return Step(1);}"),
            new("tail-moving-bound", "MS5110",
                "int F(int i,int b){if(i>=b){return i;}return #F(i+1,b+1);}public int main(){return F(0,2);}"),
            new("tail-not-last", "MS5110",
                "int F(int n){if(n<=0){return 1;}return #F(n-1)+1;}public int main(){return F(7);}"),
            new("nested-absent", "MS5100",
                "record A{int x;}record B{^A a;}public int main(){return B(A(1)).a. /*🚲*/ #absent;}"),
            new("nested-nominal", "MS5108",
                "record A{int x;}record C{int x;}record B{^A a;}public int main(){return B(#C(4)).a.x;}"),
            new("generic-conflict", "GV2084",
                "^T First<T>(T a,T b){return a;}public int main(){return #First(1,false);}"),
            new("optional-missing", "MS5100",
                "public int main(){return ^Optional(true,1).#missing;}"),
            new("utf16-escape", "GV2020",
                "public int main(){return Length(^\"🚲e\u0301#\\q\");}"),
            new("utf16-low-surrogate", "GV2020",
                "public int main(){return Length(^\"a🚲#\\uDE00\");}"),
            new("utf16-operand", "MS2004",
                "public int main(){return 3+/*🚲e\u0301*/#;}"),
            new("utf16-eof", "MS2001",
                "public int main(){return 3; // 🚲\r\n#")
        ];
        foreach (var edit in edits)
        {
            yield return edit;
            yield return edit with { Name = edit.Name + "-unicode", Marked = "/*🚲e\u0301*/" + edit.Marked };
            yield return edit with { Name = edit.Name + "-mixed", Marked = "/*🚲*/\r\n\t/*日*/\r" + edit.Marked };
        }
    }
}
