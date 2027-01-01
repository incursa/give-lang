// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Outcomes are written independently of both compilers. A '#' marks the
// first reference diagnostic and the expected UTF-16 refusal offset.
const header = "namespace Trial; ";
const value = (result, ...args) => ({args, status: 0, value: result});
const fault = (status, ...args) => ({args, status, value: 0});
const min = -2147483648, max = 2147483647;

function program(name, body, ...rows) {
    if (!rows.length) throw new Error(name + " needs inputs");
    return {name, source: header + body, inputs: rows.map(r => r.args),
        calls: rows.map(({status, value}) => ({status, value})), offset: -1};
}

function reject(name, code, body) {
    const parts = (header + body).split("#");
    if (parts.length !== 2) throw new Error(name + " needs one diagnostic marker");
    return {name, source: parts.join(""), inputs: [], offset: parts[0].length, code};
}

function chain(depth, forward, use) {
    const types = ["record R0{int x;}"];
    let expression = "R0(n)";
    for (let i = 1; i < depth; i++) {
        const marker = i === 32 ? "#" : "";
        types.push(`record ${marker}R${i}{R${i - 1} x;}`);
        expression = `R${i}(${expression})`;
    }
    if (forward) types.reverse();
    return types.join(" ") + ` public int main(int n){return ${use ? expression + ".x".repeat(depth) : "n"};}`;
}

function shared(levels) {
    const types = ["record R0{int x;}"];
    for (let i = 1; i <= levels; i++) {
        types.push(`record R${i}{R${i - 1} left;R${i - 1} right;}`);
    }
    return types.join(" ") + " public int main(int n){return n;}";
}

const twins = "record A{int x;} record B{int x;} ";
const entry = " public int main(int n){return n;}";
const wide = size => "record Wide{" +
    Array.from({length: size}, (_, i) => `int f${i};`).join("") + "}" + entry;
const forwardCalls = (depth, body) => "Pass(".repeat(depth) + body + ")".repeat(depth);
const forwarded = "record Point{int x;int y;} record Block{Point p;int tag;} Block Pass(Block b){return b;} ";

export const records = [
    program("records/direct",
        "record Row{int x;} record Envelope{Row row;} public int main(int n){return Envelope(Row(n)).row.x;}",
        value(min, min), value(0, 0), value(max, max)),
    program("records/forward-multiple-results", forwarded +
        `public int main(int n){return ${forwardCalls(24, "Block(Point(n,1/n),n+1)")}.p.x;}`,
        value(min, min), value(0, 0), value(max, max)),
    program("records/forward-helpers", `
        public int main(int n){return Read((Make(n)).right,Make(n).tag)+Make(n).left.b;}
        int Read(Pair p,int tag){return p.b-p.a+tag;}
        Packet Make(int n){return Packet(Pair(1/n,7),3,Pair(n,11));}
        record Packet{Pair left; int tag; Pair right;}
        record Pair{int a; int b;}`, value(21, 0), value(17, 4), fault(1, min)),
    program("records/snapshot", `
        record Pair{int x; int y;}
        record Frame{Pair left; int id; Pair right;}
        Frame Flip(Frame f){return Frame(f.right,f.id,f.left);}
        public int main(int n,int mode){
            Frame f=Frame(Pair(n,8/n),7,Pair(5,n+1)); var old=f; f=Flip(f);
            return if(mode==0){f.left.x+old.right.x+f.id}else{if(mode==1){f.right.y}else{f.left.y}};
        }`, value(17, 0, 0), value(17, max, 0), fault(2, 0, 1), value(-4, -2, 1), fault(1, max, 2)),
    program("records/loop", `
        record Pair{int a;int b;} record Outer{int code;Pair p;}
        public int main(int n){var r=Outer(5,Pair(3,4));
            for(var k=0;k<n;k++){r=Outer(r.code+1,Pair(r.p.b,r.p.a));}
            return r.p.a+r.code;}`, value(8, -1), value(10, 1), value(10, 2), value(12, 3)),
    program("records/early-exit", `
        record Cell{int a; int b;} record Row{Cell c;int d;}
        Row Make(int n){if(8/n>0){return Row(Cell(n,2),4);}return Row(Cell(1,5),7);}
        public int main(int n){return Make(n).c.b;}`, value(2, 2), value(5, -2), fault(2, 0)),
    program("records/text-choice", `
        record Atom{char c;bool b;string s;} record Item{int x; Atom atom; int y;}
        Item Select(int n){return if(n<0){Item(1,Atom('z',false,"abc"),5)}else{Item(3,Atom('a',true,"🎸"),7)};}
        public int main(int n){var m=Select(n);return if(m.atom.b){(int)m.atom.c+Length(m.atom.s)+m.y}else{m.x};}`,
        value(1, -5), value(106, 1)),
    program("records/string-owner", "record Msg{string s;} record string{int x;} public int main(int n){return Msg(string(n)).s.x;}",
        value(12, 12), value(-5, -5)),
    ...[2, 10, 32].flatMap(depth => [false, true].map(forward =>
        program(`records/chain-${depth}-${forward ? "forward" : "backward"}`, chain(depth, forward, true),
            value(-9, -9), value(25, 25)))),
    program("records/shared-256", shared(8), value(17, 17)),
    program("records/wide-256", wide(256), value(17, 17)),
    program("records/wide-257", wide(257), value(17, 17)),
    reject("records/depth-33", "GV2004", chain(33, false, false)),
    reject("records/forward-depth-33", "GV2004", chain(33, true, false)),
    program("records/shared-512", shared(9), value(17, 17)),
    reject("records/cycle", "GV2004", "record #A{B b;} record B{A a;}" + entry),
    reject("records/cycle-child", "GV2004", "record Outer{A a;} record #A{B b;} record B{A a;}" + entry),
    reject("records/self", "GV2004", "record #A{A a;}" + entry),
    reject("records/unknown", "GV4004", "record A{#Missing m;}" + entry),
    reject("records/duplicate", "GV2004", "record A{int x;int #x;}" + entry),
    reject("records/empty", "GV2004", "record #A{}" + entry),
    reject("records/wrapper-field", "GV4004", "record A{#IntOption item;}" + entry),
    reject("records/field-utf16", "MS5100",
        "record P{int a;} record E{P p;}\r\npublic int main(int n){return E(P(n)).p./*🎸*/#lost;}"),
    reject("records/constructor", "MS5108", twins + "record C{A a;} public int main(int n){return C(#B(n)).a.x;}"),
    reject("records/parameter", "MS3058", twins + "int F(A a){return a.x;} public int main(int n){return F(#B(n));}"),
    reject("records/return", "MS3058", twins + "A F(int n){return #B(n);} public int main(int n){return F(n).x;}"),
    reject("records/choice", "MS5108", twins + "public int main(int n){return (if(n){A(n)}else{#B(n)}).x;}"),
    reject("records/rebind", "MS3058", twins + "public int main(int n){var a=A(n);a=#B(n);return a.x;}"),
    reject("records/typed-local", "MS3058", twins + "public int main(int n){A a=#B(n);return a.x;}"),
    reject("records/wrong-owner", "MS3058", twins +
        "record P{A a;} record Q{B a;} int F(P p){return p.a.x;} public int main(int n){return F(#Q(B(n)));}")
];

