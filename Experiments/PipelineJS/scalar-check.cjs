// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
const assert = require("node:assert/strict");
require("./scalar.js");

function graph(activities, result = activities.length) {
    const steps = activities.map((a, i) => ({
        activity: { id: i + 1, effect: "pure", resource: null, guards: [], after: [], ...a },
        previous: null
    }));
    const plan = { steps, roots: [result], result };
    return { schema: "give.scalar.v1", body: { schema: "monad.computation.v1", exports: [{ name: "main", plan }] } };
}
const op = (name, type, ...inputs) => ({
    name, type, inputs, form: name === "Select" ? "select" : "apply", literal: null
});
const param = type => ({ name: "Parameter", type, inputs: [], form: "argument", literal: 0 });
const c = literal => ({ name: "Const", type: "int", inputs: [], form: "constant", literal });
const read = doc => GiveScalar.read(Buffer.from(JSON.stringify(doc)));
const run = (activities, result) => read(graph(activities, result));

for (const [type, bits] of [["int", 32n], ["long", 64n]]) {
    const min = -(1n << (bits - 1n)), max = ~min;
    function binary(name, right) {
        const rhs = type === "int" ? [c(right)] : [c(right), op("Widen", "long", 2)];
        return run([param(type), ...rhs, op(name, name === "Less" ? "int" : type, 1, 1 + rhs.length)]);
    }
    const add = binary("Add", 1);
    assert.equal(add(max - 1n), max);
    assert.throws(() => add(max), /overflow/);
    assert.equal(add(min), min + 1n);
    assert.throws(() => binary("Sub", 1)(min), /overflow/);
    assert.throws(() => binary("Mul", -1)(min), /overflow/);
    assert.equal(binary("Mul", 2)(min / 2n), min);
    assert.throws(() => binary("Div", -1)(min), /overflow/);
    assert.equal(binary("Mod", -1)(min), 0n);
    assert.equal(binary("Div", 3)(-11n), -3n);
    assert.equal(binary("Mod", 3)(-11n), -2n);
    assert.equal(binary("Less", -1)(min), 1n);
    assert.equal(binary("Less", -1)(-1n), 0n);
    for (const name of ["Div", "Mod"]) assert.throws(() => binary(name, 0)(0n), /by zero/);
    const shift = (name, n) => run([param(type), c(n), op(name, type, 1, 2)]);
    for (const name of ["Shl", "Shr", "Ushr"]) {
        for (const n of [-1, Number(bits), 2147483647])
            assert.throws(() => shift(name, n)(-1n), /Shift count/);
        assert.equal(shift(name, 0)(min), min);
    }
    assert.equal(shift("Shl", Number(bits - 1n))(1n), min);
    assert.equal(shift("Shl", 1)(min), 0n);
    assert.equal(shift("Shr", 1)(min), min / 2n);
    assert.equal(shift("Ushr", 1)(min), -min / 2n);
    assert.equal(shift("Ushr", 1)(-1n), max);
    assert.equal(binary("BitAnd", 255)(-1n), 255n);
    assert.equal(binary("BitOr", 1)(min), min + 1n);
    assert.equal(binary("BitXor", -1)(min), max);
    const unused = run([param(type), c(1)]);
    for (const bad of [undefined, 1, "1", null, true]) assert.throws(() => unused(bad), TypeError);
    assert.throws(() => unused(1n, 2n), TypeError);
    for (const bad of [min - 1n, max + 1n]) assert.throws(() => unused(bad), /overflow at slot 1/);
}

const words = (hi, lo) => run([c(hi), c(lo), op("Const64", "long", 1, 2)])();
assert.equal(words(-2147483648, 0), -(1n << 63n));
assert.equal(words(2147483647, -1), (1n << 63n) - 1n);
assert.equal(words(0, -1), 4294967295n);
assert.equal(words(-1, -1), -1n);
const narrow = run([param("long"), op("Narrow", "int", 1)]);
assert.equal(narrow(-2147483648n), -2147483648n);
assert.throws(() => narrow(2147483648n), /overflow/);
const truth = run([param("long"), op("Nonzero", "int", 1)]);
assert.equal(truth(0n), 0n);
assert.equal(truth(-1n << 60n), 1n);
assert.throws(() => run([c(1)])(1n), TypeError);
const convert = run([param("int"), op("Widen", "long", 1), op("Add", "long", 2, 2),
    op("Narrow", "int", 3)]);
assert.equal(convert(-1073741824n), -2147483648n);
assert.throws(() => convert(1073741824n), /overflow at slot 4/);
const longChoice = run([param("long"), op("Nonzero", "int", 1),
    { ...op("Copy", "long", 1), guards: [2] },
    { ...op("Div", "long", 1, 1), guards: [-2] }, op("Select", "long", 2, 3, 4)]);
assert.equal(longChoice(9007199254740993n), 9007199254740993n);
assert.throws(() => longChoice(0n), /by zero at slot 4/);

// The graph has a failing, unguarded division. Only a selected arm or an
// explicit serial predecessor should force it. Losing guards precede after.
const base = [param("int"), c(0), c(7), op("Div", "int", 3, 2)];
const choose = run([...base, op("Select", "int", 1, 3, 4)]);
assert.equal(choose(-1n), 7n);
assert.throws(() => choose(0n), /by zero at slot 4/);
assert.equal(choose(1n), 7n);
const guarded = [...base, { ...c(9), guards: [-1], after: [4] }];
const serial = run([...guarded, { ...op("Copy", "int", 3), after: [5] }]);
assert.equal(serial(1n), 7n);
assert.throws(() => serial(0n), /by zero at slot 4/);
const nested = run([...base, { ...c(1), guards: [1] }, { ...c(9), guards: [1, 5] },
    { ...op("Select", "int", 5, 6, 4), guards: [1] }, op("Select", "int", 1, 7, 3)]);
assert.equal(nested(0n), 7n);
assert.equal(nested(2n), 9n);
// With input zero, the first guard skips the slot before demanding the second predicate.
const outerFirst = run([...base, { ...c(1), guards: [1, 4] }, { ...c(2), after: [5] }]);
assert.equal(outerFirst(0n), 2n);
assert.throws(() => outerFirst(1n), /by zero at slot 4/);
const faults = [...base, c(2147483647), op("Add", "int", 5, 3)];
assert.throws(() => run([...faults, { ...c(0), after: [6, 4] }])(1n), /overflow at slot 6/);
assert.throws(() => run([...faults, { ...c(0), after: [4, 6] }])(1n), /by zero at slot 4/);

