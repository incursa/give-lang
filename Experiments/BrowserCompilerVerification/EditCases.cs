// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Change one span of a reference-valid program. Keep both spellings in the
// browser run, even if the compiler cannot yet compile the repair.
internal sealed record Edit(Sample Repair, Rejection[] Invalid);

internal static partial class Corpus
{
    private const string Box = "record B<T>{T x;}";
    private const string Pair = "record R<A,C>{A a;C b;}";
    private const string Keep = "T K<T>(T x){return x;}";
    private const string Pick = "T P<T>(bool b,T x,T y){return if(b){x}else{y};}";
    private const string Gap = "/*🚲e\u0301*/\r\n\t/*日*/\r";

    private static Edit Change(string name, string body, Call[] calls,
        params (string Label, string Code, string From, string Marked)[] changes)
    {
        // A known refusal in the valid source may hide the edited error.
        string original = body.Replace('#', '^');
        Rejection Apply((string Label, string Code, string From, string Marked) change)
        {
            var (label, code, from, marked) = change;
            int start = original.IndexOf(from, StringComparison.Ordinal);
            if (start < 0 || start != original.LastIndexOf(from, StringComparison.Ordinal))
                throw new InvalidDataException($"Expected one patch site for {name}-{label}");
            return new(name + "-" + label, code, original.Replace(from, marked, StringComparison.Ordinal));
        }
        return new(new(name, body, calls), [.. changes.Select(Apply)]);
    }

    // This regression is isolated because the compiler at 4eddef7 emits an
    // image for the invalid edit. Never count an emitted image as a refusal.
    internal static IEnumerable<Edit> Forwarding()
    {
        const string forward = "T F<T>(T x){return K<T>(x);}";
        yield return Change("forward-called", Keep + forward + "public int main(){return F(1);}",
            [Value(1)], ("implicit", "GV2082", "K<T>(x)", "#K(x)"));
        yield return Change("forward-unused", forward + Keep + "public int main(){return 1;}",
            [Value(1)], ("implicit", "GV2082", "K<T>(x)", "#K(x)"));
    }

