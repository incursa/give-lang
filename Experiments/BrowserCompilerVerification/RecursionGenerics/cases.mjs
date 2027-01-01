// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// The oracle and each Wasm compiler receive the same unmarked source.
// An astral character and CRLF make byte or code-point offsets observable.
const header = 'namespace Trial; // 📦\r\n';
const dead = 'public int main(){return 7;}';
const app = expr => 'public int main(int n){return ' + expr + ';}';
const overflow = [1, 0], zero = [2, 0], bounds = [3, 0];
const min = -2147483648, max = 2147483647;
export const cases = [];

function run(name, source, ...rows) {
    const inputs = rows.map(([args]) => Array.isArray(args) ? args : [args]);
    const results = rows.map(([, value]) => Array.isArray(value) ? value : [0, value]);
    cases.push({name, source: header + source, inputs, expected: {name, offset: -1, results}});
}

function refuse(name, source, code = 'MS5110') {
    const marked = header + source;
    const offset = marked.indexOf('#');
    if (offset < 0 || offset !== marked.lastIndexOf('#')) throw new Error('One anchor required for ' + name);
    cases.push({name, source: marked.replace('#', ''), inputs: [], expected: {name, offset, code}});
}

const turn = `int Turn(int x, int n, int y) {
    if (n > 0) { return Turn(y, n - 1, x); }
    else { return x; }
}`;
run('tail-swap', turn + app('Turn(7,n,9)'), [-1, 7], [0, 7], [1, 9], [100000, 7], [100001, 9]);
run('tail-sum', `int Total(int left, int paid) {
    if (left <= 0) return paid;
    return Total(left-1, paid+left);
}` + app('Total(n,0)'), [min, 0], [0, 0], [5, 15], [65535, 2147450880], [65536, overflow]);
run('tail-forward-charge', app('Close(n,1000,120/n)') + `
    int Close(int days, int balance, int daily) {
        if (days <= 0) { return balance; }
        return Close(days-1, Charge(balance,daily), daily);
    }
    int Charge(int balance, int daily) {return balance + balance/100 + daily;}`,
    [-1, 1000], [0, 1000], [1, 1130], [3, 1151]);
run('tail-grouped-stride', `int Walk(int i, int end, int total) {
    return if ((i) < (end)) { (Walk(((i) + (2)), end, total + i)) } else { total };
}` + app('Walk(-3,n,0)'), [-4, 0], [-3, 0], [-2, -3], [0, -4], [2, -3], [4, 0]);
run('tail-ascending-overflow', `int End(int i, int last) {
    if (i >= last) return i;
    return End(i+2,last);
}` + app('End(n,2147483647)'), [max, max], [max - 1, overflow], [max - 2, max]);
run('tail-descending-overflow', `int End(int i) {
    if (i > -2147483648) return End(i-3);
    return i;
}` + app('End(n)'), [min, min], [min + 2, overflow], [min + 3, min]);
run('tail-guard', `int Cost(int i, int end, int total) {
    if(i < end && i < 7 && 8 / (7 - i) > 0) return Cost(i+2,end,total+i);
    return total;
}` + app('Cost(1,n,0)'), [0, 0], [1, 0], [4, 4], [max, 9]);
run('tail-guard-fault', `int Meter(int n, int i) {
    if(i >= n || 72 / (2-i) < 0) return 55;
    return Meter(n,i+1);
}` + app('Meter(n,0)'), [0, 55], [2, 55], [3, zero], [4, zero]);
run('tail-lazy-argument', `int Steps(int left, int useful, int ignored) {
    if (left <= 0) return useful;
    return Steps(left-1, useful+1, 1/(left-left));
}` + app('Steps(n,7,1/(n-n))'), [0, 7], [1, 8], [20, 27]);
run('tail-fault-order', `int Last(int cursor, int end) {
    if(cursor >= end) return 42;
    return Last(cursor+1,end);
}` + app('Last(1/(n-n),2147483647+n)'), [1, zero], [2, zero]);
run('tail-bool', `bool Toggle(int n, bool state) {
    if(n <= 0) return state;
    return Toggle(n-1,!state);
}` + app('if(Toggle(n,false)){8}else{9}'), [-1, 9], [0, 9], [1, 8], [4, 9]);
run('tail-text', `string Swap(int n, string a, string b) {
    if (n <= 0) return a;
    return Swap(n-1,b,a);
}` + app('Length(Swap(n,"𐐀","abx"))'), [0, 2], [1, 3], [2, 2]);