const pair = "record Pair{int first;int second;} ";
const money = pair + "record Price{Pair amounts; int tax;} ";
export const options = [
    program("option/tag-only", "public int main(int n){return Optional(true,9/n).hasValue;}",
        value(1, 0), value(1, 1)),
    program("option/present-fault", "public int main(int n){return Optional(true,9/n).value;}",
        fault(2, 0), value(4, 2)),
    program("option/absent-default", "public int main(int n){return Optional(n,9/n).value;}",
        value(0, 0), value(4, 2), value(-9, -1)),
    program("option/predicate", "public int main(int n){return Optional(12/n>0,9/(n-1)).value;}",
        value(0, -2), fault(2, 0), fault(2, 1), value(9, 2)),
    program("option/helpers", `
        private IntOption Get(int n){return Optional(n!=0,30/n);}
        int Read(IntOption x){return x.hasValue*100+x.value;}
        public int main(int n){IntOption item=Get(n);return Read(item);}`,
        value(0, 0), value(90, -3), value(106, 5)),
    program("option/choice", `
        public int main(int n){var x=Optional(n>0,20/n);var saved=x;
            x=if(n<0){Optional(true,7)}else{Optional(false,2/n)};
            return x.value+saved.value;}`, value(7, -2), value(0, 0), value(5, 4)),
    program("option/text", `
        TextOption Get(int n){return Optional(n>0,"abc🎸");}
        public int main(int n){return if(Get(n).value==""){17}else{Length(Get(n).value)};}`,
        value(17, 0), value(5, 1)),
    program("option/bool", "public int main(int n){return if(Optional(n!=0,6/n>0).value){5}else{3};}",
        value(3, 0), value(3, -1), value(5, 2)),
    program("option/char", "CharOption Get(int n){return Optional(n>=0,(char)n);} public int main(int n){return (int)Get(n).value;}",
        value(0, -1), value(65, 65), value(0x1f3b8, 0x1f3b8), fault(5, 0xd800)),
    program("option/resolve-forward", `
        public int main(int n){return Resolve(Optional(n!=0,60/n),Some,None);}
        int Some(int v){return v+3;} int None(){return -4;}`,
        value(-4, 0), value(15, 5), value(-27, -2)),
    program("option/loop-local", `
        public int main(int n){var total=0;for(var i=0;i<2;i++){
            var y=Optional(n>0,n);y=Optional(true,n+1);total+=y.value;}return total;}`, value(2, 0), value(6, 2)),
    reject("option/record", "MS5108", pair + "public int main(int n){return Optional(true,#Pair(n,0)).value.first;}"),
    reject("option/nested", "MS5108", "public int main(int n){return Optional(true,#Attempt(n)).hasValue;}"),
    reject("option/arity", "MS5107", "public int main(int n){return #Optional(n).value;}"),
    reject("option/test", "MS5108", 'public int main(int n){return Optional(#"x",n).value;}'),
    reject("option/missing", "MS5100", "public int main(int n){return Optional(true,n).#ok;}"),
    reject("option/carried", "GV2035", `
        public int main(int n){var x=Optional(n>0,9/n);for(var i=0;i<2;i++){#x=Optional(true,n);}return x.value;}`),
    reject("option/handler", "GV2013", `
        int Y(int x){return x;} int N(int e){return e;}
        public int main(int n){return #Resolve(Optional(true,n),Y,N);}`),
    reject("option/unknown-handler", "GV2013", "public int main(int n){return #Resolve(Optional(n,n),Missing,Absent);}"),
    reject("option/opaque", "GV2004", "public int main(int n){return #IntOption(1,n).value;}")
];

export const attempts = [
    program("attempt/forward-multiple-results", forwarded + `
        public int main(int n,int d,int count){
            return Attempt(${forwardCalls(12, "Block(Point(n+1,8/d),1<<count)")}).error;
        }`, value(1, max, 0, -1), value(2, 1, 0, -1), value(3, 1, 1, -1), value(0, 2, 1, 2)),
    program("attempt/scalar", `
        IntResult Read(int n){return Attempt(24/n);}
        int Score(IntResult r){return r.ok*100+r.error*10+r.value;}
        public int main(int n){return Score(Read(n));}`, value(20, 0), value(112, 2), value(92, -3)),
    program("attempt/ordered-faults", money + `
        public int main(int n,int d,int count){return Attempt(Price(Pair(n+1,8/d),1<<count)).error;}`,
        value(1, max, 0, -1), value(2, 1, 0, -1), value(3, 1, 1, -1), value(0, 2, 1, 2)),
    program("attempt/guarded-nested", money + `
        PriceResult Quote(int n){return Attempt(Price(Pair(10,8/n),3));}
        int Total(PriceResult r){return if(r.ok){r.value.amounts.first+r.value.tax}else{-r.error};}
        public int main(int n){return Total(Quote(n));}`,
        value(-2, 0), value(13, 1), value(13, -4)),
    program("attempt/failed-payload", money + `
        public int main(int n){return Attempt(Price(Pair(12,4),8/n)).value.amounts.first;}`,
        fault(4, 0), value(12, 2)),
    program("attempt/failed-payload-observed", pair +
        "public int main(int n){return Attempt(Attempt(Pair(5,7/n)).value.first).error;}",
        value(4, 0), value(0, 2)),
    program("attempt/require", pair + "public int main(int n){return Require(n>0,Pair(8/n,7)).first;}",
        fault(4, -1), fault(4, 0), value(4, 2)),
    program("attempt/require-test", "public int main(int n){return Attempt(Require(6/n,1<<n)).error;}",
        value(2, 0), value(4, 32), value(3, -1), value(0, 2)),
    program("attempt/char", "public int main(int n){return Attempt((char)n).error;}",
        value(5, -1), value(0, 0), value(0, 0xd7ff), value(5, 0xd800), value(5, 0xdfff), value(0, 0xe000),
        value(0, 0x10ffff), value(5, 0x110000)),
    program("attempt/text", 'public int main(int n){return Length(Attempt(Require(n>0,"abc")).value);}',
        value(0, 0), value(3, 2)),
    program("attempt/character-default", 'public int main(int n){return (int)Attempt("🎸A"[n]).value;}',
        value(0, -1), value(0x1f3b8, 0), value(65, 1), value(0, 2)),
    program("attempt/resolve", pair + `
        public int main(int n){return Resolve(Attempt(Pair(10,20/n)),Good,Bad).second;}
        Pair Bad(int e){return Pair(1/0,-e);} Pair Good(Pair x){return Pair(x.second,x.first+x.second);}`,
        value(-2, 0), value(15, 4), value(0, -2)),
    program("attempt/saved-producer", "public int main(int n){var x=10/n;return Recover(x,11)+x;}",
        fault(2, 0), value(-10, -2), value(4, 5)),
    program("attempt/recover-all", pair + `
        Pair Read(int n){return Pair(7,8/n);}
        public int main(int n){return Recover(Read(n),Pair(42,1/(n-2))).first;}`,
        value(42, 0), value(7, 2), value(7, 4)),
    program("attempt/failing-fallback", pair +
        "public int main(int n){return Recover(Pair(7,8/n),Pair(42,1/0)).first;}",
        fault(2, 0), value(7, 2)),
    program("attempt/declared-result", "record P{int x;} record PResult{int value;}" +
        "public int main(int n){return PResult(n).value;}", value(8, 8)),
    reject("attempt/option", "MS5108", "public int main(int n){return Attempt(#Optional(n,n)).error;}"),
    reject("attempt/arity", "MS5107", "public int main(int n){return #Attempt(n,0).ok;}"),
    reject("attempt/opaque", "GV2004", "public int main(int n){return #IntResult(1,0,n).value;}"),
    reject("attempt/declared-collision", "MS5108", "record P{int x;} record PResult{int x;}" +
        "public int main(int n){return Attempt(#P(n)).ok;}"),
    reject("attempt/function-collision", "MS5108", "record P{int x;} int PResult(int x){return x;}" +
        "public int main(int n){return Attempt(#P(n)).ok;}"),
    reject("attempt/public-result", "GV4011", "public #IntResult F(int n){return Attempt(n);}" + entry),
    reject("attempt/public-parameter", "GV4011", "public int F(#IntResult x){return x.ok;}" + entry),
    reject("attempt/wrong-fallback", "MS5108", twins + "public int main(int n){return #Recover(A(n),B(n)).x;}"),
    reject("attempt/wrapper-fallback", "MS5108", "public int main(int n){return Recover(Attempt(n),#Attempt(1)).ok;}"),
    reject("attempt/require-wrapper", "MS5108", "public int main(int n){return Require(n,#Attempt(n)).ok;}"),
    reject("attempt/wrong-handler", "GV2013", `
        int Yes(int x){return x;} int No(){return 9;}
        public int main(int n){return #Resolve(Attempt(n),Yes,No);}`),
    reject("attempt/wrong-subject", "GV2013", `
        int Yes(int x){return x;} int No(){return 9;}
        public int main(int n){return Resolve(#n,Yes,No);}`)
];

