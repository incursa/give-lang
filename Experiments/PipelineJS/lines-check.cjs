// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// Run with node Experiments/PipelineJS/lines-check.cjs. No compiler required.
const assert = require("node:assert/strict");
const {createHash} = require("node:crypto");
require("./scalar.js");

const op = (name, type, ...inputs) => ({form:name === "Select" ? "select" : "apply", name, type, inputs});
const arg = (type, literal = 0) => ({form:"argument", name:"Parameter", type, literal});
const int = literal => ({form:"constant", name:"Const", type:"int", literal});
const text = text => ({form:"constant", name:"Text", type:"text", text});
const bytes = data => ({form:"constant", name:"Bytes", type:"bytes", bytes:Buffer.from(data).toString("base64")});
const encoded = data => ({...bytes(data), name:"Lines", type:"lines"});
function frame(data) {
    const body = Buffer.from(data);
    const size = Buffer.alloc(4);
    size.writeUInt32LE(body.length);
    return Buffer.concat([size, body]);
}
const lines = values => encoded(Buffer.concat(values.map(frame)));
function plan(items, result = items.length) {
    const steps = items.map((a, i) => ({
        activity:{id:i + 1, form:a.form, name:a.name, type:a.type, inputs:[], guards:[], after:[],
            effect:"pure", resource:null, literal:null, ...a},
        previous:null
    }));
    return {steps, result, roots:[result]};
}
function doc(items, scalar = 16, computation = 5) {
    return {schema:"give.scalar.v" + scalar, body:{schema:"monad.computation.v" + computation,
        exports:[{name:"main", plan:plan(items)}]}};
}
const wire = d => Buffer.from(JSON.stringify(d) + "\n");
function both(d, test) {
    const data = wire(d);
    const readers = [false, true].map(proof => GiveScalar.read(data, {proof}));
    data.fill(0);
    for (const read of readers) test(read);
}
function reject(d, pattern) {
    const data = Buffer.isBuffer(d) ? d : wire(d);
    for (const proof of [false, true])
        assert.throws(() => GiveScalar.read(data, {proof}), pattern);
}

// Unmodified give plan pins, including the trailing newline. The v15 payload
// is arbitrary binary data, not a valid line frame.
for (const [d, expected, pin] of [
    [doc([int(7)], 1, 1), 7n, "054ffe3873ec0ea6a0f0897009dacf20fbc861aa075e5ec2b73f2184a75828a8"],
    [doc([text("a")], 9, 3), "a", "047bf0d808bd351f90578638adbccad0a589a557a14b7cf6d1fe0f44f11687bf"],
    [doc([bytes([0,0,255,0])], 15, 4), Uint8Array.of(0,0,255,0),
        "fa3bc6799affebeab9549367d96daab8659ca96105c5cc264e8d0846fd4399ed"]
]) {
    assert.equal(createHash("sha256").update(wire(d)).digest("hex"), pin);
    both(d, run => {
        const value = run();
        assert.deepEqual(value, expected);
        if (value instanceof Uint8Array) value.fill(7);
        assert.deepEqual(run(), expected);
    });
}
both(doc([arg("lines"), op("Count","int",1)], 1, 1), run => assert.equal(run(["a"]), 1n));

// The first two wire examples distinguish an empty sequence and an empty item.
both(doc([encoded([])]), run => assert.deepEqual(run(), []));
both(doc([encoded([0,0,0,0])]), run => assert.deepEqual(run(), [""]));
const sample = ["\ufeffstart", "", "a\r\nb\0c", "\ufeff", "é", "e\u0301", "🦊", "\ufffd", ""];
const literal = lines(sample);
function mutate(read) {
    const a = read(), b = read();
    assert.notStrictEqual(a, b);
    assert.deepEqual(a, sample);
    a.splice(0, a.length, "changed");
    assert.deepEqual(b, sample);
    assert.deepEqual(read(), sample);
}
both(doc([literal]), mutate);
both(doc([literal, op("Copy","lines",1)]), mutate);
both(doc([int(1), literal, op("PublishOption","option.lines",1,2)]), run => mutate(() => run().value));
both(doc([int(0), literal, op("PublishResult","result.lines",1,2)]), run => mutate(() => run().value));
both(doc([int(0), literal, op("PublishOption","option.lines",1,2)]),
    run => assert.deepEqual(run(), {hasValue:false, value:null}));
both(doc([int(4), literal, op("PublishResult","result.lines",1,2)]),
    run => assert.deepEqual(run(), {ok:false, error:4, value:null}));