// Validate dormant slots and scope, even behind a constant condition.
for (const type of ["str", "strings", "Text", "Lines"])
    assert.throws(() => run([param(type), c(1)]));
const mixed = [c(1), op("Widen", "long", 1)];
for (const bad of [
    op("Add", "long", 1, 2), op("Less", "int", 1, 2), op("Select", "int", 1, 1, 2),
    op("Select", "int", 2, 1, 1), op("Narrow", "int", 1), op("Widen", "long", 2),
    op("Const64", "long", 1, 2), op("Copy", "int", 3), op("Unknown", "int", 1),
    param("int"), { ...c(1), type: "long" }, { ...c(1), guards: [-2] },
    { ...c(1), after: [1, 1] }, { ...c(1), after: [3] }, { ...c(1), guards: [0] },
    { ...c(1), effect: "read" }, { ...c(1), resource: "x" }, { ...c(1), id: 4 }
]) assert.throws(() => run([...mixed, bad], 1));
const scoped = [c(1), { ...c(2), guards: [1] }];
assert.throws(() => run(scoped), /Guarded/);
assert.throws(() => run([{ ...param("int"), literal: 1 }]));
assert.throws(() => run([{ ...param("int"), form: "constant" }]));
assert.throws(() => run([c(0), { ...c(1), guards: Array(257).fill(1) }], 1));
assert.throws(() => run([...scoped, op("Copy", "int", 2)]), /scope/);
assert.throws(() => run([...scoped, op("Select", "int", 1, 1, 2)]), /scope/);
assert.throws(() => run([...scoped, { ...c(3), guards: [2] }], 1), /guard/);

const deep = [c(0)];
for (let i = 1; i < 256; i++) deep.push(op("Add", "int", i, i));
assert.equal(run(deep)(), 0n);
assert.throws(() => run([...deep, c(0)]));
const wire = JSON.stringify(graph([c(7)]));
for (const invalid of [
    wire + "[]", "\uFEFF" + wire, wire.slice(1), wire.replace("give.scalar.v1", "give.scalar.v2"),
    wire.replace("monad.computation.v1", "monad.computation.v2"), wire.replace("main", "other"),
    wire.replace('"body":', '"b\\u006fdy":null,"body":'), wire.replace('"previous":null', '"previous":1'),
    wire.replace('"previous":null', '"previous":null,"extra":null'), wire.replace(',"previous":null', ""),
    wire.replace('"roots":[1]', '"roots":[]'), wire.replace('"roots":[1]', '"roots":[1,1]'),
    ...["7.0", "7e0", "2147483648", "-2147483649"].map(n => wire.replace('"literal":7', '"literal":' + n))
]) assert.throws(() => GiveScalar.read(Buffer.from(invalid)));
assert.throws(() => GiveScalar.read(Buffer.from([0xff])), /UTF-8/);
assert.throws(() => GiveScalar.read(wire));
assert.throws(() => GiveScalar.read(new Uint16Array(1)), /scalar bytes/);
const foreign = require("node:vm").runInNewContext("Uint8Array.from(bytes)", { bytes: Buffer.from(wire) });
assert.equal(GiveScalar.read(foreign)(), 7n);
assert.equal(GiveScalar.read(Buffer.from(wire.padEnd(1 << 20)))(), 7n);
assert.throws(() => GiveScalar.read(Buffer.from(wire.padEnd((1 << 20) + 1))), /1 MiB/);

// Recover catches faults from the attempted value. It cannot bypass its own
// permission predecessors or suppress a second fault in the fallback.
assert.throws(() => run([...base, op("Require", "int", 2, 4)])(0n), /Contract/);
assert.equal(run([...base, op("Require", "int", 2, 4), op("Recover", "int", 5, 3)])(0n), 7n);
assert.equal(run([...base, op("Recover", "int", 3, 4)])(0n), 7n);
assert.equal(run([...base, op("Recover", "int", 4, 3)])(0n), 7n);
assert.equal(run([...faults, op("Recover", "int", 6, 3)])(0n), 7n);
assert.throws(() => run([...faults, op("Recover", "int", 6, 4)])(0n), /by zero/);
assert.throws(() => run([...base, { ...op("Recover", "int", 4, 3), after: [4] }])(0n), /by zero/);
const sharedFailure = [...base];
for (let i = 4; i < 128; i++) sharedFailure.push(op("Recover", "int", i, i));
assert.throws(() => run(sharedFailure)(0n), /by zero/);
for (const bad of [op("Recover", "long", 2, 1), op("Require", "long", 2, 2),
    op("BitAnd", "int", 1, 2), op("Shr", "long", 2, 2), op("Shl", "long", 1, 1)])
    assert.throws(() => run([...mixed, bad], 1));

// Byte arguments are snapshots. A view may be inspected within an invocation,
// and only an explicitly retained copy can leave as the result.
const data = Buffer.from([0, 1, 255]);
const snapshot = run([param("bytes")]);
assert.deepEqual(snapshot(data), Uint8Array.of(0, 1, 255));
assert.throws(() => snapshot([0, 1]), TypeError);
assert.throws(() => snapshot(new Uint8Array((1 << 20) + 1)), /byte limit/);
snapshot(data)[0] = 255;
assert.equal(data[0], 0);
const view = [param("bytes"), c(1), c(2), op("Slice", "view", 1, 2, 3)];
assert.throws(() => run(view), /view cannot escape/);
assert.throws(() => run([param("view"), c(0)]));
assert.equal(run([...view, op("ByteCount", "int", 4)])(data), 2n);
assert.equal(run([...view, op("ByteAt", "int", 4, 2)])(data), 255n);
assert.throws(() => run([...view, op("ByteAt", "int", 4, 3)])(data), /Byte index/);
assert.throws(() => run([...view, op("Retain", "bytes", 4)])(data.subarray(1)), /Slice/);
const first = run([param("bytes"), c(0), op("ByteAt", "int", 1, 2), op("Recover", "int", 3, 2)]);
assert.equal(first(Uint8Array.of(123)), 123n);
assert.equal(first(Uint8Array.of()), 0n);
assert.deepEqual(run([...view, op("Retain", "bytes", 4), op("Byte", "bytes", 2),
    op("ConcatBytes", "bytes", 5, 6)])(data), Uint8Array.of(1, 255, 1));