const choice = "union Choice{None();Some(int item);} ";
const one = "union One{Only(int x);} ";
const select = expression => choice + "public int main(int n){return " + expression + ";}";
const indices = count => Array.from({length: count}, (_, i) => i);

function alternatives(count) {
    const tags = indices(count);
    const arms = tags.map(i => `A${i}()=>${i}`).reverse();
    return "union " + (count > 32 ? "#" : "") + "Tag{" + tags.map(i => `A${i}();`).join("") +
        "} public int main(int n){var t=if(n<0){Tag.A0()}else{if(n==0){Tag.A13()}else{Tag.A31()}};" +
        "return t switch{" + arms.join(",") + "};}";
}

function payloads(count) {
    const ids = indices(count);
    return "union " + (count > 31 ? "#" : "") + "Batch{Items(" + ids.map(i => "int v" + i).join(",") +
        ");} public int main(int n){return Batch.Items(" + ids.join(",") + ") switch{Items(" +
        ids.map(i => "a" + i).join(",") + ")=>a0+a13+a30+n};}";
}

export const unions = [
    program("union/declaration-order", `
        union Decision{Accept(int count);Wait(int delay);Reject();}
        int Cost(Decision d){return d switch{Wait(t)=>60*t,Reject()=>-1,Accept(t)=>15*t};}
        public int main(int n){return Cost(if(n<0){Decision.Reject()}else{
            if(n==0){Decision.Wait(3)}else{Decision.Accept(n)}});}`,
        value(-1, -2), value(180, 0), value(45, 3), fault(1, max)),
    program("union/forward-nested", `
        public int main(int n){return Read(Make(n).item).second;}
        Pair Read(Message m){return m switch{Data(x,ok)=>if(ok){x}else{Pair(0,-1)},Empty()=>Pair(1,7)};}
        Envelope Make(int n){return Envelope(9/n,if(n<0){Message.Empty()}else{Message.Data(Pair(3/n,n+2),n<3)});}
        record Envelope{int unused;Message item;}
        union Message{Data(Pair p,bool valid);Empty();}
        record Pair{int first; int second;}`, value(7, -1), value(2, 0), value(4, 2), value(-1, max)),
    program("union/nested-bindings", choice + `
        union Outer{First(Choice child,int extra);Second(Choice child,int extra);}
        public int main(int n){var u=if(n>0){Outer.First(Choice.Some(n),3)}else{Outer.Second(Choice.None(),7)};
            return u switch{
                Second(c,x)=>c switch{Some(y)=>x-y,None()=>x+1},
                First(c,x)=>c switch{None()=>x-1,Some(y)=>x*y}
            };}`, value(8, 0), value(6, 2), fault(1, max)),
    program("union/chained", choice + `
        union Wrap{Item(Choice inner);Empty();}
        public int main(int n){return Wrap.Item(Choice.Some(n)) switch{Empty()=>Choice.None(),Item(x)=>x}
            switch{Some(y)=>y,None()=>1/0}*2;}`, value(0, 0), value(-6, -3), fault(1, max)),
    program("union/scalars", `
        union Token{Char(char c);Word(string text);Other(bool positive);}
        public int main(int n){var t=if(n<0){Token.Char('🎸')}else{if(n==0){Token.Word("A🎸")}else{Token.Other(n>1)}};
            return t switch{Word(x)=>Length(x),Other(x)=>if(x){1}else{2},Char(x)=>(int)x};}`,
        value(0x1f3b8, -1), value(3, 0), value(2, 1), value(1, 2)),
    program("union/dormant", select("Choice.Some(7/n) switch{Some(x)=>n,None()=>1/0}"),
        value(0, 0), value(4, 4)),
    program("union/one-case", one + "public int main(int n){return One.Only(7/n) switch{Only(x)=>42};}",
        value(42, 0), value(42, 3)),
    program("union/one-case-tag", one + "public int main(int n){return Require(n>0,One.Only(7/n)) switch{Only(x)=>42};}",
        fault(4, 0), fault(4, -1), value(42, 3)),
    program("union/one-case-record", one + pair + `
        public int main(int n){return Require(10/n,One.Only(n)) switch{Only(x)=>Pair(1/0,x)}.second;}`,
        fault(2, 0), fault(4, 20), value(4, 4)),
    program("union/loop", choice + `
        public int main(int n){var x=Choice.None();for(var i=0;i<n;i++){
            x=x switch{None()=>Choice.Some(i),Some(v)=>Choice.Some(v+i)};
        }return x switch{None()=>-1,Some(v)=>v};}`, value(-1, 0), value(0, 1), value(10, 5)),
    program("union/result", choice + `
        ChoiceResult Read(int n){return Attempt(Choice.Some(20/n));}
        public int main(int n){var r=Read(n);return if(r.ok){r.value switch{Some(v)=>v,None()=>1/0}}else{-r.error};}`,
        value(-2, 0), value(5, 4), value(-10, -2)),
    program("union/failed-result", select("Attempt(Choice.Some(1/n)).value switch{None()=>3,Some(x)=>2}"),
        fault(4, 0), value(2, -1)),
    program("union/optional-arm", select("Choice.Some(n) switch{None()=>Optional(false,1/0),Some(x)=>Optional(x,7/x)}.value"),
        value(0, 0), value(3, 2), value(-3, -2)),
    program("union/recover", select("Recover(Choice.Some(9/n),Choice.None()) switch{None()=>5,Some(x)=>x}"),
        value(5, 0), value(-4, -2)),
    program("union/handler", choice + `
        public int main(int n){return Resolve(Attempt(Choice.Some(9/n)),Read,Fail);}
        int Read(Choice x){return x switch{Some(v)=>v,None()=>0};} int Fail(int error){return -error;}`,
        value(-2, 0), value(3, 3)),
    program("union/multiline", `
        union Box{Make(int x,/*\n*/);}
        int Read(Box b,
        ){return b switch{Make(x,
            )=>x,};}
        public int main(int n){return Read(Box.Make(
            n,),);}`, value(7, 7), value(-1, -1)),
    program("union/32-cases", alternatives(32), value(0, -1), value(13, 0), value(31, 1)),
    program("union/31-payloads", payloads(31), value(43, 0), value(42, -1), fault(1, max)),
    reject("union/empty", "GV2134", "union #U{}" + entry),
    reject("union/33-cases", "GV2134", alternatives(33)),
    reject("union/32-payloads", "GV2134", payloads(32)),
    reject("union/repeated-label", "GV2134", "union U{A(int x);#A(bool b);}" + entry),
    reject("union/repeated-field", "GV2134", "union U{A(int x,int #x);}" + entry),
    reject("union/wrapper-field", "GV4004", "union U{A(#IntOption x);}" + entry),
    reject("union/unknown-field", "GV4004", "union U{A(#Missing x);}" + entry),
    reject("union/private-field", "GV4011", "public union U{A(#P p);} record P{int n;}" + entry),
    reject("union/private-type", "GV4011", "public record P{#U item;} union U{A();}" + entry),
    reject("union/cycle", "GV2004", "union #U{A(P p);} record P{U other;}" + entry),
    reject("union/constructor", "GV2134", select("#Choice(0,n).caseIndex")),
    reject("union/unknown-case", "GV2134", select("Choice.#Missing(n) switch{None()=>0,Some(x)=>x}")),
    reject("union/arity", "GV2134", select("Choice.#Some() switch{Some(x)=>x,None()=>0}")),
    reject("union/argument", "MS5108", select("Choice.Some(#true) switch{Some(x)=>x,None()=>0}")),
    reject("union/argument-owner", "MS5108", twins +
        "union U{One(A x);} public int main(int n){return U.One(#B(n)) switch{One(v)=>v.x};}"),
    reject("union/owner", "MS3058", choice + `
        union Twin{None();Some(int item);}
        int Read(Choice x){return x switch{None()=>0,Some(v)=>v};}
        public int main(int n){return Read(#Twin.Some(n));}`),
    reject("union/record-qualified", "MS5105", "record T{int x;} public int main(int n){return #T.A(n);}"),
    reject("union/record-method", "GV2011", "record T{int x;} public int main(int n){return T(n).#A(n);}"),
    reject("union/value-method", "GV2011", choice +
        "public int main(int n){var x=Choice.None();return x.#Some(n);}"),
    reject("union/raw-tag", "GV2135", select("Choice.None().#caseIndex")),
    reject("union/raw-payload", "GV2135", select("Choice.Some(n).#item1")),
    reject("union/missing-parens", "MS5105", select("#Choice.None")),
    reject("union/optional", "MS5108", select("Optional(n,#Choice.None()).hasValue")),
    reject("union/nonunion", "GV2135", select("#n switch{Some(x)=>x,None()=>0}")),
    reject("union/empty-switch", "GV2136", select("Choice.None() #switch{}")),
    reject("union/missing-arm", "GV2136", select("Choice.Some(n) #switch{Some(v)=>v}")),
    reject("union/duplicate-arm", "GV2135", select("Choice.None() switch{None()=>0,Some(x)=>x,#None()=>0}")),
    reject("union/unknown-arm", "GV2135", select("Choice.None() switch{None()=>0,/*🎸*/#Other(x)=>x}")),
    reject("union/arm-arity", "GV2135", select("Choice.None() switch{#None(x)=>x,Some(x)=>x}")),
    reject("union/duplicate-binding", "MS5104",
        "union U{A(int x,int y);} public int main(int n){return U.A(n,n) switch{A(x,#x)=>x};}"),
    reject("union/shadow", "MS5104", select("Choice.None() switch{None()=>0,Some(#n)=>n}")),
    reject("union/reserved", "MS5104", select("Choice.None() switch{None()=>0,Some(#Sum)=>n}")),
    reject("union/escaped", "MS5105", select("Choice.Some(n) switch{Some(x)=>x,None()=>#x}")),
    reject("union/unused-arm-type", "MS5108", select("Choice.None() switch{Some(x)=>#true,None()=>0}")),
    reject("union/arrow", "GV2135", select("Choice.None() switch{Some(x)#= >x,None()=>0}")),
    reject("union/argument-comma", "MS2005", select("Choice.Some(n,#) switch{Some(x)=>x,None()=>0}")),
    reject("union/payload-comma", "MS2005", "union U{A(int x,#);}" + entry),
    reject("union/binding-comma", "MS2005", select("Choice.None() switch{Some(x,#)=>x,None()=>0}"))
];