    internal static IEnumerable<Edit> Edits()
    {
        const string main = "public int main(int n){return ";
        const string one = "public int main(){return 1;}";
        yield return Change("closed-projection", Box + Keep + main +
            "K<B<B<int>>>(B<B<int>>(B<int>(n+1))).x. /*🚲*/ x;}",
            [Value(1, 0), Value(Min+1, Min), Value(Max, Max-1), Overflow(Max)],
            ("field", "MS5100", "/*🚲*/ x", "/*🚲*/ #z"));

        yield return Change("closed-argument", Box + Pick + main +
            "P<B<int>>(n==0,B<int>(5),B<int>(42/(n-1))).x;}",
            [Value(5, 0), Division(1), Value(-14, -2), Value(1, 43)],
            ("type", "MS3058", "B<int>(42/(n-1))", "#B<bool>(false)"),
            ("arity", "MS5107", "B<int>(42/(n-1))", "#B<int>(n,n)"));

        yield return Change("inferred-choice", Box + "record C<T>{T x;}" + Pick + main +
            "P(n==0,B<int>(1),B<int>(n)).x;}",
            [Value(1, 0), Value(-1, -1), Value(Max, Max)],
            ("origin", "GV2084", "P(n==0,B<int>(1),B<int>(n))", "#P(n==0,B<int>(1),C<int>(n))"),
            ("instance", "GV2084", "P(n==0,B<int>(1),B<int>(n))", "#P(n==0,B<int>(1),B<bool>(false))"));

        // The sibling shift and division must remain dormant. Only the
        // selected field can overflow, for opposite input extremes.
        yield return Change("selected-leaf", "record L{int x;int y;}" + Pair + Pick + main +
            "P(n>0,R<int,L>(3<<n,L(n+1,14/n)),R<int,L>(n+1,L(-n,1/n))).b.x;}",
            [Value(0, 0), Value(1, -1), Value(2, 1), Value(33, 32), Overflow(Min), Overflow(Max)],
            ("field", "MS5100", ".b.x", ".b.#z"),
            ("argument", "MS5108", "L(-n,1/n)", "L(#false,1/n)"));

        yield return Change("selected-text", Pair + Pick + main +
            "CodePointAt(P(n<2,R<int,string>(1/n,\"A🚲\"),R<int,string>(1/n,\"XXe\u0301\")).b,n);}",
            [Value(65, 0), Value(0x1F6B2, 1), Value(101, 2), Value(0x301, 3), Bounds(-1), Bounds(4)],
            ("field", "MS5100", ".b,n", ".#z,n"),
            ("escape", "GV2020", "XXe\u0301", "XXe\u0301#\\q"));

        yield return Change("rotate-boxes", Box + Pair + Keep +
            "public int main(int n){var p=R<B<int>,B<int>>(B<int>(15),B<int>(3));" +
            "for(var i=0;i<n;i++){p=K(R<B<int>,B<int>>(p.b,p.a));}return p.a.x*10+p.b.x;}",
            [Value(153, 0), Value(153, -1), Value(45, 1), Value(153, 2), Value(45, 9)],
            ("field", "MS5100", "p.b,p.a", "p.b,p.#c"),
            ("argument", "MS5108", "p.b,p.a", "p.b,#p.a.x"));

        yield return Change("recursive-choice", Pick +
            "int F(int n,int s){if(n<=0){return s;}return F(n-1,P(n==1,s,s+24/(n-1)));}" + main + "F(n,2);}",
            [Value(2, -1), Value(2, 0), Value(2, 1), Value(26, 2), Value(38, 3), Value(60, 7)],
            ("direction", "MS5110", "F(n-1", "#F(n+1"),
            ("conflict", "MS5110", "F(n-1,P(n==1,s,", "#F(n-1,^P(n==1,false,"));

        yield return Change("cycle-close", "int F(int n){return G(n);}int G(int n){return " + Gap + "n;}" + main + "F(n);}",
            [Value(1, 1), Value(Min, Min), Value(Max, Max)],
            ("mutual", "MS5110", Gap + "n;", Gap + "#F(n);"));

        // Move only the inner position. A common prefix shifts both anchors
        // and cannot catch a compiler attributing an error to a child node.
        foreach (string gap in new[] { "", Gap })
        {
            string suffix = gap.Length == 0 ? "" : "-mixed";
            yield return Change("type-application" + suffix, Box + Keep + main +
                "K<B<" + gap + "int>>(B<int>(n)).x;}",
                [Value(1, 1), Value(Min, Min), Value(Max, Max)],
                ("unknown", "GV2084", "K<B<" + gap + "int>>", "K<#B<" + gap + "^Q>>"),
                ("arity", "GV2084", "K<B<" + gap + "int>>", "K<#B<" + gap + "^int,int>>"));
        }

        yield return Change("unused-body", "T F<T>(T x){return x;}" + one, [Value(1)],
            ("length", "GV2082", "return x;", "return #Length(^x);"),
            ("length-mixed", "GV2082", "return x;", "return #Length(" + Gap + "^x);"),
            ("member", "GV2082", "return x;", "return x.#y;"));

        yield return Change("range-mixed", main + "n+" + Gap + "2147483647;}",
            [Value(Max, 0), Value(Max-1, -1), Overflow(1)],
            ("high", "MS5109", "n+" + Gap + "2147483647", "#n+" + Gap + "^2147483648"),
            ("low", "MS5109", "n+" + Gap + "2147483647", "#n+" + Gap + "^-2147483649"));

        yield return Change("open-helper", Box + "T #F<T>(B<T> b){return b.x;}" + main + "F(B<int>(n));}",
            [Value(7, 7), Value(Min, Min), Value(Max, Max)],
            ("field", "GV2082", "b.x", "b.#y"));
        yield return Change("typed-local", Box + "public int main(int n){#B<int> b=B<int>(n);return b.x;}",
            [Value(7, 7), Value(Min, Min), Value(Max, Max)],
            ("field", "MS5100", "b.x", "b.#z"),
            ("argument", "MS5108", "(n);", "(#true);"));

        yield return Change("option-access", main + "#Optional(n!=0,27/n).value;}",
            [Value(0, 0), Value(27, 1), Value(-27, -1), Value(13, 2)],
            ("member", "MS5100", ".value", ".#v"),
            ("payload", "MS5109", "^Optional(n!=0,27/n)", "#Optional(n!=0,\"x\")"),
            ("predicate", "MS5108", "n!=0", "#\"bad\""));
        yield return Change("option-function", "int #F(IntOption n){return n.value;}" + main + "F(Optional(n!=0,8/n));}",
            [Value(0, 0), Value(8, 1), Value(-8, -1), Value(4, 2)],
            ("member", "MS5100", ".value", ".#bad"),
            ("payload", "MS3058", "Optional(n!=0,8/n)", "#Optional(n!=0,\"x\")"));
    }
}