// One shared producer may feed several leaves, including nested fallible results.
const pair = "record.Pair.left.(Part.data.lines.raw.bytes).right.(Part.data.lines.raw.bytes)";
for (const attempted of [false, true]) {
    const publish = attempted ? op("PublishRecordResult","result." + pair,3,1,2,1,2) :
        op("PublishRecord",pair,1,2,1,2);
    both(doc([literal, bytes([255]), int(0), publish]), run => {
        const fields = () => (attempted ? run().value : run()).fields;
        const {left, right} = fields();
        left.fields.data.pop();
        left.fields.raw.fill(0);
        assert.deepEqual(right.fields.data, sample);
        assert.deepEqual(right.fields.raw, Uint8Array.of(255));
        assert.deepEqual(fields().left, right);
    });
}
both(doc([literal, op("Reverse","lines",1), op("AppendLines","lines",1,2)]),
    run => assert.deepEqual(run(), sample.concat(sample.slice().reverse())));
both(doc([literal, op("JoinLines","text",1)]), run => assert.equal(run(), sample.join("\n")));
both(doc([arg("int"), int(0), op("Div","int",1,2), {...literal, guards:[1], after:[3]},
    literal, op("Select","lines",1,4,5)]), run => {
    mutate(() => run(0n));
    assert.throws(() => run(1n), e => e.code === 2n);
});

// Lines in a private step alone selects v16. Exercise the suspended block
// evaluator as well as ordinary iteration and detach the resulting array.
for (const terminal of ["IterationResult", "BlockResult"]) {
    const d = doc([arg("lines"), int(1), op("Iterate.Read","lines",2,1)]);
    d.body.exports.push({name:"Read", plan:plan([
        arg("lines"), arg("int",1), literal, op("Truth","bool",2), op(terminal,"iteration.lines",4,3)
    ])});
    both(d, run => mutate(() => run(["seed"])));
    reject({...d, schema:"give.scalar.v15"}, /schema/);
}

// Wrong schema pairs, payloads and activity shapes fail at admission even if
// a dormant slot cannot be reached by the selected result.
for (const [scalar, computation] of [[15,4], [15,5], [16,4], [9,3], [1,1], [16,6], [17,5]])
    reject(doc([literal, int(0)], scalar, computation), /schema/);
for (const plain of [bytes([0,0,0,0]), text(""), arg("lines")]) reject(doc([plain]), /schema/);
reject(doc([bytes([])], 16, 4), /schema/);
reject(doc([bytes([])], 15, 5), /schema/);
for (const bad of [
    {bytes:undefined}, {bytes:null}, {bytes:[]}, {bytes:false}, {bytes:1}, {bytes:"!"},
    {bytes:"AAAAAA"}, {bytes:"AAAAAA== "}, {bytes:"AAAAAB=="}, {text:""}, {literal:0},
    {inputs:[1]}, {type:"bytes"}, {name:"Bytes"}, {form:"apply"}, {lines:[]}
]) reject(doc([int(0), {...literal, ...bad, guards:[1]}, int(7)]));
reject(Buffer.from(wire(doc([literal])).toString().replace('"bytes":', '"bytes":"","bytes":')));
for (const raw of [
    [0], [0,0], [0,0,0], [1,0,0,0], [255,255,255,255], [0,0,0,128], [0,0,0,1,65],
    [...frame("ok"), 0], frame([0x80]), frame([0xc0,0x80]), frame([0xed,0xa0,0x80]),
    frame([0xf4,0x90,0x80,0x80]), Buffer.concat([frame([0xc3]), frame([0xa9])])
]) reject(doc([encoded(raw), int(0)]), /Truncated line|Invalid UTF-8/);

const max = 1 << 20;
const full = lines(["x".repeat(max - 4)]);
both(doc([full]), run => assert.equal(run()[0].length, max - 4));
both(doc([encoded(Buffer.alloc(65536 * 4))]), run => assert.equal(run().length, 65536));
reject(doc([encoded(Buffer.alloc(65537 * 4)), int(0)]), /Too many lines/);
const mixed = [lines(["x".repeat(max - 7)]), bytes([0]), text("é")];
both(doc([...mixed, int(1)]), run => assert.equal(run(), 1n));
reject(doc([...mixed, bytes([0]), int(1)]), /body storage/);
reject(doc([full, lines([""]), int(1)]), /body storage/);

// All calls have zero visits. Only step bodies contain Lines, yet each
// definition counts against the total, including duplicate constants.
function steps(count, value, extra = []) {
    const d = doc([int(0), ...Array.from({length:count}, (_,i) => op("Iterate.S" + i,"int",1,1)), ...extra]);
    for (let i = 0; i < count; i++) d.body.exports.push({name:"S" + i, plan:plan([
        arg("int"), arg("int",1), value, op("Truth","bool",1), op("IterationResult","iteration.int",4,1)
    ])});
    return d;
}
both(steps(63, literal), run => assert.equal(run(), 0n));
reject(steps(64, literal), /export count/);
reject(steps(1, encoded([0])), /Truncated line/);
both(steps(8, full), run => assert.equal(run(), 0n));
reject(steps(8, full, [text("x")]), /8388608/);
console.log("PASS v16 frozen lines, legacy pins, strict framing, quotas and detached publications in both modes");
