// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// A valid example with no marker must emit a program. A single '#' names
// the only allowed subset refusal. Once the compiler accepts that source,
// every call goes through the same independent execution checks as the core.
internal sealed record Example(string Name, string Marked, params Call[] Calls)
{
    public Sample Source => new(Name, Marked.Replace("#", ""), Calls);

    public int? SubsetOffset
    {
        get
        {
            int mark = Marked.IndexOf('#');
            if (mark != Marked.LastIndexOf('#')) throw new InvalidDataException($"More than one marker in {Name}");
            return mark < 0 ? null : Corpus.Header.Length + mark;
        }
    }
}

internal sealed record LanguageSuite(string Name, Example[] Valid, Rejection[] Invalid);

internal static partial class Corpus
{
    internal static readonly LanguageSuite[] Language = [Recursion(), Records(), Generics(), Collections(), Integers(), Outcomes()];

    // The control uses a loop with an early return. The tail calls require
    // decreasing or increasing progress and simultaneous argument updates.
    private static LanguageSuite Recursion() => new("recursion",
        [
            new("recursion-loop-control", """
                public int main(int n,int d) {
                    var total=4;
                    for(var i=0;i<n;i++){
                        if(i==2){return total;}
                        total+=18/d;
                    }
                    return total;
                }
                """,
                Value(4, 0, 0), Division(1, 0), Value(16, 3, 3), Value(-14, 6, -2)),
            new("tail-demand", """
                int Accrue(int left,int value,int delta){
                    if(left<=0){return value;}
                    return Accrue(left-1,value+delta,delta);
                }
                public int main(int n,int seed,int d){return Accrue(n,seed,18/d);}
                """,
                Value(8, 0, 8, 0), Value(-5, -1, -5, 0), Division(1, 0, 0),
                Value(32, 3, 5, 2), Value(-17, 2, -5, -3), Overflow(1, Max-1, 9), Value(257, 257, 0, 18)),
            new("tail-simultaneous", """
                int Exchange(int a,int n,int b){
                    if(n<=0){return a;}
                    return Exchange(b,n-1,a);
                }
                public int main(int n,int a,int b){return Exchange(a,n,b);}
                """,
                Value(8, -1, 8, 4), Value(7, 0, 7, 3), Value(3, 1, 7, 3),
                Value(Min, 2, Min, Max), Value(Max, 513, Min, Max)),
            new("tail-forward", """
                int Visits(int start,int limit,int count){
                    if(start>=limit){return count;}
                    return Visits(start+2,limit,count+1);
                }
                public int main(int start,int limit){return Visits(start,limit,0);}
                """,
                Value(0, 2, 2), Value(0, 4, 3), Value(3, 0, 5), Value(2, -2, 2), Overflow(Max-1, Max)),
            new("tail-guard", """
                int Capped(int left,int total){
                    if(left<=0 || total>=9){return total;}
                    return Capped(left-1,total+3);
                }
                public int main(int n,int start){return Capped(n,start);}
                """,
                Value(7, 0, 7), Value(10, 5, 7), Value(9, 8, 0), Value(Max, 5, Max)),
            new("tail-conditional", """
                int Collect(int n,int total,int d){
                    return if(n>0 && total<7){Collect(n-1,total+8/d,d)}else{total};
                }
                public int main(int n,int total,int d){return Collect(n,total,d);}
                """,
                Value(5, 0, 5, 0), Value(7, 8, 7, 0), Division(1, 6, 0), Value(8, 5, 0, 2), Value(-4, 3, 2, -4), Overflow(1, Min, -1)),
            new("tail-selected", """
                int Rotate(int n,int a,int b){
                    if(n<=0){return a;}
                    return Rotate(n-1,b,a);
                }
                public int main(int n,int i,int d){return Rotate(n,CodePointAt("A🚀",i),8/d);}
                """,
                Value(65, 0, 0, 0), Value(0x1F680, 2, 1, 0), Value(4, 1, 3, 2),
                Bounds(2, 2, 0), Division(3, -1, 0), Value(1, 4097, -1, 8)),
            new("tail-no-demand", """
                int Steps(int n,int a){if(n<=0){return 17;}return Steps(n-1,a+1);}
                public int main(int n,int a){return Steps(n,a);}
                """,
                Value(17, 0, Max), Value(17, 17, Max), Value(17, 8, Min))
        ],
        [
            new("non-tail", "MS5110", """
                int Climb(int n){if(n<=0){return 0;}return 1+#Climb(n-1);}
                public int main(int n){return Climb(n);}
                """),
            new("non-progress", "MS5110", """
                int Stay(int n){return #Stay(n);}
                public int main(int n){return Stay(n);}
                """),
            new("moving-bound", "MS5110", """
                int Approach(int i,int limit){if(i>=limit){return i;}return #Approach(i+1,limit+1);}
                public int main(int n){return Approach(0,n);}
                """),
            new("nondecreasing", "MS5110", """
                int Later(int n){if(n<=0){return 0;}return #Later(n+1);}
                public int main(int n){return Later(n);}
                """),
            new("unsafe-guard", "MS5110", """
                int Again(int n,int a){if(n>0 || a<4){return #Again(n-1,a+1);}return a;}
                public int main(int n){return Again(n,0);}
                """),
            new("mutual-cycle", "MS5110", """
                int Red(int n){return Blue(n);}
                int Blue(int n){return #Red(n);}
                public int main(int n){return Red(n);}
                """),
            new("variable-step", "MS5110", """
                int Hop(int n,int step){if(n<=0){return 1;}return #Hop(n-step,step);}
                public int main(int n){return Hop(n,2);}
                """)
        ]);