const even = 'int Even(int n){if(n<=0){return 1;}return Odd(n-1);}';
const odd = 'int Odd(int n){if(n<=0){return 0;}return Even(n-1);}';
refuse('mutual-first', even + odd.replace('Even(', '#Even(') + app('Even(n)'));
refuse('mutual-caller', app('Even(n)') + even + odd.replace('Even(', '#Even('));
refuse('mutual-dead', odd + even.replace('Odd(', '#Odd(') + dead);
refuse('mutual-cycle', 'int A(int n){return B(n);}int B(int n){return C(n);}int C(int n){return #A(n);}' + dead);
refuse('recursive-product', 'int F(int n){if(n<=0)return 1;return n*#F(n-1);}' + app('F(n)'));
refuse('recursive-nested', 'int F(int n){return #F(F(n-1));}' + dead);
refuse('recursive-double', 'int F(int n){if(n<=0)return 1;return #F(n-1)+F(n-2);}' + dead);
refuse('recursive-unbounded', 'int F(int n){return #F(n-1);}' + dead);
refuse('recursive-arity', 'int F(int n){if(n<=0)return 1;return #F(n-1,2);}' + dead, 'MS5107');
refuse('recursive-comma', 'int F(int n){if(n<=0)return 1;return F(n-1,#);}' + dead, 'MS2005');
refuse('recursive-type', 'bool F(int n,bool x){if(n<=0)return x;return #F(n-1,n);}' + dead);
for (const [name, body] of [
    ['fixed', 'if(n<=0)return x;return #F(n,x+1);'],
    ['away', 'if(n<=0)return x;return #F(n+1,x);'],
    ['zero', 'if(n<=0)return x;return #F(n-0,x);'],
    ['variable', 'if(n<=0)return x;return #F(n-x,x);'],
    ['moving-limit', 'if(n<=x)return x;return #F(n-1,x-1);'],
    ['disjunction', 'if(n>0 || x>0)return #F(n-1,x);return x;'],
    ['late-bound', 'if(x>0 && n>0)return #F(n-1,x);return x;'],
    ['grouped-non-tail', 'return (if(n<=0){1}else{1+#F(n-1,x)});']
]) refuse('recursive-' + name, 'int F(int n,int x){' + body + '}' + app('F(n,2)'));

const identity = 'private T Id<T>(T x){return x;}';
const relay = 'private U Relay<U>(U item){return Id<U>(item);}';
const pick = 'private T Pick<T>(bool test,T a,T b){if(test)return a;return b;}';
const pair = 'private B Last<A,B>(A x,B y){return y;}';
const box = 'record Box{int x;int ignored;}';
run('generic-identity', identity + app('Id(n)+Id<int>(2)'), [-2, 0], [0, 2], [max, overflow]);
run('generic-scalars', identity + app('if(Id(n>1)){(int)Id(\'A\')}else{Length(Id("🎸"))}'),
    [0, 2], [2, 65]);
run('generic-product', box + identity + app('Id(Box(n,1/0)).x'), [min, min], [0, 0], [max, max]);
run('generic-forward', app('Id((Relay(n)))') + relay + identity, [-3, -3], [12, 12]);
run('generic-select', pick + app('Pick(n>0,n,12/n)'), [-3, -4], [0, zero], [1, 1]);
run('generic-branch-product', pick + box + app('Pick(n>0,Box(n,1/0),Box(2,1/0)).x'),
    [4, 4], [0, 2]);
run('generic-tail-call', identity +
    'int F(int n,int x){if(n<=0)return Id(x);return F(n-1,Id<int>(x+n));}' + app('F(n,2)'),
    [0, 2], [3, 8], [65536, overflow]);
