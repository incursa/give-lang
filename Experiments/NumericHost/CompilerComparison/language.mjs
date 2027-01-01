// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Each program has a hand-computed outcome. The reference frontend also
// checks the original source independently of the Give-written compiler.
export function addLanguageCases(requests, {tailCalls, nestedRecords}) {
    const low = -2147483648, high = 2147483647;
    function accepted(name, source, rows, consoleTarget = false) {
        requests.push({source: "namespace Sample; " + source, rows, program: {name, console: consoleTarget}});
    }
    function refused(name, diagnostic, source) {
        requests.push({source: "namespace Sample;\r\n/*\u{1f3b8}*/ " + source, program: {name, diagnostic}});
    }

    if (tailCalls) {
        accepted("recursive entry", "public int main(int n){return if(n>0){main(n-1)}else{19};}",
            [[[low], 0, 19], [[0], 0, 19], [[2], 0, 19], [[12000], 0, 19]], true);
        accepted("simultaneous parameters",
            "int Turn(int a,int left,int b){if(left<=0){return a;}return Turn(b,left-1,a);}" +
            " public int main(int n){return Turn(17,n,43);}",
            [[[-1], 0, 17], [[1], 0, 43], [[2], 0, 17], [[301], 0, 43]]);
        accepted("stride and early exit",
            "int Climb(int i,int end,int v){if(i<end && v<18){return Climb(i+3,end,v+i);}return v;}" +
            " public int main(int n){return Climb(1,n,1);}",
            [[[0], 0, 1], [[2], 0, 2], [[5], 0, 6], [[9], 0, 13], [[high], 0, 23]]);
        accepted("deferred parameter",
            "int Last(int left,int price){if(left<=0){return price;}return Last(left-1,10/left);}" +
            " public int main(int n){return Last(n,18/n);}",
            [[[-3], 0, -6], [[0], 2, 0], [[1], 0, 10], [[7], 0, 10]]);
        accepted("unused transfer fault",
            "int Skip(int n,int q){if(n<=0){return 23;}return Skip(n-1,q/0);}" +
            " public int main(int n){return Skip(n,0);}", [[[0], 0, 23], [[11], 0, 23]]);
        accepted("checked jump",
            "int Jump(int n){if(n>=2147483647){return 9;}return Jump(n+2);}" +
            " public int main(int n){return Jump(n);}",
            [[[high - 2], 0, 9], [[high - 1], 1, 0], [[high], 0, 9]]);
        accepted("text and flag transfer",
            'string Pick(int n,bool first,string s){if(n<=0){return s;}return Pick(n-1,!first,if(first){"a\u{1f3b8}"}else{"x"});}' +
            ' public int main(int n){return Length(Pick(n,true,""));}',
            [[[0], 0, 0], [[1], 0, 3], [[2], 0, 1], [[5], 0, 3]]);
        for (const [name, call] of [
            ["unbounded direction", "F(n+1)"],
            ["stationary counter", "F(n-0)"],
            ["work after call", "1+F(n-1)"]
        ]) {
            refused(name, "MS5110", "int F(int n){if(n<=0){return 7;}return " + call +
                ";} public int main(int n){return F(n);}");
        }
        refused("moving stop", "MS5110", "int F(int i,int end){if(i>=end){return 0;}return F(i+1,end+1);}" +
            " public int main(int n){return F(0,n);}");
        refused("mutual recursion", "MS5110",
            "int F(int i){return G(i);} int G(int j){return F(j);} public int main(int n){return F(n);}");
    }

    if (nestedRecords) {
        accepted("lazy nominal fields",
            "record Price{int unit;int fee;} record Order{int count;Price price;bool waived;}" +
            " int Total(Order order){return if(order.waived){0}else{order.count*order.price.unit+order.price.fee};}" +
            " public int main(int n){return Total(Order(2,Price(30/n,n),n==0));}",
            [[[-3], 0, -23], [[0], 0, 0], [[1], 0, 61], [[2], 0, 32], [[7], 0, 15]], true);
        accepted("forward declaration and sibling offset",
            "record Box{Point first;Point second;} record Point{int x;int y;}" +
            " Box Flip(Box a){return Box(a.second,a.first);}" +
            " public int main(int n){return Flip(Box(Point(n,2),Point(4,7))).second.x;}",
            [[[low], 0, low], [[3], 0, 3], [[high], 0, high]], true);
        accepted("dormant intermediate overflow",
            "record Inner{int first;int second;} record Container{Inner pair;int tail;}" +
            " Container Make(int n){return Container(Inner(n,n+1),9);}" +
            " public int main(int n){return Make(n).tail;}", [[[2], 0, 9], [[high], 0, 9]], true);
        accepted("demanded intermediate overflow",
            "record Inner{int first;int second;} record Container{Inner pair;int tail;}" +
            " Container Make(int n){return Container(Inner(n,n+1),9);}" +
            " public int main(int n){return Make(n).pair.second;}", [[[2], 0, 3], [[high], 1, 0]], true);
        accepted("branch selects a subrecord",
            "record Key{int x;int y;} record Options{Key left;Key right;}" +
            " Key Pick(Options p,bool first){return if(first){p.left}else{p.right};}" +
            " public int main(int n){var k=Pick(Options(Key(3,10/n),Key(6,7)),n!=0);return k.y;}",
            [[[-2], 0, -5], [[0], 0, 7], [[2], 0, 5]], true);
        accepted("text scalar and flag",
            "record Label{string title;char mark;} record Stamp{Label label;int copies;bool free;}" +
            " int Cost(Stamp s){return if(s.free){0}else{Length(s.label.title)+s.copies+(int)s.label.mark};}" +
            ' public int main(int n){return Cost(Stamp(Label("A\\uD83C\\uDFB8","Q"[0]),n,n==0));}',
            [[[-3], 0, 81], [[0], 0, 0], [[1], 0, 85], [[high], 1, 0]]);
        accepted("deep projection",
            "record Leaf{int code;} record Token{Leaf leaf;} record Row{Token token;} record Page{Row row;}" +
            " public int main(int n){return Page(Row(Token(Leaf(n)))).row.token.leaf.code;}",
            [[[low], 0, low], [[high], 0, high]], true);
        refused("wrong nominal type", "MS5108",
            "record S{int key;} record T{int key;} record Box{S row;}" +
            " public int main(int n){return Box(T(n)).row.key;}");
        refused("unknown nested member", "MS5100",
            "record S{int key;} record Box{S row;} public int main(int n){return Box(S(n)).row.other;}");
        refused("recursive record", "GV2004",
            "record Left{Right pair;} record Right{Left pair;} public int main(int n){return n;}");
        refused("text assigned to flag", "MS5108",
            'record Item{bool free;} record Pack{Item item;} public int main(int n){return if(Pack(Item("no")).item.free){0}else{n};}');
    }
}