    // Preserve nominal ownership, lazy fields and the previous value across
    // an update. Use both a direct projection and an unrelated helper.
    private static LanguageSuite Records() => new("records",
        [
            new("record-flat-control", """
                record Line { int value; int skipped; }
                Line MakeLine(int n){return Line(n,7/n);}
                int ReadLine(Line line){return line.value;}
                public int main(int n){return ReadLine(MakeLine(n));}
                """,
                Value(0, 0), Value(-9, -9), Value(Max, Max)),
            new("nested-record", """
                record Row { int amount; }
                record Invoice { Row row; }
                public int main(int n){return Invoice(Row(n)).row.amount;}
                """,
                Value(-11, -11), Value(0, 0), Value(Min, Min), Value(Max, Max)),
            new("nested-helper", """
                record Line {int value;}
                record Order {Line item;}
                Order MakeOrder(int n){return Order(Line(n));}
                int Charge(Order order){return order.item.value+1;}
                public int main(int n){return Charge((MakeOrder(n)));}
                """,
                Value(0, -1), Value(Min+1, Min), Overflow(Max)),
            new("nested-snapshot", """
                record Line {int value;}
                record Order {Line item;}
                public int main(int n){
                    var order=Order(Line(n));
                    var saved=order;
                    order=Order(Line(5));
                    return saved.item.value-order.item.value;
                }
                """,
                Value(0, 5), Value(-5, 0), Overflow(Min)),
            new("nested-demand", """
                record Part {int live; int lazy;}
                record Quote {Part item; int fee;}
                int ReadQuote(Quote q,int flag){
                    return if(flag==0){q.item.live}else{q.item.lazy+q.fee};
                }
                public int main(int n,int flag){return ReadQuote(Quote(Part(n,9/n),n+1),flag);}
                """,
                Value(0, 0, 0), Value(Max, Max, 0), Division(0, 1), Overflow(Max, 1), Value(7, 3, 1)),
            new("nested-layout", """
                record Sheet {int header; Pair values; int footer;}
                record Pair {int x; int y;}
                Sheet Build(int n){return Sheet(3,Pair(n,9),4);}
                int ReadSheet(int m,Sheet s,int z){return m+s.values.x+s.values.y-s.footer-s.header+z;}
                public int main(int n){return ReadSheet(5,Build(n),2);}
                """,
                Value(9, 0), Value(-2, -11), Value(Min+9, Min), Overflow(Max-9), Overflow(Max)),
            new("nested-choose", """
                record Cell {int price;}
                record Line {Cell entry; int count;}
                Line Pick(int n,int d){return if(n>0){Line(Cell(n),4)}else{Line(Cell(6/d),9)};}
                public int main(int n,int d){var line=Pick(n,d);return line.entry.price-line.count;}
                """,
                Value(1, 5, 0), Division(0, 0), Value(-6, -1, 2), Value(Max-4, Max, 0)),
            new("nested-siblings", """
                record Part {int value;}
                record RangePair {Part left; Part right;}
                public int main(int x,int y,int flag){
                    var pair=RangePair(Part(20/x),Part(3+y));
                    return if(flag==0){pair.left.value}else{pair.right.value};
                }
                """,
                Value(10, 2, Max, 0), Value(8, 0, 5, 1), Division(0, Max, 0), Overflow(0, Max, 1))
        ],
        [
            new("nested-unknown", "MS5100", """
                record Item {int amount;}
                record Cart {Item row;}
                public int main(int n){return Cart(Item(n)).row.#missing;}
                """),
            new("nested-foreign", "MS5108", """
                record Item {int amount;} record Other {int amount;}
                record Cart {Item row;}
                public int main(int n){return Cart(#Other(n)).row.amount;}
                """),
            new("record-cycle", "GV2004", """
                record #Branch { Leaf leaf; }
                record Leaf { Branch branch; }
                public int main(int n){return n;}
                """),
            new("nested-returns-record", "MS5109", """
                record Rate {int value;} record Bill {Rate rate;}
                public int main(int n){return /*🌒*/ #Bill(Rate(n)).rate;}
                """),
            new("nested-wrong-second", "MS3058", """
                record Cell {int x;} record Paper {Cell a;} record Screen {Cell a;}
                int ReadPaper(int fee,Paper sheet){return fee+sheet.a.x;}
                public int main(int n){return ReadPaper(n,/*🧭*/ #Screen(Cell(n)));}
                """),
            new("nested-bad-field", "MS5100", """
                record Inner {int n;} record Outer {Inner inner;}
                public int main(int n){return (Outer(Inner(n))).inner. /*🌒*/ #absent;}
                """)
        ]);