run('generic-pair', pair + app('Last<bool,int>(true,n)+Last(false,n)'), [-1, -2], [0, 0], [max, overflow]);
run('generic-pair-nested', pair + app('Last(n>1,Last(n,n))'), [0, 0], [3, 3]);
run('generic-local', 'private T Pass<T>(T x){T a=x;return a;}' + app('Pass(n)'), [-1, -1], [3, 3]);
run('generic-loop', `private T SwapIn<T>(T x,T y,int n) {
    var item=x;
    for(var i=0;i<n;i++){item=y;}
    return item;
}` + app('SwapIn(7,10/n,n)'), [0, 7], [2, 5]);
run('generic-dormant', identity + dead, [[], 7]);
refuse('generic-public', 'public T #Id<T>(T x){return x;}' + dead, 'GV2085');
refuse('generic-no-input', 'private T #Id<T>(bool x){return x;}' + dead, 'GV2085');
refuse('generic-duplicate', identity + identity.replace('Id', '#Id') + dead, 'GV2085');
refuse('generic-open-add', 'private T Id<T>(T x){return #x+1;}' + app('Id(n)'), 'GV2082');
refuse('generic-open-field', 'private T Id<T>(T x){return x.#value;}' + dead, 'GV2082');
refuse('generic-open-test', 'private T Id<T>(T x){return if(#x){x}else{x};}' + dead, 'GV2082');
refuse('generic-open-name', 'private T Id<T>(T x){return #unknown;}' + dead, 'GV2082');
refuse('generic-open-result', 'private T Id<T>(T x,bool b){return #b;}' + dead, 'GV2082');
refuse('generic-self', 'private T Id<T>(T x){return #Id<T>(x);}' + dead, 'GV2083');
refuse('generic-mutual', 'private T Id<T>(T x){return Relay<T>(x);}' + relay.replace('Id<', '#Id<') + dead, 'GV2083');
run('generic-open-implicit', identity + relay.replace('Id<U>', 'Id') + dead, [[], 7]);
run('generic-inferred-forward', identity + relay.replace('Id<U>', 'Id') + app('Relay(n)'), [-1, -1], [42, 42]);
run('recursive-grouped-choice', 'int F(int n,int x){return (if(n<=0){1}else{F(n-1,x)});}' + app('F(n,2)'),
    [0, 1], [100000, 1]);
refuse('generic-open-fixed', identity + relay.replace('Id<U>', '#Id<int>') + dead, 'GV2082');
refuse('generic-missing', identity + app('#Id()'), 'GV2084');
refuse('generic-arity', identity + app('#Id<int>(n,n)'), 'MS5107');
refuse('generic-type-arity', identity + app('Id<#int,bool>(n)'), 'GV2084');
refuse('generic-unknown-type', identity + app('Id<#Unknown>(n)'), 'GV2084');
refuse('generic-wrong-argument', identity + app('Id<int>(#false)'), 'MS5108');
refuse('generic-repeated-type', pick + app('#Pick(n>0,n,false)'), 'GV2084');
refuse('generic-nominal', box + 'record Other{int x;int ignored;}' + pick +
    app('#Pick(n>0,Box(n,n),Other(n,n)).x'), 'GV2084');
refuse('generic-explicit-mismatch', pick + app('Pick<int>(n>0,n,#false)'), 'MS5108');

const same = 'private bool Same<T>(T a,T b){return a==b;}';
const different = 'private bool Diff<U>(U a,U b){return !Same<U>(a,b);}';
const convert = 'private int Ord<K,V>(K k,V v){return (int)v;}';
const key = 'record Key{int code;equality(code);ordinal(code);}';
const token = 'record Token{string label;equality(label);}';
run('generic-equality-scalars', same + app(
    'if(Same(n>0,true) && Same("🎸","🎸") && Same<char>(\'A\',\'A\')){1}else{0}'), [-1, 0], [1, 1]);
run('generic-equality-predicate', different + same + app('if(Diff(n,2)){12}else{3}'),
    [-1, 12], [2, 3]);
run('generic-equality-lazy', same + app('if(n<0 || Same(12/n,4)){8}else{9}'),
    [-1, 8], [0, zero], [3, 8], [4, 9]);
run('generic-equality-product', key + same + different + app('if(Diff(Key(n),Key(2))){5}else{7}'),
    [0, 5], [2, 7]);
run('generic-equality-string-key', same + token +
    app('if(Same(Token("𐐀"),Token(if(n>1){"a"}else{"𐐀"}))){9}else{0}'), [1, 9], [2, 0]);
run('generic-equality-open-selection',
    'private T Pick<T>(T x,T y,T z){return if(x!=y){z}else{y};}' + app('Pick(n,1,9/n)'),
    [0, zero], [1, 1], [3, 3]);
run('generic-pair-conversion', convert + key + app('Ord(false,Key(n))+Ord<int,char>(1,\'A\')'),
    [-1, 64], [max, overflow]);