const view = "shape S{int x;} record R{int z;int x;} ";
const face = "interface I{int x;} ";
const get = "int Get(S r){return r.x;} ";
const local = expr => view + "public int main(int n){S s=R(1,n);return " + expr + ";}";

function ancestry(count, forward) {
    const types = ["shape V0{int x;}"];
    for (let i = 1; i < count; i++) {
        const marker = count > 16 && i === 1 ? "#" : "";
        types.push(`shape V${i} extends ${marker}V${i - 1}{}`);
    }
    if (forward) types.reverse();
    return types.join(" ") + ` record R{int x;} int Get(V${count - 1} r){return r.x;}
        public int main(int n){return Get(R(n));}`;
}

export const layouts = [
    program("layout/structural-order", `
        private shape S{int x;int y;}
        record Row{bool spare;int y;char key;int x;}
        int Diff(S r){return r.x-r.y;}
        public int main(int n){return Diff(Row(true,3,(char)(1/n),n));}`,
        value(-3, 0), value(-6, -3), fault(1, min)),
    program("layout/structural-nested", `
        shape S{int x;int y;}
        record P{int y;int x;} record Row{int extra;P p;}
        int Get(S r){return r.x;}
        public int main(int n){return Get(Row(1/n,P(1/n,n)).p);}`, value(0, 0), value(-6, -6)),
    program("layout/return", view + "S Make(int n){return R(1/n,n);} public int main(int n){return Make(n).x;}",
        value(0, 0), value(7, 7)),
    program("layout/rebind", view + `
        record Second{int x;bool ok;}
        public int main(int n){S s=R(1/n,n);var old=s;s=Second(n+1,true);return old.x+s.x;}`,
        value(1, 0), value(9, 4), fault(1, max)),
    program("layout/test-demand", view + `
        public int main(int n){return if(R(1/n,n) is S){1}else{0};}`, value(1, 0), value(1, 2)),
    program("layout/test-required", view + `
        public int main(int n){return if(R(n,1/n) is S){1}else{0};}`, fault(2, 0), value(1, 2)),
    program("layout/test-bound", view + `
        bool Test(S s){return s is S;}
        public int main(int n){var r=R(1/n,n);var ok=(r is S);return if(ok && Test(r)){r.x}else{7};}`,
        value(0, 0), value(-5, -5)),
    program("layout/test-short-circuit", view + `
        public int main(int n){return if(n!=0 && R(1,1/n) is S){4}else{9};}`,
        value(9, 0), value(4, 2)),
    program("layout/text-alias", `
        shape TextView{string x;} record Row{text x;}
        int Read(TextView v){return Length(v.x);} public int main(int n){return Read(Row("abc"))+n;}`,
        value(2, -1), value(3, 0)),
    program("layout/option", `
        shape Present{int hasValue;} int Read(Present p){return p.hasValue;}
        public int main(int n){return Read(Optional(n,1/0));}`, value(1, -1), value(0, 0)),
    program("layout/result", `
        shape Error{int error;} int Read(Error e){return e.error;}
        public int main(int n){return Read(Attempt(1/n));}`, value(0, -1), value(2, 0)),
    program("layout/record-extends", `
        record Row extends Both{int z;}
        shape Both extends Base{int y;} shape Base{int x;}
        public int main(int n){var a=Row(n,2,3);return a.x+10*a.y+100*a.z;}`,
        value(324, 4), value(319, -1)),
    program("layout/empty-extension", "shape S{int x;} record R extends S{} public int main(int n){return R(n).x;}",
        value(0, 0), value(12, 12)),
    program("layout/shape-claim", `
        record A implements S{int y;int x;} shape S{int x;} int Get(S r){return r.x;}
        public int main(int n){return Get(A(1/n,n));}`, value(0, 0), value(-1, -1)),
    program("layout/explicit", face + `
        record R implements I{int z;int x;}
        int Get(I r){return r.x;} public int main(int n){return Get(R(1/n,n));}`,
        value(0, 0), value(21, 21)),
    program("layout/multiple", `
        interface X{int x;} interface Y{int y;}
        record Both implements X,Y{int y;int z;int x;}
        int Diff(X a,Y b){return a.x-b.y;}
        public int main(int n){var r=Both(7,1/n,n);return Diff(r,r);}`, value(-7, 0), value(1, 8)),
    program("layout/ancestor-claim", `
        record R implements J{int y;int x;}
        interface J extends I{int y;} interface I{int x;}
        int Get(I s){return s.x;} int Next(J j){return Get(j);}
        public int main(int n){return Next(R(1/n,n));}`, value(0, 0), value(-1, -1)),
    program("layout/ancestor-test", face + `
        interface J extends I{int y;} record R implements J{int y;int x;}
        public int main(int n){return if(R(1/n,n) is I){3}else{0};}`, value(3, 0), value(3, 3)),
    program("layout/inherited-claim", `
        record R extends S implements I{int extra;} shape S{int x;} interface I{int x;}
        int Read(I i){return i.x;} public int main(int n){return Read(R(n,1/n));}`, value(0, 0), value(-7, -7)),
    program("layout/16-bases", ancestry(16, false), value(2, 2)),
    program("layout/16-forward-bases", ancestry(16, true), value(-3, -3)),
    reject("layout/17-bases", "GV2006", ancestry(17, false)),
    reject("layout/17-forward-bases", "GV2006", ancestry(17, true)),
    reject("layout/construction", "GV2004", view + "public int main(int n){return #S(n).x;}"),
    reject("layout/attempt-view", "MS5108", local("Attempt(#s).error")),
    reject("layout/require-view", "MS5108", local("Require(n>0,#s).x")),
    reject("layout/recover-view", "MS5108", local("Recover(s,#s).x")),
    reject("layout/carried-view", "GV2035", view +
        "public int main(int n){S s=R(1,n);for(var i=0;i<2;i++){#s=R(2,s.x+1);}return s.x;}"),
    reject("layout/hidden-extra", "MS5100", local("s.#z")),
    reject("layout/choice", "MS5108", local("(if(n){s}else{#R(2,n)}).x")),
    reject("layout/view-as-record", "MS3058", view + "R Get(S s){return #s;} public int main(int n){return Get(R(1,n)).x;}"),
    reject("layout/test-concrete", "GV2011", view + "public int main(int n){return if(R(1,n) is #R){n}else{0};}"),
    reject("layout/test-scalar", "GV2011", view + "public int main(int n){return if(n is #S){n}else{0};}"),
    reject("layout/test-unknown", "GV2011", view + "public int main(int n){return if(R(1,n) is #Unknown){n}else{0};}"),
    reject("layout/test-union", "GV2011", view + choice +
        "public int main(int n){return if(Choice.Some(n) is #S){n}else{0};}"),
    reject("layout/field-name", "MS3058", "shape S{int x;} record T{int y;} " + get +
        "public int main(int n){return Get(#T(n));}"),
    reject("layout/field-type", "MS3058", "shape S{int x;} record T{bool x;} " + get +
        "public int main(int n){return Get(#T(n>0));}"),
    reject("layout/missing-claim", "MS3058", face +
        "record T{int x;} int Get(I x){return x.x;} public int main(int n){return Get(#T(n));}"),
    reject("layout/missing-claim-test", "GV2011", face +
        "record T{int x;} public int main(int n){return if(T(n) is #I){n}else{0};}"),
    reject("layout/claim-name", "MS3054", face + "record R implements #I{int z;}" + entry),
    reject("layout/claim-type", "MS3054", face + "record R implements #I{bool x;}" + entry),
    reject("layout/claim-missing", "MS3053", "record R implements #Missing{int x;}" + entry),
    reject("layout/claim-repeat", "MS3053", face + "record R implements I,#I{int x;}" + entry),
    reject("layout/claim-view", "MS3053", face + "shape S implements #I{int x;}" + entry),
    reject("layout/base-missing", "GV2006", "shape T extends #Unknown{int y;}" + entry),
    reject("layout/base-kind", "GV2006", face + "record R extends #I{int y;}" + entry),
    reject("layout/base-concrete", "GV2006", view + "record T extends #R{int y;}" + entry),
    reject("layout/base-duplicate", "GV2006", view + "record #T extends S{int x;}" + entry),
    reject("layout/base-cycle", "GV2006", "shape S extends #T{int x;} shape T extends S{int y;}" + entry),
    reject("layout/base-self", "GV2006", "shape S extends #S{int x;}" + entry),
    reject("layout/public", "GV4004", "public shape #S{int x;}" + entry),
    reject("layout/public-extends", "GV4004", view + "public record #T extends S{int y;}" + entry),
    reject("layout/public-helper", "GV4011", view + "public int Get(#S s){return s.x;}" + entry),
    reject("layout/view-field", "GV2004", view + "record T{#S value;}" + entry),
    reject("layout/nested-field", "GV2004", view + "shape T{#R value;}" + entry),
    reject("layout/union-field", "GV2004", view + "union U{One(#S s);}" + entry),
    reject("layout/resolve-handler", "GV2013", view + get +
        "int Fail(int e){return -e;} public int main(int n){return #Resolve(Attempt(R(1,n)),Get,Fail);}")
];