    // Compare explicit and inferred substitutions with the concrete caller.
    // Check an invalid open helper even when the entry never instantiates it.
    private static LanguageSuite Generics() => new("generics",
        [
            new("generic-concrete-control", """
                int FirstPrice(int x,int unused){return x;}
                public int main(int n){return FirstPrice(n,12/n);}
                """,
                Value(0, 0), Value(-2, -2), Value(Max, Max)),
            new("generic-explicit", """
                private T FirstPrice<T>(T x,T unused){return x;}
                public int main(int n){return FirstPrice<int>(n,12/n);}
                """,
                Value(0, 0), Value(-2, -2), Value(Max, Max)),
            new("generic-inferred", """
                private T FirstPrice<T>(T x,T unused){return x;}
                public int main(int n){return FirstPrice(n,12/n);}
                """,
                Value(0, 0), Value(-2, -2), Value(Max, Max)),
            new("generic-open-record", """
                private record Parcel<T> {T content;}
                private T #Unpack<T>(Parcel<T> p){return p.content;}
                public int main(int n){return Unpack<int>(Parcel<int>(n))+1;}
                """,
                Value(4, 3), Value(Min+1, Min), Overflow(Max)),
            new("generic-nominal", """
                record Weight {int grams;}
                private T Mirror<T>(T item){return item;}
                public int main(int n){return Mirror<Weight>(Weight(n)).grams;}
                """,
                Value(0, 0), Value(-11, -11), Value(Max, Max)),
            new("generic-closed-port", """
                private record Parcel<T> {T content;}
                int ReadParcel(Parcel<int> p){return p.content;}
                public int main(int n){return ReadParcel(Parcel<int>(n))+1;}
                """,
                Value(4, 3), Value(Min+1, Min), Overflow(Max)),
            new("generic-branch", """
                private T SelectFee<T>(bool left,T a,T b){return if(left){a}else{b};}
                public int main(int flag,int d,int i){
                    return SelectFee(flag==0,24/d,CodePointAt("A🚀",i));
                }
                """,
                Value(6, 0, 4, -1), Division(0, 0, -1), Value(0x1F680, 1, 0, 1), Bounds(1, 0, -1)),
            new("generic-nested-closed", """
                private record Packet<T> {T item;}
                private T Forward<T>(T x){return x;}
                public int main(int n){
                    var pair=Packet<Packet<int>>(Packet<int>(n));
                    return Forward<Packet<Packet<int>>>(pair).item.item-2;
                }
                """,
                Value(5, 7), Value(-2, 0), Value(Max-2, Max), Overflow(Min)),
            new("generic-pair", """
                record Fee {int cost;}
                private record Duo<A,B>{A first;B second;}
                public int main(int n,int flag){
                    var duo=Duo<int,Fee>(6/n,Fee(n+1));
                    return if(flag==0){duo.first}else{duo.second.cost};
                }
                """,
                Value(3, 2, 0), Value(1, 0, 1), Value(0, Max, 0), Division(0, 0), Overflow(Max, 1)),
            new("generic-reuse", """
                private T RepeatValue<T>(T x){return x;}
                public int main(int n){
                    return if(RepeatValue<bool>(n>0)){RepeatValue<int>(n+1)}else{RepeatValue(n)};
                }
                """,
                Value(8, 7), Value(0, 0), Value(Min, Min), Overflow(Max))
        ],
        [
            new("generic-open", "GV2082", """
                private T Bad<T>(T value){return #value+1;}
                public int main(){return 3;}
                """),
            new("generic-wrong-type", "MS5108", """
                private T Mirror<T>(T x){return x;}
                public int main(int n){return Mirror<int>(#true);}
                """),
            new("generic-conflict", "GV2084", """
                private T UseFirst<T>(T a,T b){return a;}
                public int main(int n){return #UseFirst(n,true);}
                """),
            new("generic-arity", "GV2084", """
                private T Mirror<T>(T x){return x;}
                public int main(int n){return Mirror<#int,int>(n);}
                """),
            new("generic-closed-wrong", "MS3058", """
                private record Parcel<T> {T content;}
                int ReadParcel(Parcel<int> p){return p.content;}
                public int main(int n){return ReadParcel(/*🔭*/ #Parcel<bool>(n!=0));}
                """),
            new("generic-nominal-wrong", "MS3058", """
                record Book {int value;} record Pen {int value;}
                private record CaseOf<T>{T item;}
                int ReadBook(CaseOf<Book> c){return c.item.value;}
                public int main(int n){return ReadBook(#CaseOf<Pen>(Pen(n)));}
                """),
            new("generic-unknown-member", "MS5100", """
                private record Envelope<T> {T value;}
                public int main(int n){return Envelope<int>(n). /*📬*/ #other;}
                """),
            new("generic-bad-instance", "MS5108", """
                private record Envelope<T> {T value;}
                public int main(int n){return Envelope<int>(#true).value;}
                """)
        ]);