run('generic-pair-both-slots',
    'private int SumOf<A,B>(A a,B b){return (int)a+(int)b;}' + app('SumOf(\'B\',n)'),
    [-1, 65], [0, 66], [max, overflow]);
run('generic-pair-short-circuit',
    'private bool Test<A,B>(A a,B b){return a==a && (int)b%2==0;}' + app('if(Test(n>0,n)){7}else{2}'),
    [-1, 2], [0, 7], [1, 2], [2, 7]);
run('generic-local-logic', 'private T Test<T>(T a,int n){var b=a; if(n>0 && n<4){b=a;} return b;}' +
    app('Test(n,2)'), [-5, -5], [7, 7]);
refuse('generic-predicate-no-comparison', 'private bool #Test<T>(T a){return true;}' + dead, 'GV2085');
refuse('generic-unkeyed', same + box + app('if(#Same(Box(n,n),Box(n,n))){1}else{2}'), 'GV2089');
refuse('generic-unkeyed-forward', different + same + box +
    app('if(Diff<#Box>(Box(n,n),Box(n,n))){1}else{2}'), 'GV2089');
refuse('generic-no-ordinal', token + convert + app('#Ord(1,Token("x"))'), 'GV2091');
refuse('generic-nonnumeric', convert + app('#Ord(n,true)'), 'GV2091');
refuse('generic-wrong-key', 'record Bad{int x;equality(#y);}' + same + dead, 'GV2131');
refuse('generic-key-extra-field', 'record Bad{int x;equality(#x);int y;}' + same + dead, 'GV2131');
refuse('generic-ordinal-only', 'record Bad{int x;ordinal(#x);}' + convert + dead, 'GV2132');
refuse('generic-ordinal-on-bool', 'record Bad{bool x;equality(x);ordinal(#x);}' + convert + dead, 'GV2132');
refuse('generic-duplicate-type', 'private T Test<#T,T>(T x){return x;}' + dead, 'GV2085');
refuse('generic-parameter-shadow', identity + 'private T Test<T>(T #Id){return Id;}' + dead, 'GV2085');
refuse('generic-open-unknown', 'private T Test<T>(T x,#Missing y){return x;}' + dead, 'GV2085');
refuse('generic-open-equality', 'private bool Test<T>(T a){return #a==1;}' + dead, 'GV2082');
refuse('generic-pair-equality', 'private bool Test<T,U>(T a,U b){return #a==b;}' + dead, 'GV2082');
refuse('generic-open-choice', 'private T Test<T>(T a,bool b){return if(b){a}else{#1};}' + dead, 'GV2082');
refuse('generic-open-guard', 'private T Test<T>(T a,bool b){if(b)return a;return #1;}' + dead, 'GV2082');
refuse('generic-open-else', 'private T Test<T>(T a,bool b){if(b){return a;}else{return #1;}}' + dead, 'GV2082');
refuse('generic-open-assign', 'private T Test<T>(T a){var x=a;x=#1;return x;}' + dead, 'GV2082');
run('generic-open-logical', 'private T Test<T>(T a,int n){if(n>0 && n<4)return a; return a;}' + dead, [[], 7]);
run('generic-open-arithmetic', 'private T Test<T>(T a,int n){var x=n*2;return a;}' + dead, [[], 7]);

const cell = 'record Cell<T>{T item;}';
const entry = 'record Entry<K,V>{K key;V payload;}';
run('generic-nested-applications', cell + identity +
    app('Id<Cell<Cell<int>>>(Cell<Cell<int>>(Cell<int>(n))).item.item'), [min, min], [2, 2]);
run('generic-pair-record-result', cell + entry + pair +
    app('Last(false,Entry<int,Cell<int>>(1/0,Cell<int>(n))).payload.item'), [0, 0], [max, max]);
run('generic-repeated-specialization', cell + relay + identity +
    app('Relay(Cell<int>(n)).item+Relay<Cell<int>>(Cell<int>(2)).item+Id(n)'), [0, 2], [2, 6], [max, overflow]);
run('generic-pair-forward', 'private V Forward<K,V>(K k,V v){return Last<K,V>(k,v);}' + pair +
    app('Forward(1/0,n)'), [-1, -1], [5, 5]);
run('generic-pair-select-first', 'private K First<K,V>(K k,V v){return k;}' + entry +
    app('First(Entry<int,bool>(n,false),1/0).key'), [min, min], [max, max]);