const positive = "shape Positive{int x;requires Check;} bool Check(int x){return x>0;} ";
const checked = "record P{int x;requires Check;} bool Check(int x){return x>0;} ";
const validated = "shape S{int x;requires Ok;} record R{int x;} ";

function requirements(count) {
    const ids = indices(count);
    const clauses = ids.map(i => `requires ${i === 16 ? "#" : ""}V${i};`);
    const predicates = ids.map(i => `bool V${i}(int x){return x>=${i};}`);
    return "record R{int x;" + clauses.join("") + "}" + predicates.join(" ") +
        " public int main(int n){return R(n).x;}";
}

export const contracts = [
    program("contract/construction", `
        record Pair{int x;int y;requires Check;}
        bool Check(int a,int b){return a>0;}
        public int main(int n){return Pair(n,5).y;}`, fault(4, -1), fault(4, 0), value(5, 2)),
    program("contract/forward-validator", `
        public int main(int n){return Read(Row(n));}
        shape S{int x;requires Valid;}
        record Row{int x;}
        int Read(S x){return x.x;}
        bool Valid(int x){return Test(x)>0;}
        int Test(int x){return 8/x;}`, fault(4, -2), fault(2, 0), value(4, 4), fault(4, 10)),
    program("contract/order", `
        record R{int x;requires Forward;requires Probe;}
        int Forward(int x){return x;} int Probe(int x){return 1/x;}
        public int main(int n){return R(n).x;}`, value(-1, -1), fault(4, 0), value(1, 1), fault(4, 2)),
    program("contract/field-demand", `
        record Pair{int x;int y;requires Check;}
        bool Check(int a,int b){return true;}
        public int main(int n){return Pair(n,1/n).x;}`, value(0, 0), value(3, 3)),
    program("contract/nested-validator", `
        record P{int x;int y;} record R{P p;int z;requires Check;}
        bool Check(P q,int z){return q.x>=z;} public int main(int n){return R(P(n,1/n),0).z;}`,
        fault(4, -1), value(0, 0), value(0, 3)),
    program("contract/dormant-record", checked + `
        record R{P p;int z;} int Ignore(P p){return 7;}
        public int main(int n){return R(P(n),9).z+Ignore(P(n));}`, value(16, 0), value(16, 1)),
    program("contract/complete-record", checked + `
        record R{P p;int z;} public int main(int n){return Attempt(R(P(n),9)).error;}`, value(4, 0), value(0, 1)),
    program("contract/recovery", checked + "public int main(int n){return Recover(P(n),P(7)).x;}",
        value(7, -1), value(7, 0), value(5, 5)),
    program("contract/inactive-union", checked + `
        union U{None();Some(P p);}
        public int main(int n){return Attempt(if(n<0){U.None()}else{U.Some(P(n))}).error;}`,
        value(0, -1), value(4, 0), value(0, 1)),
    program("contract/unused-union", checked + `
        union U{None();Some(P p);}
        public int main(int n){return U.Some(P(n)) switch{None()=>0,Some(v)=>1};}`, value(1, 0), value(1, 1)),
    program("contract/inherited", positive + "record R extends Positive{int y;} public int main(int n){return R(n,8).y;}",
        fault(4, 0), value(8, 1)),
    program("contract/explicit", positive + "record R implements Positive{int x;} public int main(int n){return R(n).x;}",
        value(0, 0), value(1, 1)),
    program("contract/interface", `
        interface I{int x;requires Check;} bool Check(int x){return x>0;}
        record R implements I{int unused;int x;} int Read(I s){return s.x;}
        public int main(int n){return Read(R(1/n,n));}`, fault(4, 0), value(1, 1)),
    program("contract/derived-projection", `
        interface J extends I{int y;requires Smaller;} interface I{int x;requires Valid;}
        record R implements J{int y;int x;}
        bool Valid(int x){return x>0;} bool Smaller(int x,int y){return x<y;}
        int First(I p){return p.x;} int Read(J p){return First(p);}
        public int main(int n,int direct){return if(direct){First(R(4,n))}else{Read(R(4,n))};}`,
        value(3, 3, 0), fault(4, -1, 0), fault(4, 4, 0), value(5, 5, 1)),
    program("contract/test-order", positive + `
        shape T extends Positive{int y;requires Safe;} bool Safe(int a,int b){return b/a>0;}
        record R{int y;int x;} public int main(int n){return if(R(5,n) is T){n}else{-7};}`,
        value(-7, 0), value(-7, -1), value(2, 2), value(-7, 6)),
    program("contract/test-field-demand", `
        shape S{int x;int y;requires Check;} bool Check(int a,int b){return a>0;}
        record R{int y;int x;} public int main(int n){return if(R(1/n,n) is S){1}else{0};}`,
        value(0, -1), fault(2, 0), value(1, 2)),
    program("contract/test-fault", validated + `
        int Ok(int x){return 2/x;} int AsInt(bool b){return if(b){1}else{0};}
        public int main(int n){var r=R(n);return AsInt((r is S));}`,
        value(1, -1), fault(2, 0), value(1, 2), value(0, 3)),
    program("contract/test-and-rebind", validated + `
        int Ok(int x){return x;} public int main(int n){var r=R(n);
            if(r is S){r=R(0);S s=r;return s.x;}return 7;}`, fault(4, -1), value(7, 0), fault(4, 2)),
    program("contract/return", validated + `
        S Make(int x){return R(x);} int Ok(int x){return x;} public int main(int n){return Make(n).x;}`,
        value(-1, -1), fault(4, 0), value(1, 1)),
    program("contract/rebind", validated + `
        int Ok(int x){return x;} public int main(int n){S s=R(2);s=R(n);return s.x;}`, fault(4, 0), value(1, 1)),
    program("contract/16-validators", requirements(16), fault(4, 14), value(15, 15)),
    reject("contract/17-validators", "GV2006", requirements(17)),
    reject("contract/missing", "GV2006", "record R{int x;requires #Missing;}" + entry),
    reject("contract/arity", "GV2006", "shape S{int x;requires #T;} bool T(int x,int y){return true;}" + entry),
    reject("contract/type", "GV2006", "shape S{int x;requires #T;} bool T(bool a){return a;}" + entry),
    reject("contract/result", "GV2006", "record R{int x;requires #T;} char T(int x){return 'a';}" + entry),
    reject("contract/duplicate", "GV2006", "record R{int x;requires T;requires #T;} int T(int x){return x;}" + entry),
    reject("contract/inherited-duplicate", "GV2006", positive + "shape T extends Positive{requires #Check;}" + entry),
    reject("contract/record-cycle", "MS5110",
        "record R{int x;requires V;} bool V(int x){return Valid(x);} bool Valid(int x){return #R(x).x>0;}" + entry),
    reject("contract/projection-cycle", "MS5110", validated +
        "bool Ok(int x){return Good(#R(x));} bool Good(S s){return s.x>0;}" + entry),
    reject("contract/test-cycle", "MS5110", validated + "bool Ok(int x){return R(x) is #S;}" + entry),
    reject("contract/return-cycle", "MS5110", validated +
        "bool Ok(int x){return Wrap(x).x>0;} S Wrap(int x){return #R(x);}" + entry),
    reject("contract/binding-cycle", "MS5110", validated + "bool Ok(int x){S s=#R(x);return s.x>0;}" + entry)
];