assert.throws(() => run([c(-1), op("Byte", "bytes", 1)])(), /overflow/);
assert.throws(() => run([param("bytes"), op("ConcatBytes", "bytes", 1, 1)])(new Uint8Array(524289)), /Byte limit/);

function fold(main, ...steps) {
    const doc = graph(main);
    doc.schema = "give.scalar.v2";
    for (const [name, body] of steps)
        doc.body.exports.push({ name, plan: graph(body).body.exports[0].plan });
    return doc;
}
const stepArgs = type => [param(type), { ...param("int"), literal: 1 }];
const plusFive = [...stepArgs("int"), c(5), op("Add", "int", 1, 3)];
const plusIndex = [...stepArgs("int"), op("Add", "int", 1, 2)];
const count = [param("int"), c(0), op("Fold.PlusFive", "int", 1, 2)];
const plus = read(fold(count, ["PlusFive", plusFive]));
assert.equal(plus(100n), 500n);
const invalidCount = [param("int"), c(0), op("Fold.PlusFive", "int", 1, 2), op("Recover", "int", 3, 2)];
assert.equal(read(fold(invalidCount, ["PlusFive", plusFive]))(-1n), 0n);
assert.equal(plus(0n), 0n);
assert.equal(plus(65536n), 327680n);
for (const n of [-1n, 65537n]) assert.throws(() => plus(n), /Fold limit/);
assert.equal(read(fold([...count, op("Fold.Next", "int", 1, 3)],
    ["PlusFive", plusFive], ["Next", plusIndex]))(4n), 26n);
const sumBytes = read(fold([param("bytes"), c(0), op("Widen", "long", 2),
    op("FoldBytes.Sum", "long", 1, 3)], ["Sum", [...stepArgs("long"),
        op("Widen", "long", 2), op("Add", "long", 1, 3)]]));
assert.equal(sumBytes(data), 256n);
assert.equal(sumBytes(require("node:vm").runInNewContext("Uint8Array.of(0, 1, 255)")), 256n);
assert.equal(sumBytes(Buffer.alloc(0)), 0n);
assert.throws(() => sumBytes(Buffer.alloc(65537)), /Fold limit/);
const buildBytes = read(fold([param("bytes"), op("FoldBytes.Append", "bytes", 1, 1)],
    ["Append", [...stepArgs("bytes"), op("Byte", "bytes", 2), op("ConcatBytes", "bytes", 1, 3)]]));
assert.deepEqual(buildBytes(data), Uint8Array.of(0, 1, 255, 0, 1, 255));
const failStep = [...stepArgs("int"), c(0), op("Div", "int", 1, 3)];
const failing = read(fold(count, ["PlusFive", failStep]));
assert.equal(failing(0n), 0n);
assert.throws(() => failing(1n), /by zero/);
const failSeed = read(fold([...base, op("Fold.Step", "int", 1, 4)], ["Step", plusFive]));
assert.throws(() => failSeed(-1n), /Fold limit/);
assert.throws(() => failSeed(0n), /by zero/);
const nearMax = [param("int"), c(2147483642), op("Fold.PlusFive", "int", 1, 2)];
const fallback = read(fold([...nearMax, op("Recover", "int", 3, 1)], ["PlusFive", plusFive]));
assert.equal(fallback(1n), 2147483647n);
assert.equal(fallback(2n), 2n);

for (const body of [plusFive.slice(0, 1), [c(1), c(2)], [...stepArgs("long"), c(2)],
    [...stepArgs("int"), op("Widen", "long", 2)], [...stepArgs("int"), op("Fold.PlusFive", "int", 1, 2)],
    [param("int"), { ...param("long"), literal: 1 }, c(0)], [...stepArgs("int"), c(2), param("int")]])
    assert.throws(() => read(fold(count, ["PlusFive", body])));
for (const bad of [fold(count, ["Other", plusFive]), fold(count, ["PlusFive", plusFive], ["Unused", plusFive]),
    fold(count, ["PlusFive", plusFive], ["PlusFive", plusFive]), fold(count),
    fold([param("bytes"), ...count.slice(1)], ["PlusFive", plusFive]),
    fold([c(0), op("FoldBytes.N", "int", 1, 1)], ["N", plusFive])]) assert.throws(() => read(bad));
const many = n => fold([c(0), ...Array.from({ length: n }, (_, i) => op("Fold.N" + i, "int", 1, 1))],
    ...Array.from({ length: n }, (_, i) => ["N" + i, plusFive]));
assert.equal(read(many(16))(), 0n);
assert.throws(() => read(many(17)));
assert.throws(() => run(count));
for (const name of ["", "main", "A.B", "A".repeat(201), "É", "Next\n"])
    assert.throws(() => read(fold([c(0), op("Fold." + name, "int", 1, 1)], [name, plusFive])));
const badSchema = fold(count, ["PlusFive", plusFive]);
badSchema.schema = "give.scalar.v1";
assert.throws(() => read(badSchema));
const deepStep = stepArgs("int");
while (deepStep.length < 256) deepStep.push(op("Copy", "int", deepStep.length));
const deepMain = [c(2), c(9), op("Fold.Deep", "int", 1, 2)];
while (deepMain.length < 256) deepMain.push(op("Copy", "int", deepMain.length));
assert.equal(read(fold(deepMain, ["Deep", deepStep]))(), 1n);

// Compare the checked and proof-consuming paths, including the demand site of
// faults. Check real comparison counts in a separate JS realm below.
function differential(doc, ...args) {
    const wire = Buffer.from(JSON.stringify(doc));
    const checked = GiveScalar.read(wire, {proof:false});
    const fast = GiveScalar.read(wire);
    function outcome(fn) {
        try { return fn(...args); }
        catch (e) {
            if (!(e instanceof RangeError)) throw e;
            return {fault:e.code, message:e.message};
        }
    }
    const value = outcome(fast);
    assert.deepEqual(value, outcome(checked));
    return value;
}