refuse('generic-applied-mismatch', cell + pick +
    app('#Pick(n>0,Cell<int>(n),Cell<bool>(true)).item'), 'GV2084');
refuse('generic-pair-unbound', 'private A First<A,B>(A a){return a;}' + app('#First(n)'), 'GV2084');
refuse('generic-open-pair-wrong-order', pair +
    'private V Forward<K,V>(K k,V v){return #Last<V,K>(v,k);}' + dead, 'GV2082');

const contract = [4, 0];
const keep = 'private V Keep<K,V>(bool ok,K k,V v){return Require(ok,v);}';
const either = 'private B Either<A,B>(bool ok,A k,B v){return Keep<A,B>(ok,k,v);}';
run('generic-require-order', keep + app('Keep(2/n>0,1/0,n+2147483647)'),
    [-1, contract], [0, zero], [1, overflow], [3, contract]);
run('generic-require-forward', keep + either + app('Either(n>0,1/0,12/n)'),
    [0, contract], [2, 6], [-2, contract]);
run('generic-require-attempt', keep + app('Attempt(Keep(n>0,1/0,12/n)).error'),
    [-1, 4], [0, 4], [2, 0]);
run('generic-require-recover', keep + app('Recover(Keep(n>0,0,12/n),88)'),
    [-1, 88], [0, 88], [3, 4]);
run('generic-demanded-value', identity + app('Id(Require(n>0,12/n))'), [0, contract], [3, 4]);
run('generic-captured-fault', identity + app('Attempt(Id(12/n)).error'), [0, 2], [1, 0]);
run('generic-fixed-predicate', pair + 'private T Test<T>(T x){return Last<bool,T>(true,x);}' +
    app('Test(n)'), [-2, -2], [max, max]);
run('generic-fixed-string', pair + 'private T Test<T>(T x){return Last<string,T>("tag",x);}' +
    app('Test(n)'), [0, 0], [min, min]);
run('generic-fixed-same', keep + 'private T Test<T>(T x){return Keep<int,T>(true,1,x);}' +
    app('Test(n)'), [-2, -2], [max, max]);
run('generic-fixed-cast', convert + 'private T Test<T>(T x){var code=Ord<bool,T>(true,x);return x;}' +
    app('Test(n)'), [-2, -2], [0, 0]);
refuse('generic-require-record', keep + box + app('#Keep(n>0,1,Box(n,n)).x'), 'GV2084');
refuse('generic-require-explicit-record', keep + box + app('Keep<#int,Box>(n>0,1,Box(n,n)).x'), 'GV2084');
refuse('generic-require-record-forward', keep + either + box + app('#Either(n>0,1,Box(n,n)).x'), 'GV2084');
refuse('generic-require-test', 'private V Test<K,V>(K k,V v){return Require(#k,v);}' + dead, 'GV2082');
refuse('generic-require-unary', 'private T Test<T>(T v,bool ok){return #Require(ok,v);}' + dead, 'GV2082');
refuse('generic-fixed-duplicated', pair + 'private T Test<T>(T x){return #Last<T,T>(x,x);}' + dead, 'GV2082');
refuse('generic-fixed-blocked', convert +
    'private T Test<T>(T x){var code=Ord<#T,bool>(x,true);return x;}' + dead, 'GV2091');
refuse('generic-fixed-forwarded', convert +
    'private T Test<T>(T x){var code=Ord<bool,T>(true,x);return x;}' +
    app('if(#Test(n>0)){n}else{4}'), 'GV2091');
refuse('generic-option-input', identity + app('#Id(Optional(n>0,n)).value'), 'GV2084');
refuse('generic-result-input', identity + app('#Id(Attempt(n)).ok'), 'GV2084');
refuse('generic-option-type', identity + app('Id<#IntOption>(Optional(n>0,n)).value'), 'GV2084');
refuse('generic-result-type', identity + app('Id<#IntResult>(Attempt(n)).ok'), 'GV2084');