    // Separate empty and skipped reads, immutable replacement, from-end
    // indexing and checked traversal. The control exercises scoped transfers.
    private static LanguageSuite Collections() => new("collections",
        [
            new("collection-loop-control", """
                public int main(int stop){
                    var total=0;
                    for(var i=0;i<5;i++){
                        if(i==1){continue;}
                        if(i==stop){break;}
                        total+=i;
                    }
                    return total;
                }
                """,
                Value(0, 0), Value(9, 1), Value(0, 2), Value(2, 3), Value(5, 4), Value(9, 99)),
            new("collection-index", """
                public int main(int n,int i){
                    var rows=#int[]();
                    rows=Append(rows,n);
                    rows=Append(rows,3);
                    return rows[i];
                }
                """,
                Value(0, 0, 0), Value(3, -1, 1), Bounds(9, -1), Bounds(9, 2), Bounds(9, Max)),
            new("collection-snapshot", """
                public int main(int n,int i){
                    var rows=Append(#int[](),n);
                    var changed=ReplaceAt(rows,i,4);
                    return rows[0]-changed[0];
                }
                """,
                Value(3, 7, 0), Value(-4, 0, 0), Overflow(Min, 0), Bounds(5, -1), Bounds(5, 1)),
            new("collection-unselected", """
                public int main(int n){
                    var rows=#int[]();
                    return if(n==0){Count(rows)}else{rows[0]};
                }
                """,
                Value(0, 0), Bounds(1), Bounds(-1)),
            new("collection-record", """
                record Product {int price;}
                public int main(int n){
                    var rows=Append(#Product[](),Product(n));
                    return rows[^1].price;
                }
                """,
                Value(11, 11), Value(0, 0), Value(Min, Min)),
            new("collection-foreach", """
                public int main(int n){
                    var xs=Append(Append(#int[](),n),2);
                    var total=0;
                    foreach(var x in xs){total+=x;}
                    return total;
                }
                """,
                Value(1, -1), Value(Min+2, Min), Overflow(Max))
        ],
        [
            new("collection-bool-index", "GV2032", """
                public int main(int n){var rows=Append(^int[](),n);return rows[#true];}
                """),
            new("collection-bad-value", "MS5108", """
                public int main(){var rows=Append(^int[](),#false);return Count(rows);}
                """),
            new("collection-index-type", "GV2032", """
                record Key {int value;}
                public int main(int n){var data=Append(^int[](),n);return data[#Key(1)];}
                """),
            new("collection-wrong-record", "MS5108", """
                record Label {int n;} record Price {int n;}
                public int main(int n){var data=Append(^Price[](),#Label(n));return Count(data);}
                """)
        ]);