const hundred = fold([c(100), c(0), op("Fold.Add", "int", 1, 2)], ["Add", plusFive]);
const safe = read(hundred);
assert.equal(safe(), 500n);
assert.deepEqual(safe.checks,[{function:"Add",slot:4,operation:"Add",proven:true}]);
assert.throws(() => { safe.checks[0].proven = false; });
assert.throws(() => read(graph([{...c(0), proven:true}])));
assert.throws(() => GiveScalar.read(Buffer.from(wire),{proof:1}));
const vm = require("node:vm");
const realm = vm.createContext({TextDecoder, bytes:Buffer.from(JSON.stringify(hundred))});
vm.runInContext(require("node:fs").readFileSync(require.resolve("./scalar.js"), "utf8"), realm);
const delta = vm.runInContext(`(() => {
    const reference = GiveScalar.read(bytes, {proof:false}), fast = GiveScalar.read(bytes);
    const convert = BigInt.asIntN;
    let count = 0;
    BigInt.asIntN = (bits, n) => { count++; return convert(bits, n); };
    if (reference() !== 500n) throw Error("bad reference");
    const baseline = count;
    count = 0;
    if (fast() !== 500n) throw Error("bad proof");
    return baseline - count;
})()`, realm);
assert.equal(delta,100);

// The second call shares a step, but either the first or last context can
// invalidate a proof. A later safe iteration cannot erase an earlier failure.
for (const [a,b] of [[0,2147483642],[2147483642,0]]) {
    const shared = fold([c(2), c(a), c(b), op("Fold.X", "int", 1, 2),
        {...op("Fold.X", "int", 1, 3),after:[4]}],["X",plusFive]);
    assert.equal(read(shared).checks[0].proven,false);
    assert.equal(differential(shared).fault,1n);
}
assert.equal(plus.checks[0].proven,true);
const dynamic = fold([param("int"), c(0), op("Fold.X","int",1,2)],["X",plusIndex]);
assert.equal(read(dynamic).checks[0].proven,false);
assert.equal(differential(dynamic,65536n),2147450880n);
const byteTotal = fold([param("bytes"),c(0),op("FoldBytes.Sum","int",1,2)], ["Sum",plusIndex]);
assert.equal(read(byteTotal).checks[0].proven,true);
assert.equal(differential(byteTotal,new Uint8Array(65536).fill(255)),16711680n);
const guardedAdd = graph([param("int"),c(2147483647),op("Less","int",1,2),c(1),
    {...op("Add","int",1,4),guards:[3]},op("Add","int",1,4),op("Select","int",3,5,6)]);
assert.deepEqual(read(guardedAdd).checks.map(a=>a.proven),[true,false]);
assert.equal(differential(guardedAdd,2147483646n),2147483647n);
assert.equal(differential(guardedAdd,2147483647n).fault,1n);
const guardFault = graph([c(1),c(0),op("Div","int",1,2),{...c(1),after:[3]},op("Require","int",4,1)]);
assert.equal(read(guardFault).checks[0].proven,true);
assert.equal(differential(guardFault).fault,2n);

function v3(main, ...steps) {
    const doc = fold(main,...steps);
    doc.schema = "give.scalar.v3";
    return doc;
}
function code(...ops) {
    return v3([...ops,op("FailureCode","int",ops.length)]);
}
assert.equal(differential(code(c(99))),0n);
assert.equal(differential(code(c(2147483647),c(1),op("Add","int",1,2))),1n);
assert.equal(differential(code(c(0),op("Div","int",1,1))),2n);
assert.equal(differential(code(c(32),op("RotateLeft","int",1,1))),3n);
assert.equal(differential(code(c(0),op("Require","int",1,1))),4n);
assert.equal(differential(code(c(7),op("Byte","bytes",1),op("ByteAt","int",2,1))),5n);
assert.equal(differential(v3([c(4),op("ValueOrDefault","int",1)])),4n);
assert.equal(differential(v3([c(0),op("Div","int",1,1),op("ValueOrDefault","int",2)])),0n);
assert.deepEqual(differential(v3([c(-1),op("Byte","bytes",1),op("ValueOrDefault","bytes",2)])),new Uint8Array());
assert.equal(differential(v3([c(0),op("Div","int",1,1),{...op("FailureCode","int",1),after:[2]}])).fault,2n);

for (const [type,width] of [["int",32n],["long",64n]]) {
    const low = -(1n << (width - 1n));
    for (const n of [-1,0,1,Number(width-1n),Number(width)]) {
        const rot = v3([param(type),c(n),op("RotateLeft",type,1,2),op("RotateRight",type,3,2)]);
        const value = differential(rot,low+1n);
        if (n<0 || n>=width) assert.equal(value.fault,3n);
        else assert.equal(value,low+1n);
    }
    assert.equal(differential(v3([param(type),c(1),op("RotateLeft",type,1,2)]),low),1n);
    assert.equal(differential(v3([param(type),c(1),op("RotateRight",type,1,2)]),1n),low);
}
const replacement = (i,n) => [param("bytes"),c(i),c(n),op("ReplaceByte","bytes",1,2,3)];
assert.deepEqual(differential(v3(replacement(1,0)),data),Uint8Array.of(0,0,255));
assert.deepEqual(differential(v3([...replacement(1,0),op("ConcatBytes","bytes",1,4)]),data),
    Uint8Array.of(0,1,255,0,0,255));
assert.equal(differential(code(...replacement(9,256)),data),5n);
assert.equal(differential(code(...replacement(0,256)),data),1n);
assert.equal(differential(code(param("bytes"),c(-1),c(0),op("Div","int",2,3),
    op("ReplaceByte","bytes",1,2,4)),data),2n);

// Strict state construction and field identity, including a bytes member.
const state = "state.int.long.bytes";
const initial = [c(0),op("Widen","long",1),op("Byte","bytes",1),op("Pack",state,1,2,3)];
const update = [...stepArgs(state),op("Field.0","int",1),op("Field.1","long",1),
    op("Field.2","bytes",1),op("Add","int",2,3),op("Widen","long",6),op("Add","long",4,7),
    op("Pack",state,6,8,5)];