const keyed = "record A{int x;equality(x);} ";
const ordinal = "record Id{int n;equality(n);ordinal(n);} ";
const compare = expr => keyed + "public int main(int n){return if(" + expr + "){4}else{3};}";

export const identities = [
    program("identity/equal", compare("A(n)==A(2)"), value(4, 2), value(3, 0), value(3, -2)),
    program("identity/distinct", compare("A(n)!=A(2)"), value(3, 2), value(4, 0), value(4, -2)),
    program("identity/text", `
        record Key{string x;equality(x);}
        Key Make(int n){return Key(if(n>0){"🎸"}else{"x"});}
        public int main(int n){return if(Make(n)==Key("\\uD83C\\uDFB8")){1}else{0};}`,
        value(1, 1), value(0, 0)),
    program("identity/bool", `
        record Flag{bool b;equality(b);}
        public int main(int n){return if(Flag(n==0)!=Flag(true)){1}else{0};}`, value(1, -1), value(0, 0)),
    program("identity/char", `
        record Key{char c;equality(c);ordinal(c);}
        public int main(int n){var k=Key((char)n);return if(k==Key('A')){1}else{(int)k};}`,
        value(1, 65), value(0x1f3b8, 0x1f3b8), fault(5, 0xd800), fault(5, -1)),
    program("identity/code", ordinal + "public int main(int n){return (int)Id(n);}",
        value(max, max), value(min, min), value(0, 0)),
    program("identity/reversed", `
        record Key{ordinal(x);int x;equality(x);} public int main(int n){return (int)Key(n);}`,
        value(-1, -1), value(2, 2)),
    program("identity/contextual", `
        record equality{int ordinal;equality(ordinal);ordinal(ordinal);}
        public int main(int n){return (int)equality(n);}`, value(5, 5), value(-3, -3)),
    program("identity/projection", ordinal + `
        record Row{Id id;int extra;} bool Active(Id k){return k!=Id(0);}
        Row Read(int n){return Row(Id(n),1/n);}
        public int main(int n){var r=Read(n);return if(Active(r.id)){(int)r.id}else{-1};}`,
        value(-1, 0), value(12, 12), value(-7, -7)),
    program("identity/switch", ordinal + `
        union U{Key(Id id);Absent();}
        public int main(int n){return if(U.Key(Id(n)) switch{Absent()=>Id(2),Key(k)=>k}==Id(2)){5}else{0};}`,
        value(5, 2), value(0, 0)),
    program("identity/loop", ordinal + `
        public int main(int n){var k=Id(0);for(var i=0;i<n;i++){if(k==Id(4)){break;}k=Id((int)k+1);}return (int)k;}`,
        value(0, 0), value(2, 2), value(4, 8)),
    program("identity/explicit-view", face + `
        record A implements I{int x;equality(x);} int Read(I i){return i.x;}
        public int main(int n){return if(A(n)==A(0)){1}else{Read(A(n))};}`, value(1, 0), value(3, 3)),
    program("identity/guarded-equality", `
        record Key{int x;equality(x);requires Valid;} bool Valid(int x){return x>0;}
        public int main(int n){return if(n!=0 && Key(n)==Key(1/0)){1}else{0};}`,
        value(0, 0), fault(4, -1), fault(2, 2)),
    program("identity/guarded-code", `
        public record Key{int x;equality(x);ordinal(x);requires Valid;}
        bool Valid(int x){return x>0;}
        public int main(int n){return (int)Key(n);}`, fault(4, 0), value(5, 5)),
    program("identity/attempt", `
        record Key{int x;equality(x);requires Valid;} bool Valid(int x){return x>0;}
        public int main(int n){return Attempt(Key(n)!=Key(10/n)).error;}`,
        value(4, -1), value(4, 0), value(0, 2), value(4, 15)),
    reject("identity/mixed", "MS3058", keyed + "record B{int x;equality(x);} " +
        "public int main(int n){return if(A(n)==#B(n)){1}else{0};}"),
    reject("identity/record-scalar", "MS3058", compare("A(n)==#n")),
    reject("identity/scalar-record", "MS3058", compare("#n==A(n)")),
    reject("identity/ordering", "MS5108", compare("#A(n)<A(2)")),
    reject("identity/unmarked", "MS5108", "record A{int x;} public int main(int n){return if(#A(n)==A(2)){4}else{3};}"),
    reject("identity/implicit", "MS5109", ordinal + "public int main(int n){return #Id(n);}"),
    reject("identity/unavailable", "GV2071", keyed + "public int main(int n){return (#int)A(n);}"),
    reject("identity/no-equality", "GV2132", "record A{int x;ordinal(#x);}" + entry),
    reject("identity/unknown-key", "GV2131", "record A{int x;equality(#y);}" + entry),
    reject("identity/ordinal-name", "GV2132", "record A{int x;equality(x);ordinal(#y);}" + entry),
    reject("identity/duplicate", "GV2131", "record A{int x;equality(x);#equality(x);}" + entry),
    reject("identity/repeated-code", "GV2132", "record A{int x;equality(x);ordinal(x);#ordinal(x);}" + entry),
    reject("identity/multiple-fields", "GV2131", "record A{int x;int y;equality(#x);}" + entry),
    reject("identity/multiple-keys", "MS2001", "record A{int x;int y;equality(x#,y);}" + entry),
    reject("identity/nested", "GV2131", keyed + "record B{A a;equality(#a);}" + entry),
    reject("identity/bool-code", "GV2132", "record A{bool x;equality(x);ordinal(#x);}" + entry),
    reject("identity/text-code", "GV2132", "record A{string x;equality(x);ordinal(#x);}" + entry),
    reject("identity/inherited", "GV2131", "shape S{int x;} record A extends S{equality(#x);}" + entry),
    reject("identity/shape", "MS2001", "shape S{int x;equality#(x);}" + entry)
];