const pack = 'private Cell<T> Pack<T>(T x){return Cell<T>(x);}';
const get = 'private T Get<T>(Cell<T> value){return value.item;}';
const load = 'private T Load<T>(T x){return Get<T>(Pack<T>(x));}';
const make = 'private Entry<K,V> Pair<K,V>(K k,V v){return Entry<K,V>(k,v);}';
const read = 'private V Read<K,V>(Entry<K,V> data){return data.payload;}';
const flagged = 'record Flag<T>{T item;bool ok;}';
const slots = `record Slots<T>{T first;T second;}
    private T At<T>(Slots<T> items,int i,T fallback){
        return if(i==0){items.first}else{if(i==1){items.second}else{fallback}};
    }
    private Slots<T> With<T>(Slots<T> items,int i,T value){
        return Slots<T>(if(i==0){value}else{items.first},if(i==1){value}else{items.second});
    }`;

run('open-product-result', app('Get(Pack(n))') + get + pack + cell, [min, min], [max, max]);
run('open-product-multiple', cell + pack + get +
    app('if(Get(Pack(n>0))){Get<int>(Pack(n))}else{Length(Get(Pack("🎸")))}'), [0, 2], [3, 3]);
run('open-product-forward', cell + load + get + pack + box +
    app('Load(Box(n,1/0)).x'), [-8, -8], [0, 0]);
run('open-product-reuse', cell + get + pack +
    app('Get(Pack(n))+Get(Cell<int>(4))+Pack<int>(2).item'), [-2, 4], [max, overflow]);
run('open-product-local', cell + pack +
    'private T Unwrap<T>(T x){var c=Pack<T>(x);return c.item;}' + app('Unwrap(n)'), [0, 0], [9, 9]);
run('open-product-conditional', cell + get + pack +
    'private Cell<T> Choose<T>(Cell<T> x,Cell<T> y,bool b){if(b)return x;return y;}' +
    app('Get(Choose(Pack(n),Pack(1/n),n>0))'), [-3, 0], [0, zero], [6, 6]);
run('open-product-tail', cell + pack + get +
    'int Walk(int x,int i){if(i<=0)return x;return Walk(Get(Pack(x+1)),i-1);}' +
    app('Walk(n,3)'), [min, min + 3], [3, 6], [max, overflow]);
run('open-product-attempt', cell + pack + box + app('Attempt(Pack(Box(n,1/0))).error'), [1, 2]);
run('open-product-recover', cell + pack + app('Recover(Pack(10/n),Pack(n)).item'), [0, 0], [2, 5]);
run('open-product-pair', entry + make + read + app('Read(Pair(1/0,n))'), [1, 1], [max, max]);
run('open-product-pair-both', entry + make + read + box +
    app('Read(Pair(Box(1/0,n),Box(n,1/0))).x'), [-1, -1], [max, max]);
run('open-product-pair-forward', entry + make + read +
    'private V ById<V>(Entry<int,V> x){return Read<int,V>(x);}' +
    app('ById(Pair(1,12/n))'), [-2, -6], [0, zero], [4, 3]);
run('open-product-fixed-key', entry +
    'private Entry<string,T> Tag<T>(T x){return Entry<string,T>("id",x);}' +
    app('Tag(n).payload+Length(Tag(1/0).key)'), [-2, 0], [5, 7]);
run('open-product-fixed-value', entry + make +
    'private K Key<K>(Entry<K,int> data){return data.key;}' +
    app('Key(Pair(n,1/0))'), [min, min], [0, 0]);
run('open-product-flag-output', flagged +
    'private Flag<T> Good<T>(T x){return Flag<T>(x,true);}' +
    app('if(Good(n).ok){Good(n).item}else{5}'), [-2, -2], [2, 2]);
run('open-product-flag-input', flagged +
    'private T Value<T>(Flag<T> x,T y){return if(!x.ok){y}else{x.item};}' +
    app('Value(Flag<int>(12/n,n>0),7)'), [0, 7], [4, 3]);
run('open-product-metadata', 'record Counted<T>{T item;int count;}' +
    'private int Size<T>(Counted<T> x){return x.count;}' + app('Size(Counted<int>(1/0,n))'), [4, 4]);
run('open-product-update', slots + app('At(With(Slots<int>(n,9),n,12),1,1/0)'), [0, 9], [1, 12], [2, 9]);
run('open-product-element-equality', cell +
    'private T Test<T>(Cell<T> x,T fallback){return if(x.item==fallback){x.item}else{fallback};}' +
    app('Test(Cell<int>(1),n)'), [1, 1], [8, 8]);

// Binding a type variable to an entire application needs a declared layout.
// Matching its argument through Cell<T> needs only the component type.
run('open-product-explicit-outer', cell + pack +
    app('Pack<Cell<int>>(Pack(n)).item.item'), [min, min], [6, 6]);