const wrapped = v3([...initial,c(5),op("Fold.Acc",state,5,4),op("Copy",state,6),
    op("Select",state,5,7,4),op("Field.1","long",8)],["Acc",update]);
assert.equal(differential(wrapped),20n);
assert(read(wrapped).checks.every(c=>c.proven));
assert.equal(differential(v3([c(0),op("Div","int",1,1),op("Pack","state.int.int",1,2),
    op("Field.0","int",3)])).fault,2n);
for (const n of [64,65]) {
    const tuple = "state" + ".int".repeat(n);
    const doc = v3([c(1),op("Pack",tuple,...Array(n).fill(1)),op("Field."+(n-1),"int",2)]);
    if (n===64) assert.equal(differential(doc),1n);
    else assert.throws(()=>read(doc));
}
for (const bad of [v3([c(1)]), graph([c(1),op("FailureCode","int",1)]),
    v3([c(1),op("FailureCode","long",1)]),v3([c(1),op("ValueOrDefault","long",1)]),
    v3(initial),v3([param(state),op("Field.0","int",1)]),
    ...["Field.00","Field.-1","Field.3","Field.1"].map(name=>v3([...initial,op(name,"int",4)])),
    v3([...initial,op("FailureCode","int",4)]),v3([...initial,op("ValueOrDefault",state,4),op("Field.0","int",5)]),
    v3([...initial,op("Require",state,1,4),op("Field.0","int",5)]),v3([...initial,op("Pack",state,2,1,3),op("Field.0","int",5)])])
    assert.throws(()=>read(bad));


// UTF-16 units, Unicode scalars and encoded bytes use different lengths.
const textOp = (name, type, input = "text") => [param(input), op(name, type, 1)];
const smile = "\u{1f600}";
const unicode = "\ufeffA" + smile + "\u0308";
assert.equal(differential(graph(textOp("Length","int")),unicode),5n);
assert.equal(differential(v3(textOp("CodePointCount","int")),unicode),4n);
const at = n => v3([param("text"),c(n),op("CodePointAt","int",1,2)]);
assert.equal(differential(at(2),unicode),0x1f600n);
assert.equal(differential(at(3),unicode),0x308n);
for (const index of [-1,4]) assert.equal(differential(at(index),unicode).fault,3n);
const rune = v3(textOp("CodePoint","text","int"));
for (const n of [0,0xd7ff,0xe000,0x1f600,0x10ffff])
    assert.equal(differential(rune,BigInt(n)),String.fromCodePoint(n));
for (const n of [-1,0xd800,0xdfff,0x110000]) assert.equal(differential(rune,BigInt(n)).fault,3n);
const round = graph([...textOp("Utf8","bytes"),op("DecodeUtf8","text",2)]);
assert.equal(differential(round,unicode),unicode);
assert.equal(differential(graph([...textOp("Utf8","bytes"),op("ByteCount","int",2)]),unicode),10n);
for (const invalid of [[0xff],[0xc0,0x80],[0xed,0xa0,0x80],[0xf0,0x9f]]) {
    const bad = Uint8Array.from(invalid);
    assert.equal(differential(code(...textOp("DecodeUtf8","text","bytes")),bad),5n);
    assert.equal(differential(v3([...textOp("DecodeUtf8","text","bytes"),op("ValueOrDefault","text",2)]),bad),"");
}
const units = 1<<20;
assert.equal(differential(graph(textOp("Length","int")),smile.repeat(units/2)),BigInt(units));
assert.equal(differential(code(...textOp("Utf8","bytes")),smile.repeat(units/4)),0n);
assert.equal(differential(code(...textOp("Utf8","bytes")),smile.repeat(units/4+1)),5n);
assert.equal(differential(code(param("text"),op("Concat","text",1,1)),"x".repeat(units/2+1)),5n);
for (const invalid of ["\ud800","\udfff","\ud800\ud800","x".repeat(units+1),1n,null])
    assert.throws(()=>run([param("text"),c(1)])(invalid));
for (const invalid of [null, [null], "x", new Array(2), ["\udfff"], ["x".repeat(units),"y"], Array(65537).fill("")])
    assert.throws(()=>run([param("lines"),c(1)])(invalid));
const lines = ["Z", "a", smile, "\ue000", "a", "", " ", "A"];
const isolated = run([param("lines")])(lines);
isolated[0] = "changed";
assert.equal(lines[0],"Z");
assert.deepEqual(differential(graph(textOp("SplitLines","lines")),"a\r\nb\rc\n\n"),["a","b","c","",""]);
assert.equal(differential(graph(textOp("JoinLines","text","lines")),["a","","b"]), "a\n\nb");
assert.deepEqual(differential(graph(textOp("Sort","lines","lines")),lines),[""," ","A","Z","a","a",smile,"\ue000"]);
assert.deepEqual(differential(graph(textOp("Distinct","lines","lines")),lines),["Z","a",smile,"\ue000",""," ","A"]);
assert.deepEqual(differential(graph(textOp("Reverse","lines","lines")),lines),lines.slice().reverse());
assert.deepEqual(differential(graph(textOp("NonEmpty","lines","lines")),[""," ","a"]),[" ","a"]);
assert.deepEqual(differential(graph(textOp("TrimLines","lines","lines")),["\ufeffx\t"," \u0085 ",""]),["x","\u0085",""]);
assert.equal(differential(graph(textOp("Trim","text")),"\ufeff\u3000\u0085 "),"\u0085");
assert.equal(differential(graph(textOp("Count","int","lines")),Array(65536).fill("")),65536n);
assert.equal(differential(code(...textOp("SplitLines","lines")),"\n".repeat(65536)),5n);
assert.equal(differential(code(...textOp("JoinLines","text","lines")),["x".repeat(units),""]),5n);
assert.deepEqual(differential(v3([param("lines"),op("AppendLines","lines",1,1),op("ValueOrDefault","lines",2)]),
    Array(32769).fill("")),[]);
for (const n of [-2147483648n,-1n,0n,1n,2147483647n])
    assert.equal(differential(graph([...textOp("ParseInt","int"),op("FormatInt","text",2)]),String(n)),String(n));