    // A wide literal may participate in a legal checked conversion. The
    // same expression needs a diagnostic when used as an int implicitly.
    private static LanguageSuite Integers() => new("integers",
        [
            new("signed-endpoints", "public int main(int n){return if(n<0){-2147483648}else{2147483647};}",
                Value(Min, -1), Value(Max, 0), Value(Min, Min), Value(Max, Max)),
            new("widen-upper", "public int main(int n){return (int)(n+#2147483648);}",
                Value(0, Min), Value(Max, -1), Overflow(0), Overflow(Max)),
            new("widen-lower", "public int main(int n){return (int)(n+#-2147483649);}",
                Value(-2, Max), Value(Min, 1), Overflow(0), Overflow(Min)),
            new("widen-choice", "public int main(int n){return (int)(if(n!=0){n}else{#2147483648});}",
                Value(Min, Min), Value(Max, Max), Overflow(0))
        ],
        [
            new("range-left", "MS5109",
                "public int main(int n){return #2147483648+n;}"),
            new("range-zero", "MS5109",
                "public int main(int n){return #0 + ^2147483648;}"),
            new("range-return", "MS5109",
                "public int main(){return #2147483648;}"),
            new("range-local", "MS5109",
                "public int main(int n){int x=#n+^2147483648;return x;}"),
            new("range-condition", "MS5109",
                "public int main(int n){return #if(n==0){n}else{^2147483648};}"),
            new("range-binary", "MS5109",
                "public int main(int n){return #n-^2147483648;}"),
            new("range-negative-left", "MS5109",
                "public int main(int n){return #-2147483649-n;}"),
            new("wrong-result-group", "MS5109",
                "public int main(int n){return #((n<=2));}")
        ]);
}