// Keep each producer nested in its unrelated consumer. Naming intermediate
// values would hide a compiler that lowers a call once for every projection.
const triple = "record P{int x;int y;int z;} ";
const pass = "P F(P v){return v;} ";
const tagged = "union U{A(P p);B();} U Pass(U u){return u;} ";
const ordinary = [value(-1, -1), value(0, 0), value(2, 2), value(max, max)];
function compose(name, depth, declarations, step, field, ...rows) {
    let expr = "P(n,1/n,n+1)";
    for (let i = 0; i < depth; i++) expr = step(expr);
    return program("composition/" + name, triple + declarations +
        `public int main(int n){return ${expr}.${field};}`, ...rows);
}

// The division survives local copies. Only whole-record completion demands it.
// Width is 256 for R8 and 258 for its private recovery wrapper.
function tree(name, helpers, result, ...rows) {
    let types = "record R0{int x;} ", init = "";
    for (let i = 1; i <= 8; i++) {
        const type = "R" + (i - 1), prev = "r" + (i - 1);
        types += `record R${i}{${type} left;${type} right;} `;
        const args = i === 1 ? "R0(n),R0(1/n)" : prev + "," + prev;
        init += `var r${i}=R${i}(${args});`;
    }
    return program("composition/wide-" + name, types + helpers +
        `public int main(int n){${init}return ${result};}`, ...rows);
}
const deepField = ".right".repeat(7) + ".left.x";