for (const bad of ["","-0","01","+1","1.","1e1","12\0"," 0","2147483648"])
    assert.equal(differential(code(...textOp("ParseInt","int")),bad),5n);
assert.equal(differential(graph([...textOp("Unhex","bytes"),op("Hex","text",2)]),"00FF01"),"00ff01");
assert.equal(differential(graph([...textOp("Unbase64","bytes"),op("Base64","text",2)]),"AP8="),"AP8=");
for (const bad of ["AP9=","AP8","AP8= ","@"]) assert.equal(differential(code(...textOp("Unbase64","bytes")),bad),5n);
for (const bad of ["F","0g","FF "]) assert.equal(differential(code(...textOp("Unhex","bytes")),bad),5n);
for (const [name,limit] of [["Base64",786432],["Hex",524288]]) {
    const encode = code(...textOp(name,"text","bytes"));
    assert.equal(differential(encode,new Uint8Array(limit)),0n);
    assert.equal(differential(encode,new Uint8Array(limit+1)),5n);
}

// Text can be folded directly. Lines require a product state.
const digits = fold([param("text"),c(3),op("Fold.Add","text",2,1)],
    ["Add",[...stepArgs("text"),op("FormatInt","text",2),op("Concat","text",1,3)]]);
assert.equal(differential(digits,"a"),"a012");
const mixedState = "state.text.lines";
const merged = v3([param("text"),op("SplitLines","lines",1),op("Pack",mixedState,1,2),c(2),
    op("Fold.Step",mixedState,4,3),op("Field.1","lines",5)],["Step",[...stepArgs(mixedState),
        op("Field.0","text",1),op("Field.1","lines",1),op("Reverse","lines",4),op("Pack",mixedState,3,5)]]);
assert.deepEqual(differential(merged,"a\nb"),["a","b"]);
assert.throws(()=>read(fold([param("lines"),c(1),op("Fold.Step","lines",2,1)],
    ["Step",[...stepArgs("lines"),op("Copy","lines",1)]])));
for (const bad of [op("Trim","text",2), op("TrimLines","lines",1), op("ParseInt","long",1),
    op("Count","int",1),op("CodePointCount","int",2),op("Unhex","text",1)])
    assert.throws(()=>run([param("text"),c(1),bad],1));

// A browser host without the codec table can still execute numeric plans.
// Capability checks happen at read time, including dormant operations.
realm.textBytes = Buffer.from(JSON.stringify(round));
assert.throws(()=>vm.runInContext("GiveScalar.read(textBytes)",realm),/Text\/browser/);
Object.assign(realm,{TextEncoder,Uint8Array,atob,btoa});
vm.runInContext(require("node:fs").readFileSync(require.resolve("../Text/browser.js"),"utf8"),realm);
assert.equal(vm.runInContext("GiveScalar.read(textBytes)('hello')",realm),"hello");

function v4(main, ...steps) {
    const doc = fold(main,...steps);
    doc.schema = "give.scalar.v4";
    return doc;
}
function publish(result,type,tag,expression) {
    return v4([...expression,c(tag),op(result?"PublishResult":"PublishOption",
        (result?"result.":"option.")+type,expression.length+1,expression.length)]);
}
const fails = [c(1),c(0),op("Div","int",1,2)];
for (let n=1;n<=5;n++)
    assert.deepEqual(differential(publish(true,"int",n,fails)),{ok:false,error:n,value:null});
assert.deepEqual(differential(publish(false,"int",0,fails)),{hasValue:false,value:null});
assert.equal(differential(publish(false,"int",1,fails)).fault,2n);
assert.equal(differential(publish(true,"int",0,fails)).fault,2n);
for (const [type,input,empty] of [["int",1n,0n],["long",1n<<60n,0n],["text",smile,""],
        ["bytes",Uint8Array.of(7),new Uint8Array()],["lines",["a"],[]]]) {
    assert.deepEqual(differential(publish(true,type,0,[param(type)]),input),{ok:true,error:0,value:input});
    assert.deepEqual(differential(publish(false,type,1,[param(type)]),input),{hasValue:true,value:input});
    assert.deepEqual(differential(v4([param(type),c(0),op("OptionalValue",type,2,1)]),input),empty);
    assert.deepEqual(differential(v4([param(type),c(-1),op("OptionalValue",type,2,1)]),input),input);
}
assert.equal(differential(v4([...fails,op("OptionalValue","int",2,3)])),0n);
assert.equal(differential(v4([...fails,op("FailureCode","int",3),op("ValueOrDefault","int",3),
    op("PublishResult","result.int",4,5)])).error,2);
assert.equal(differential(v4([...fails,{...op("PublishOption","option.int",2,3),after:[3]}])).fault,2n);
for (const [result,n] of [[true,-1],[true,6],[false,2],[false,-1]])
    assert.throws(()=>read(publish(result,"int",n,fails))(),/Invalid .*tag|Invalid .*code/);
const misuse = publish(true,"int",0,[c(1)]);
misuse.body.exports[0].plan.steps.push({activity:{...op("Copy","result.int",3),id:4,
    guards:[],after:[],resource:null,effect:"pure"},previous:null});
for (const bad of [v4([c(0)]),graph([c(1),op("PublishOption","option.int",1,1)]),misuse,
        v4([c(0),op("PublishResult","option.int",1,1)]),v4([c(1),op("PublishOption","option.int",1,1),c(0)]),
        v4([c(0),op("OptionalValue","long",1,1)]),v4([c(0),op("PublishOption","option.bytes",1,1)]),
        v4([param("result.int"),c(1)]),v4([...view,op("OptionalValue","view",2,4)]),
        v4([...initial,op("PublishOption","option."+state,1,4)])])
    assert.throws(()=>read(bad));

