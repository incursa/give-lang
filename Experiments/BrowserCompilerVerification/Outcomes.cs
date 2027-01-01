// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

internal static partial class Corpus
{
    // Visiting a tag does not force an optional payload. An attempt settles
    // an entire record in declaration order. A failed attempt masks its value.
    private static LanguageSuite Outcomes() => new("outcomes",
        [
            new("require-precedence", """
                public int main(int d,int i){
                    return Require(12/d>0,CodePointAt("A🚀",i));
                }
                """,
                Value(65, 1, 0), Value(0x1F680, 3, 1), Division(0, -1), Contract(-1, -1), Bounds(2, 2)),
            new("option-tag", """
                public int main(int flag,int d,int project){
                    var charge=Optional(flag>0,21/d);
                    return if(project==0){charge.hasValue}else{charge.value};
                }
                """,
                Value(0, 0, 0, 0), Value(1, 1, 0, 0), Value(0, -1, 0, 1),
                Value(7, 1, 3, 1), Division(1, 0, 1)),
            new("option-condition", """
                public int main(int i,int d){
                    return Optional(CodePointAt("A",i)>0,12/d).hasValue;
                }
                """,
                Value(1, 0, 0), Bounds(-1, 0), Bounds(1, 1)),
            new("option-text", """
                public int main(int flag,int i){
                    var item=Optional(flag>0,"A🚀");
                    return CodePointAt(item.value,i);
                }
                """,
                Value(65, 1, 0), Value(0x1F680, 1, 1), Bounds(0, 0), Bounds(1, 2)),
            new("attempt-codes", """
                public int main(int flag,int n,int d,int i){
                    var answer=Attempt(Require(flag>0,n+1+12/d+CodePointAt("A",i)));
                    return answer.ok*10+answer.error;
                }
                """,
                Value(10, 1, -1, 3, 0), Value(1, 1, Max, 0, -1), Value(2, 1, 0, 0, -1),
                Value(3, 1, 0, 1, -1), Value(4, 0, Max, 0, -1)),
            new("attempt-value", """
                public int main(int n){return Attempt(n+1).value;}
                """,
                Value(0, Max), Value(1, 0), Value(Min+1, Min)),
            new("attempt-shared", """
                public int main(int n,int flag){
                    var raw=Require(n>0,21/n);
                    var checkedValue=Attempt(raw);
                    return if(flag==0){checkedValue.error}else{raw};
                }
                """,
                Value(4, 0, 0), Contract(0, 1), Value(0, 3, 0), Value(7, 3, 1)),
            new("recover-demand", """
                public int main(int n,int i){return Recover(30/n,CodePointAt("AZ",i));}
                """,
                Value(6, 5, -1), Value(-10, -3, 2), Value(90, 0, 1), Bounds(0, -1)),
            new("recover-guard", """
                public int main(int flag,int n,int d){
                    return Recover(Require(flag>0,n+1),6/d);
                }
                """,
                Value(8, 1, 7, 0), Value(3, 0, 7, 2), Value(-2, 1, Max, -3), Division(0, 0, 0)),
            new("attempt-fields", """
                record Ticket {int price;int fee;}
                private TicketResult Quote(int n,int d){return Attempt(Ticket(n+1,12/d));}
                public int main(int n,int d,int mode){
                    var ticket=Quote(n,d);
                    return if(mode==0){ticket.error}else{ticket.value.price};
                }
                """,
                Value(0, 2, 4, 0), Value(3, 2, 4, 1), Value(1, Max, 0, 0),
                Value(2, 0, 0, 0), Contract(0, 0, 1), Contract(Max, 1, 1)),
            new("attempt-order", """
                record Ticket {int fee;int price;}
                public int main(int n,int d){return Attempt(Ticket(12/d,n+1)).error;}
                """,
                Value(2, Max, 0), Value(1, Max, 1), Value(0, 0, 4)),
            new("recover-complete", """
                record Ticket {int price;int fee;}
                public int main(int price,int d){
                    var ticket=Recover(Ticket(price,12/d),Ticket(7,8));
                    return ticket.price;
                }
                """,
                Value(7, 25, 0), Value(25, 25, 2), Value(Min, Min, -1)),
            new("require-field", """
                record Ticket {int price;int fee;}
                public int main(int price,int d){
                    return Require(price>0,Ticket(price,12/d)).price;
                }
                """,
                Value(25, 25, 0), Value(Max, Max, 1), Contract(0, 0), Contract(-1, 2)),
            new("attempt-nested", """
                record Pair {int x;int y;}
                record Trip {Pair start;int end;}
                public int main(int n,int d,int i){
                    return Attempt(Trip(Pair(n+1,12/d),CodePointAt("Q",i))).error;
                }
                """,
                Value(1, Max, 0, -1), Value(2, 0, 0, -1), Value(3, 0, 4, -1), Value(0, 0, 1, 0))
        ],
        [
            new("bad-require-test", "MS5108", """
                public int main(int n){return Require(/*📌*/ #"bad",n);}
                """),
            new("bad-option-member", "MS5100", """
                public int main(int n){return Optional(n>0,n).#error;}
                """),
            new("bad-result-member", "MS5100", """
                public int main(int n){return Attempt(n+1).#hasValue;}
                """),
            new("bad-option-arity", "MS5107", """
                public int main(int n){return #Optional(n).value;}
                """),
            new("bad-recovery-type", "MS5108", """
                public int main(int n){return #Recover(n,false);}
                """),
            new("bad-recovery-record", "MS5108", """
                record Fee {int x;} record Fine {int x;}
                public int main(int n){return #Recover(Fee(n),Fine(0)).x;}
                """),
            MissingFallback("bad-recovery-name", ""),
            MissingFallback("bad-recovery-name-gap", "/*\U0001F4CD*/\r\n\t"),
            new("bad-attempt-option", "MS5108", """
                public int main(int n){return Attempt(#Optional(n>0,n)).ok;}
                """),
            new("bad-require-value", "MS5109", """
                public int main(int n){return #Require(true,n>0);}
                """)
        ]);

    // The caller always succeeds. Even a dormant fallback must bind.
    // Move the unknown name alone, then repair it with an expression
    // that would overflow for Max if the fallback were evaluated.
    private static Rejection MissingFallback(string name, string gap)
    {
        string marked = "public int main(int n){return #Recover(n," + gap + "^absent);}";
        string fixedBody = marked.Replace("#", "").Replace("^absent", "n+1");
        return new(name, "MS5108", marked,
            new(name + "-repair", fixedBody, Value(6, 6), Value(Max, Max), Value(Min, Min)));
    }
}