export const composition = [
    compose("leading", 18, "record R{P inner;int last;} R Wrap(P p){return R(p,1/0);} ",
        p => `Wrap(${p}).inner`, "x", ...ordinary),
    compose("middle", 18, "record R{int a;P inner;int b;} R Wrap(P p){return R(1/0,p,1/0);} ",
        p => `Wrap(${p}).inner`, "y", value(-1, -1), fault(2, 0), value(0, 2)),
    compose("constructor", 12, "record R{int a;P inner;} R Pass(R r){return r;} ",
        p => `Pass(R(1/0,${p})).inner`, "x", ...ordinary),
    compose("choice", 12, pass, p => `F(if(n>0){${p}}else{P(3,5,7)})`, "x",
        value(3, -1), value(3, 0), value(2, 2), value(max, max)),
    compose("require", 18, "", p => `Require(n>=0,${p})`, "x", fault(4, -1), value(0, 0), value(2, 2)),
    compose("recover", 12, "", p => `Recover(${p},P(7,9,12))`, "x",
        value(-1, -1), value(7, 0), value(2, 2), value(7, max)),
    compose("attempt", 12, "", p => `Attempt(${p}).value`, "x",
        value(-1, -1), fault(4, 0), value(2, 2), fault(4, max)),
    compose("resolve", 9, pass + "P Bad(int err){return P(err,9,7);} ",
        p => `Resolve(Attempt(${p}),F,Bad)`, "x", value(-1, -1), value(2, 0), value(2, 2), value(1, max)),
    compose("switch", 9, tagged, p => `Pass(U.A(${p})) switch{A(p)=>p,B()=>P(3,5,7)}`, "x", ...ordinary),
    compose("switch-constructor", 9, pass + tagged,
        p => `U.A(F(${p})) switch{B()=>P(3,5,7),A(p)=>p}`, "x", ...ordinary),
    compose("single-arm", 9, pass + "union U{A(P p);} U Pass(U u){return u;} ",
        p => `Pass(U.A(${p})) switch{A(p)=>F(p)}`, "x", ...ordinary),
    compose("record-validator", 9,
        "record R{int a;P p;requires Ok;} bool Ok(int a,P v){return a>0;} ",
        p => `R(1,${p}).p`, "x", ...ordinary),
    compose("shape-reorder", 12, "shape S{int y;int z;int x;} P Make(S s){return P(s.x,s.y,s.z);} ",
        p => `Make(${p})`, "x", ...ordinary),
    compose("shape-validator", 9, "shape S{int z;int x;int y;requires Good;} " +
        "bool Good(int z,int x,int y){return x>=0;} P Make(S s){return P(s.x,s.y,s.z);} ",
        p => `Make(${p})`, "x", fault(4, -1), value(0, 0), value(2, 2)),
    program("composition/live-binders", triple + tagged + `
        public int main(int n){
            var result=Pass(U.A(P(n,1/n,14))) switch{
                A(p)=>Pass(U.A(P(p.z,8,p.x))) switch{
                    A(q)=>Recover(P(q.x,1/n,q.z),P(3,2,1)).x+p.z+q.z,
                    B()=>p.y},
                B()=>n};
            return result+n;
        }`, value(17, 0), value(32, 2), value(26, -1)),
    program("composition/tail-transfer", triple + tagged + `
        int Loop(int i,int sum){
            if(i<=0){return sum;}
            return Loop(i-1,Pass(U.A(P(sum+i,1/0,sum))) switch{A(p)=>p.x,B()=>sum});
        }
        public int main(int n){return Loop(n,5);}`, value(5, -1), value(5, 0), value(20, 5)),
    tree("returned", "R8 Pass(R8 v){return v;} ", "Pass(r8)" + deepField, ...ordinary),
    tree("error", "", "Attempt(r8).error", value(2, 0), value(0, -1), value(0, max)),
    tree("payload", "", "Attempt(r8).value" + deepField,
        fault(4, 0), value(-1, -1), value(max, max)),
    tree("recovery", "", "Recover(Require(false,r8),r8)" + deepField,
        fault(2, 0), value(-1, -1), value(max, max))
];