// Published records can be passed directly to a v6 main. The layout controls
// field order, even for a dictionary constructed in the opposite order.
function v6(main, ...steps) {
    const doc = fold(main, ...steps);
    doc.schema = "give.scalar.v6";
    return doc;
}
const decimal = "record.Decimal.coefficient.long.scale.int";
const decimalArg = [param(decimal), op("Field.0", "long", 1), op("Field.1", "int", 1)];
const decimalValue = (coefficient, scale) => ({type:"Decimal", fields:{scale, coefficient}});
const producer = graph([param("long"), c(2), op("PublishRecord", decimal, 1, 2)]);
producer.schema = "give.scalar.v5";
const large = 9007199254740993n;
const published = differential(producer, large);
assert.deepEqual(published, decimalValue(large, 2n));
const sum = v6([...decimalArg, op("Widen", "long", 3), op("Add", "long", 2, 4)]);
assert.equal(differential(sum, published), large + 2n);
assert.equal(differential(sum, decimalValue(large, 2n)), large + 2n);
assert.equal(differential(sum, decimalValue((1n<<63n)-1n, 1n)).fault, 1n);
assert.equal(differential(v6([...decimalArg, op("Narrow", "int", 2)]), published).fault, 1n);
assert.equal(differential(v6([...decimalArg, c(0), op("Fold.Add", "int", 3, 4)],
    ["Add", plusIndex]), decimalValue(-1n, 5n)), 10n);
const entry = v6([...decimalArg, c(-1), op("Less", "int", 4, 3), op("Require", "long", 5, 2)]);
assert.equal(differential(entry, decimalValue(-2n, 0n)), -2n);
assert.equal(differential(entry, decimalValue(-2n, -1n)).fault, 4n);
const attempted = v6([...decimalArg, c(0), op("PublishRecordResult", "result." + decimal, 4, 2, 3)]);
assert.deepEqual(differential(attempted, published), {ok:true, error:0, value:published});

// Validate the whole boundary even if the body ignores its input and recovers.
const ignored = read(v6([param(decimal), c(7), op("Recover", "int", 2, 2)]));
assert.equal(ignored(published), 7n);
assert.throws(() => ignored(published, published));
for (const bad of [null, undefined, 3, [], published.fields, {...published, extra:false},
    {...published, type:"decimal"}, {...published, type:new String("Decimal")},
    {ok:true, error:0, value:published}, {hasValue:true, value:published},
    ...[null, [], {coefficient:1n}, {coefficient:1n, Scale:2n}, {...published.fields, extra:0n},
        {...published.fields, [Symbol()]:0n}, Object.defineProperty({...published.fields},"extra",{value:1n}),
        Object.assign(Object.create({scale:1n}), {coefficient:2n})].map(fields => ({type:"Decimal", fields})),
    ...[1, "2", null, undefined, false, 2147483648n, -2147483649n].map(n => decimalValue(1n,n)),
    decimalValue(1n<<63n, 2n), decimalValue(-(1n<<63n)-1n, 2n)])
    assert.throws(() => ignored(bad));

// Adversarial field names still refer to data. Projection and republication
// must each detach mutable arrays, including two outputs from one input.
const packet = "record.Packet.__proto__.bytes.constructor.lines.title.text";
const packetArg = [param(packet), op("Field.0", "bytes", 1), op("Field.1", "lines", 1),
    op("Field.2", "text", 1)];
const packetValue = {type:"Packet", fields:{title:smile, constructor:["ok"], ["__proto__"]:Uint8Array.of(4)}};
const copyBytes = read(v6(packetArg.slice(0,2)))(packetValue);
const copyLines = read(v6(packetArg.slice(0,3)))(packetValue);
copyBytes[0] = 0;
copyLines[0] = "changed";
assert.equal(packetValue.fields.__proto__[0], 4);
assert.equal(packetValue.fields.constructor[0], "ok");
assert.deepEqual(differential(v6([...packetArg, op("PublishRecord", packet, 2, 3, 4)]), packetValue), packetValue);
const aliases = read(v6([...packetArg, op("PublishRecord", "record.R.a.bytes.b.bytes", 2, 2)]))(packetValue);
aliases.fields.a[0] = 1;
assert.equal(aliases.fields.b[0], 4);
const title = read(v6(packetArg));
assert.equal(title(vm.runInNewContext('({type:"Packet",fields:{["__proto__"]:Uint8Array.of(1),constructor:[],title:"a"}})')), "a");
const fakeBytes = Object.defineProperty(new Uint16Array([257]), Symbol.toStringTag, {value:"Uint8Array"});
for (const bad of [{["__proto__"]:fakeBytes}, {["__proto__"]:new Uint8Array(units+1)},
    {constructor:[null]}, {constructor:Array(65537).fill("")}, {title:"\ud800"}])
    assert.throws(() => title({type:"Packet", fields:{...packetValue.fields,...bad}}));

// The version is exact. Record labels may occur only at a main parameter
// or an explicit publication, never in a fold step or arbitrary operation.
for (const bad of [
    {...sum, schema:"give.scalar.v5"}, {...producer, schema:"give.scalar.v6"},
    v6([param("int"), c(0)]), v6([param(decimal)]), v6([{...param(decimal),literal:1},c(1)]),
    v6([param(decimal), op("Copy", decimal, 1), c(0)]),
    v6([param(decimal), op("Field.00", "long", 1)]), v6([param(decimal), op("Field.2", "int", 1)]),
    v6([param(decimal), op("Field.0", "int", 1)]), v6([param(decimal), op("Field.1", "long", 1)]),
    v6([param(decimal), op("RecordError", "int", 1)]),
    v6([...decimalArg, op("Fold.Bad", "int", 3, 3)], ["Bad",[...stepArgs(decimal), c(0)]]),
    v6([...decimalArg, op("PublishRecord", decimal, 3, 2)]),
    ...["record.R", "record.R.x", "record.R.x.int.x.long", "record.0.x.int", "record.R.9.int",
        "record.R.x.view", "record.R.x.state.int", "record.R.x.record.P.k.int", "record.R.x.int.",
        "result."+decimal, "option."+decimal, "record.R."+"a".repeat(201)+".int"]
        .map(type => v6([param(type),c(0)]))
]) assert.throws(() => read(bad));
for (const n of [64,65]) {
    const keys = Array.from({length:n}, (_,i) => "k"+i);
    const label = "record.Big."+keys.map(k=>k+".int").join(".");
    const doc = v6([param(label), op("Field.63", "int", 1)]);
    if (n === 65) assert.throws(() => read(doc));
    else assert.equal(differential(doc, {type:"Big", fields:Object.fromEntries(keys.map((k,i)=>[k,BigInt(i)]))}),63n);
}
const v7 = steps => ({...graph(steps), schema:"give.scalar.v7"});
const inverse = read(v7([param("bool"), op("Not", "bool", 1)]));
assert.equal(inverse(true), false);
assert.equal(inverse(false), true);
for (const value of [0, 1n, null, "false", {}, new Boolean(true)]) assert.throws(() => inverse(value));
const gated = v7([param("bool"),op("Flag","int",1),c(1),c(0),
    {...op("Div","int",3,4),guards:[2]}, {...op("Truth","bool",5),guards:[2]},
    op("Select","bool",2,6,1)]);