run('open-product-later-witness', cell + pack +
    app('Pack(Pack(n)).item.item+Cell<Cell<int>>(Cell<int>(1)).item.item'), [5, 6], [max, overflow]);
run('open-product-forward-witness', cell + pack + get + load +
    app('Pack(Cell<int>(n)).item.item+Load<Cell<int>>(Cell<int>(2)).item'), [1, 3], [max, overflow]);
run('open-product-declared-evidence', cell + pack + identity +
    app('Id(Pack(n)).item+Cell<int>(1).item'), [min, min + 1], [0, 1]);
run('open-product-no-evidence', cell + pack + identity + app('Id(Pack(n)).item'), [-2, -2], [42, 42]);
run('open-product-no-layout', cell + pack + app('Pack(Cell<int>(n)).item.item'), [-2, -2], [42, 42]);
run('open-product-no-layout-local', cell + pack +
    'public int main(int n){var x=Cell<int>(n);return Pack(x).item.item;}', [-2, -2], [42, 42]);
run('open-product-no-layout-forward', cell + pack + get + load +
    app('Load(Cell<int>(n)).item'), [-2, -2], [42, 42]);
run('open-product-no-layout-pair', cell + entry + make +
    app('Pair(true,Cell<int>(n)).payload.item'), [-2, -2], [42, 42]);
refuse('open-product-conflict', slots + app('#At(With(Slots<int>(1,n),0,3),n,true)'), 'GV2084');
refuse('open-product-wrong-origin', cell + get + 'record Other<T>{T item;}' +
    app('#Get(Other<int>(n))'), 'GV2084');
refuse('open-product-wrong-explicit', cell + get + app('Get<int>(#Cell<bool>(true))'), 'MS3058');
refuse('open-product-fixed-mismatch', entry +
    'private T ById<T>(Entry<bool,T> data){return data.payload;}' +
    app('#ById(Entry<int,int>(1,n))'), 'GV2084');
refuse('open-product-reordered', entry +
    'private V Read<K,V>(#Entry<V,K> data){return data.key;}' + dead, 'GV2085');
refuse('open-product-frozen-input', cell +
    'private T Bad<T>(#Cell<int> x,T y){return y;}' + dead, 'GV2085');
refuse('open-product-no-metadata', cell +
    'private int #Size<T>(Cell<T> x){return 0;}' + dead, 'GV2085');
refuse('open-product-absent-field', cell +
    'private T Bad<T>(Cell<T> x){return x.#nope;}' + dead, 'GV2082');
refuse('open-product-concrete-initializer', cell +
    'private Cell<T> Bad<T>(T x){return Cell<T>(#1);}' + dead, 'GV2082');
refuse('open-product-untyped-call', cell +
    'private Cell<T> Bad<T>(T x){return #Cell(x);}' + dead, 'GV2082');
refuse('open-product-cycle', cell +
    'private Cell<T> Recur<T>(Cell<T> x){return #Recur<T>(Cell<T>(x.item));}' + dead, 'GV2083');
refuse('open-product-whole-equality', entry +
    'private bool Same<K,V>(Entry<K,V> a,Entry<K,V> b){return #a==b;}' + dead, 'GV2082');

const body = statements => 'public int main(int n){' + statements + '}';
run('typed-applied-local', cell + pack + get +
    body('Cell<int> y=Pack(n);return Get(y);'), [min, min], [max, max]);
run('typed-applied-update', cell + pack + get +
    body('Cell<int> y=Cell<int>(1/0);y=Pack(n);return Get(y);'), [-9, -9], [0, 0]);
run('typed-applied-nested', cell + pack +
    body('Cell<Cell<int>> y=Pack(Pack(n));return y.item.item;'), [min, min], [2, 2]);
run('typed-applied-triple', cell +
    body('Cell<Cell<Cell<int>>> y=Cell<Cell<Cell<int>>>(Cell<Cell<int>>(Cell<int>(n)));return y.item.item.item;'),
    [0, 0], [max, max]);
run('typed-applied-loop', cell + pack + get +
    body('Cell<int> y=Pack(n);for(var i=0;i<n;i++){y=Pack(y.item+i);}return Get(y);'),
    [0, 0], [3, 6], [4, 10]);
