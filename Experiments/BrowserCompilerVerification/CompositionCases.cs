// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Use the same helper from unrelated callers. An edit inside a generic
// argument must not turn a dormant fault into an eager one.
internal static partial class Corpus
{
    internal static IEnumerable<Edit> Composition()
    {
        const string main = "public int main(int n){return ";
        const string nested = "record L{int x;int y;}record S{L l;int z;}";
        const string last = "B Last<A,B>(A x,B y){return y;}";
        const string equal = "bool Eq<T>(T a,T b){return a==b;}";
        const string word = "record Word{string label;equality(label);}";
        const string key = "record Key{int id;equality(id);ordinal(id);}";
        const string axis = "record Axis{char c;equality(c);ordinal(c);}";

        yield return Change("text-key", equal + word + main +
            "if(Eq(Word(if(n>0){\"🚲e\u0301\"}else{\"🚲é\"}),Word(\"🚲e\u0301\"))){1}else{0};}",
            [Value(0, 0), Value(0, -1), Value(1, 1), Value(1, Max)],
            ("member", "MS5100", "Word(\"🚲e\u0301\")", "Word(\"🚲e\u0301\")." + Gap + "#bad"),
            ("escape", "GV2020", "🚲é", "🚲é#\\q"));

        // The character is a single scalar. Reject a bad ordinal field at
        // its spelling even after a supplementary character and mixed EOLs.
        yield return Change("ordinal-difference", key + axis +
            "int Diff<A,B>(A a,B b){return (int)a-(int)b;}" + main + "Diff(Key(n),Axis('🚲'));}",
            [Value(0, 0x1F6B2), Value(-0x1F6B2, 0), Value(Max-0x1F6B2, Max),
                Value(Min, Min+0x1F6B2), Overflow(Min+0x1F6B2-1), Overflow(Min)],
            ("member", "GV2132", "ordinal(id)", "ordinal(" + Gap + "#bad)"),
            ("argument", "MS3058", "Diff(Key(n),", "Diff<Axis,Key>(#Key(n),"));

        Call[] project = [Value(1, 0), Value(Min+1, Min), Value(33, 32), Value(Max, Max-1), Overflow(Max)];
        yield return Change("forward-pair", nested + last + "B At<A,B>(A x,B v){return Last<A,B>(x,v);}" +
            main + "At(7/n,S(L(n+1,8/n),1<<n)).l.x;}", project,
            ("swapped", "GV2082", "Last<A,B>(x,v)", "#Last<B,A>(v,x)"),
            ("implicit", "GV2082", "Last<A,B>(x,v)", "#Last(x,v)"),
            ("member", "MS5100", ".l.x", ".l." + Gap + "#bad"));
        yield return Change("fixed-pair", nested + last + "T F<T>(T v){return Last<int,T>(3,v);}" +
            main + "F(S(L(n+1,8/n),3<<n)).l.x;}", project,
            ("fixed", "GV2082", "Last<int,T>(3,v)", "Last<bool,T>(#3,v)"),
            ("implicit", "GV2082", "Last<int,T>(3,v)", "#Last(3,v)"));

        const string start = "int F(int n,int s){if(n<=0){return s;}return ";
        const string end = ";}" + main + "F(n,0);}";
        yield return Change("tail-option", last + start + "F(n-1,Last(n,s+Optional(n>1,7/(n-1)).value))" + end,
            [Value(0, 0), Value(0, 1), Value(7, 2), Value(10, 3), Value(15, 7), Value(16, 31)],
            ("direction", "MS5110", "F(n-1,Last", "#F(n+1,Last"),
            ("wrapper", "MS5110", "F(n-1,Last(n,s+Optional(n>1,7/(n-1)).value", "#F(n-1,Last(n,s+^Optional(n>1,7/(n-1))"));
        yield return Change("tail-pair", last + Pair + start + "F(n-1,Last(n,R<int,int>(s+n,8/(n-1))).a)" + end,
            [Value(0, 0), Value(1, 1), Value(3, 2), Value(28, 7), Value(8128, 127), Value(500500, 1000)],
            ("position", "MS5110", "F(n-1,Last(n,R<int,int>(s+n,8/(n-1))).a)",
                "#F(n-1,Last(n,R<int,int>(s+n,8/(n-1))).a)+1"));
        yield return Change("tail-reduced", start + "F(n-1,s+1);}public int main(){return F(1,0);}",
            [Value(1)],
            ("option", "MS5110", "F(n-1,s+1)", "#F(n-1,s+^Optional(true,n))"),
            ("bool", "MS5110", "F(n-1,s+1)", "#F(n-1,s+^false)"));

        // The unused shift can be out of bounds. At zero the failed test
        // takes precedence over division by zero in the requested payload.
        yield return Change("guard-pair", "B Checked<A,B>(bool ok,A x,B v){return Require(ok,v);}" +
            main + "Checked(n!=0,1<<n,24/n);}",
            [Value(12, 2), Value(-8, -3), Contract(0), Value(0, 32), Value(0, Min)],
            ("test", "GV2082", "Require(ok,v)", "Require(#v,v)"),
            ("payload", "GV2084", "Checked(n!=0,1<<n,24/n)", "#Checked(n!=0,1<<n,Optional(true,n))"));

        yield return Change("guard-key", "B Checked<A,B>(A x,A z,B v){return Require(x==z,v);}" +
            key + main + "Checked(Key(n),Key(0),24/(n-1));}",
            [Value(-24, 0), Contract(-1), Contract(1), Contract(Max)],
            ("equality", "GV2089", key + main + "Checked", "record Key{int id;}" + main + "#Checked"),
            ("payload", "GV2084", "Checked(Key(n),Key(0),24/(n-1))", "#Checked(Key(n),Key(0),Key(n))"));

        yield return Change("capture-selected", Pick + nested + main +
            "Attempt(P(n==0,S(L(5,8/n),3),S(L(6,n+1),1<<n))).error;}",
            [Value(0, 1), Value(2, 0), Value(3, -1), Value(3, 32), Value(1, Max)],
            ("type", "GV2084", "P(n==0,S(L(5,8/n),3),S(L(6,n+1),1<<n))", "#P(n==0,S(L(5,8/n),3),L(6,n+1))"),
            ("member", "MS5100", ".error", ".value.l." + Gap + "#bad"));

        // At zero a failed record has no payload. Projecting before Attempt
        // captures a scalar instead and supplies its default value.
        const string source = "K(B<int>(7/n))";
        yield return Change("capture-before-field", Box + Keep + main + "Attempt(" + source + ").value.x;}",
            [Value(7, 1), Value(-2, -3), Contract(0), Value(0, Max)],
            ("member", "MS5100", ".value.x", ".value." + Gap + "#bad"),
            ("wrapper", "GV2084", source, "#K(Attempt(7/n))"));
        yield return Change("capture-after-field", Box + Keep + main + "Attempt(" + source + ".x).value;}",
            [Value(7, 1), Value(-2, -3), Value(0, 0), Value(0, Max)],
            ("member", "MS5108", source + ".x", "#" + source + "." + Gap + "^bad"));
        yield return Change("capture-reduced", "record B{int x;}public int main(){return Attempt(B(1).x).value;}",
            [Value(1)],
            ("member", "MS5108", "B(1).x", "#B(1).^z"),
            ("mixed", "MS5108", "B(1).x", "#B(1)." + Gap + "^z"));

        yield return Change("optional-pair", last + main + "Last(7/n,Optional(n!=0,12/n).value);}",
            [Value(0, 0), Value(12, 1), Value(-4, -3), Value(0, Min)],
            ("whole", "GV2084", "Last(7/n,Optional(n!=0,12/n).value)", "#Last(7/n,Optional(n!=0,12/n)).value"),
            ("ignored", "GV2084", "Last(7/n", "#Last(Attempt(7/n)"));
        yield return Change("optional-shift", last + main + "Last(n+1,Optional(n!=0,12/(n-1)).value)+(3<<n);}",
            [Value(3, 0), Division(1), Value(24, 2), Value(30, 3), Value(Min, 31), Bounds(-1), Bounds(32), Bounds(Max)],
            ("payload", "GV2084", "Last(n+1,Optional(n!=0,12/(n-1)).value)", "#Last(n+1,Optional(n!=0,12/(n-1))).value"));

        yield return Change("loop-box", Box + Pick + "public int main(int n){var x=B<int>(1);" +
            "for(var i=0;i<n;i++){x=P(i==1,B<int>(7),B<int>(x.x+Optional(i>0,9/i).value));}return x.x;}",
            [Value(1, 0), Value(1, 1), Value(7, 2), Value(11, 3), Value(18, 7), Value(21, 31)],
            ("conflict", "GV2084", "P(i==1,B<int>(7)", "#P(i==1,B<bool>(true)"),
            ("member", "MS5100", "x.x+", "x." + Gap + "#bad+"));

        // Repeat these in separate, fresh workers. The parameterized case
        // exposed a stack error on the second compilation in hosted WebKit.
        yield return Change("repeat-constant", "public int main(){return Optional(true,1).value;}",
            [Value(1)], ("member", "MS5100", ".value", ".#bad"));
        yield return Change("repeat-parameter", main + "Optional(true,n).value;}",
            [Value(1, 1), Value(0, 0), Value(Min, Min), Value(Max, Max)],
            ("member", "MS5100", ".value", ".#bad"));
    }
}