assert.equal(read(gated)(false), false);
assert.throws(() => read(gated)(true), e => e.code === 2n);
assert.throws(() => read({...gated,schema:"give.scalar.v6"}));
assert.throws(() => read(v7([param("bool"),op("Truth","bool",1)])));
assert.throws(() => read(v7([param("int"),op("Not","bool",1)])));
const boolRecord = read(v7([param("record.Toggle.enabled.bool"),op("Field.0","bool",1)]));
assert.equal(boolRecord({type:"Toggle",fields:{enabled:false}}),false);
assert.throws(() => boolRecord({type:"Toggle",fields:{enabled:1n}}));
const nestedType = "record.Pair.left.(Child.n.int.data.bytes).right.(Child.n.int.data.bytes).delta.long";
const nestedPlan = type => ({...graph([param(type),op("Field.0","int",1),op("Field.1","bytes",1),
    op("Field.2","int",1),op("Field.3","bytes",1),op("Field.4","long",1),
    op("PublishRecord",type,2,3,4,5,6)]),schema:"give.scalar.v8"});
const nestedRecord = read(nestedPlan(nestedType));
const item = {type:"Child",fields:{n:7n,data:Uint8Array.of(1)}};
const nestedInput = {type:"Pair",fields:{left:item,right:item,delta:13n}};
const nestedOutput = nestedRecord(nestedInput);
assert.deepEqual(nestedOutput,nestedInput);
nestedOutput.fields.left.fields.data[0] = 2;
assert.equal(item.fields.data[0],1);
assert.equal(nestedOutput.fields.right.fields.data[0],1);
assert.throws(() => nestedRecord({...nestedInput,fields:{...nestedInput.fields,right:{...item,type:"Fake"}}}));
assert.throws(() => read({...nestedPlan(nestedType),schema:"give.scalar.v7"}));
for (const malformed of [nestedType + ")", nestedType.replace("right","left"),
    nestedType.replace("Child","Pair"),nestedType.replace("n.int","p.int"),
    nestedType.replace("bytes)","bytes"),nestedType.replace("(Child","()")])
    assert.throws(() => read(nestedPlan(malformed)));
const literalText = text => ({ name:"Text", type:"text", form:"constant", inputs:[], literal:null, text });
function v9(items, result) {
    const doc = graph(items, result);
    doc.schema = "give.scalar.v9";
    doc.body.schema = "monad.computation.v3";
    return doc;
}
for (const sample of ["", "e\u0301", "é", "\ufeff💡\0\r\n", "\ufffd"]) {
    const t = literalText(sample);
    assert.equal(differential(v9([t])), sample);
    assert.equal(differential(v9([t, op("Length","int",1)])), BigInt(sample.length));
    assert.equal(differential(v9([t, op("CodePointCount","int",1)])), BigInt([...sample].length));
}
const message = literalText("quoted");
for (const bad of [literalText(null), literalText("\ud800"), literalText("\udc00"), {...message, literal:1},
    {...message, name:"Const"}, {...message, type:"bytes"}, {...message, inputs:[1]}, {...message, form:"apply"},
    {...c(1), text:null}, {...param("int"), text:"extra"}])
    assert.throws(() => read(v9([c(0), bad], 1)));
assert.throws(() => read(v9([c(1)])));
assert.throws(() => read(graph([message])));
assert.throws(() => read({...v9([message]),schema:"give.scalar.v8"}));
assert.throws(() => read(v9([literalText("é".repeat(524288)), literalText("x")], 1)), /1048577/);
assert.equal(differential(v9([literalText("é".repeat(524288)), c(9)])), 9n);
const dormant = v9([param("int"), literalText("a".repeat(524289)), op("Concat","text",2,2),
    literalText("ok"), op("Select","text",1,3,4)]);
assert.equal(differential(dormant, 0n), "ok");
assert.equal(differential(dormant, 1n).fault, 5n);
assert.equal(differential(v9([c(1), c(0), op("Div","int",1,2), {...message, after:[3]}])).fault, 2n);
const formatted = op("FormatLong","text",1);
const v10 = doc => ({...doc, schema:"give.scalar.v10"});
const decimal64 = v10(graph([param("long"), formatted]));
const twoNumbers = v10(v9([param("long"), formatted, literalText(" / "), op("Concat","text",2,3),
    c(2), op("Widen","long",5), op("Div","long",1,6), op("FormatLong","text",7),
    op("Concat","text",4,8), op("Concat","text",9,2)]));
const guardedFormat = v10(graph([param("long"), formatted, c(0), op("Widen","long",3),
    op("Div","long",1,4), op("FormatLong","text",5), op("Nonzero","int",1), op("Select","text",7,2,6)]));
for (const n of [-(1n<<63n), -9007199254740993n, -1n, 0n, 1n, 9007199254740993n, (1n<<63n)-1n]) {
    assert.equal(differential(decimal64, n), String(n));
    assert.equal(differential(twoNumbers, n), String(n) + " / " + String(n/2n) + String(n));
    if (n) assert.equal(differential(guardedFormat,n), String(n));
    else assert.equal(differential(guardedFormat,n).fault, 2n);
}
for (const bad of [graph([param("long"), formatted]), {...twoNumbers,schema:"give.scalar.v9"},
    v10(graph([param("int"), formatted],1)), v10(graph([param("long"), {...formatted,type:"long"}])),
    v10(graph([param("long"), {...formatted,inputs:[]}])), v10(v9([message]))])
    assert.throws(() => read(bad));
console.log("give.scalar.v1–v10 parity, proof, state folds, Unicode, decimal formatting, results and record checks passed");