run('typed-applied-branch', cell + pack + get +
    body('Cell<int> y=Pack(n);{Cell<bool> z=Pack(n>0);if(z.item){y=Pack(7);}}return Get(y);'),
    [-1, -1], [3, 7]);
run('typed-applied-shift', cell + pack + get +
    body('Cell<int> y=Pack(n>>1);return if(n<4 && n>1){Get(y)}else{0};'), [0, 0], [3, 1], [4, 0]);
run('typed-applied-pair', entry + make + read +
    body('Entry<bool,int> y=Pair(n>0,n);return Read(y);'), [-3, -3], [5, 5]);
run('typed-applied-private', cell + pack + get + box +
    body('Cell<Box> y=Pack(Box(n,1/0));return Get(y).x;'), [min, min], [7, 7]);
run('typed-open-local', cell + pack + get +
    'private T Echo<T>(T x){Cell<T> y=Pack<T>(x);return Get<T>(y);}' + app('Echo(n)'), [0, 0], [7, 7]);
run('typed-open-assign', cell + pack +
    'private T Echo<T>(T x){Cell<T> y=Cell<T>(x);y=Pack<T>(x);return y.item;}' +
    app('Echo(n)'), [1, 1], [max, max]);
run('typed-open-pair', entry + make + read +
    'private V Echo<K,V>(K k,V v){Entry<K,V> x=Pair<K,V>(k,v);return Read<K,V>(x);}' +
    app('Echo(1/0,n)'), [-1, -1], [3, 3]);
refuse('typed-applied-wrong-argument', cell + pack +
    body('Cell<int> y=#Pack(n>0);return y.item;'), 'MS3058');
refuse('typed-applied-wrong-storage', cell + body('Cell<int> y=#n;return y.item;'), 'MS5109');
refuse('typed-applied-assignment', cell + pack +
    body('Cell<int> y=Cell<int>(n);y=#Pack(n>0);return 1;'), 'MS3058');
refuse('typed-applied-duplicate', cell + pack +
    body('Cell<int> y=Cell<int>(n);Cell<int> #y=Pack(n);return y.item;'), 'MS5104');
refuse('typed-applied-shadow', cell + body('Cell<int> #n=Cell<int>(n);return 1;'), 'MS5104');
refuse('typed-applied-callee', cell + pack + body('Cell<bool> #Pack=Cell<bool>(true);return n;'), 'MS5104');
refuse('typed-applied-unknown', cell + body('#Cell<Unknown> y=Cell<int>(n);return n;'), 'GV2084');
refuse('typed-applied-nested-unknown', cell + body('#Cell<Cell<Missing>> y=Cell<int>(n);return n;'), 'GV2084');
refuse('typed-applied-arity', cell + body('#Cell<bool,int> y=Cell<int>(n);return n;'), 'GV2084');
refuse('typed-applied-unknown-parameter', cell +
    'private int Use(#Cell<Missing> y){return 5;}' + dead, 'GV2084');
refuse('typed-applied-unknown-field', cell + 'record Page{#Cell<Missing> y;}' + dead, 'GV2084');
refuse('typed-applied-unknown-constructor', entry +
    app('Entry<#int,Missing>(1,n).payload'), 'GV2084');
refuse('typed-applied-function-conflict', cell +
    'private int Foo(Cell<int> #Foo){return Foo.item;}' + dead, 'MS5104');
refuse('typed-open-conflict', cell +
    'private T Foo<T>(Cell<T> #T){return T.item;}' + dead, 'GV2085');
refuse('typed-open-local-hidden', cell + pack +
    'private T Foo<T>(T x){Cell<T> #x=Pack<T>(x);return x.item;}' + dead, 'GV2082');
refuse('typed-open-local-wrong', cell +
    'private T Foo<T>(T x){#Cell<T> y=x;return x;}' + dead, 'GV2082');
refuse('typed-open-local-frozen', cell +
    'private T Foo<T>(T x){#Cell<int> y=Cell<T>(x);return x;}' + dead, 'GV2085');
refuse('typed-open-missing', cell +
    'private Cell<T> Foo<T>(T x){return #Cell<Missing>(x);}' + dead, 'GV2082');
refuse('typed-open-comparison', 'private T Foo<T>(T x){return Missing<T#>(x);}' + dead, 'MS2001');
refuse('typed-plain-comparison', 'int Plain(int n){return n;}' + app('Plain<int#>(n)'), 'MS2001');
