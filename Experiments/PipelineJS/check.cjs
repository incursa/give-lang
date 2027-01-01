// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
const assert = require("node:assert/strict");
const { readFileSync, writeFileSync, mkdtempSync } = require("node:fs");
const { join, dirname } = require("node:path");
const { spawnSync } = require("node:child_process");
require("./pipeline.js");
const { operations } = GivePipeline;
const wasm = process.argv[4] === "--wasm";
const read = bytes => GivePipeline.read(bytes, { wasm });

const [logPlan, vectorFile] = process.argv.slice(2);
const vectors = JSON.parse(readFileSync(vectorFile, "utf8"));
assert.equal(vectors.schema, "give.record-bcl.v1");
for (const { op, prefixZeros = 0, hex, value, error } of vectors.cases) {
    const bytes = Buffer.concat([Buffer.alloc(prefixZeros), Buffer.from(hex, "hex")]);
    assert.equal(typeof operations[op], "function");
    if (error) assert.throws(() => operations[op](bytes), /Expected/);
    else assert.equal(operations[op](bytes), value, op);
}

const log = read(readFileSync(logPlan));
for (const n of [0, 1, 1023, 1024, 1025, 150000]) {
    const lines = [], counts = [0n, 0n, 0n];
    for (let i = 0; i < n; ++i) {
        const code = 100 + i % 500;
        lines.push(code + " example\r\n");
        counts[code < 400 ? 0 : code < 500 ? 1 : 2]++;
    }
    assert.deepEqual(log(Buffer.from(lines.join(""))), counts);
}
assert.deepEqual(log(Buffer.from("399\n400 hi\n499\n500\n599")), [1n, 2n, 2n]);
assert.deepEqual(log(Buffer.from("200 " + "X".repeat(300000) + "\n500")), [1n, 0n, 1n]);
for (const bad of ["099", "600", "\n", "123x", "1234", "200\n50", "200\n\n"])
    assert.throws(() => log(Buffer.from(bad)), /Expected 100\.\.599/);
assert.throws(() => log(Buffer.from("404\nbad")), /byte 4:/);
assert.deepEqual(log(Uint8Array.of(50, 48, 48, 32, 255, 0, 10)), [1n, 0n, 0n]);

// Hand-authored integer graphs exercise constructs outside the CIL subset.
function graph(...body) {
    const steps = [["Parameter", [], 0], ...body].map(([name, inputs, literal = null, guards = [], after = []], i) => ({
        activity: { id: i + 1, form: name === "Parameter" ? "argument" : name === "Const" ? "constant" :
            name === "Select" ? "select" : "apply", name, type: "int", inputs, guards, after,
            effect: "pure", resource: null, literal },
        previous: null
    }));
    const plan = { steps, roots: [steps.length], result: steps.length };
    return { schema: "monad.map.v1", order: "input", input: "int", output: "int",
        item: { schema: "monad.computation.v1", exports: [{ name: "Item", plan }] } };
}
const base = JSON.parse(readFileSync(logPlan, "utf8"));
// Keep the v1 suite even if the project exporter emits ordered stages.
base.schema = "monad.pipeline.v1";
delete base.stages;
delete base.take;
base.decode.name = "Numbers.Int32";
Object.assign(base, { filter: null, map: graph(), reduction: "sum", bins: 1 });
const encode = doc => Buffer.from(JSON.stringify(doc));
const run = (data, map = graph(), filter = null) => read(encode({ ...base, map, filter }))(Buffer.from(data));
const binary = (op, n) => graph(["Const", [], n], [op, [1, 2]]);
const min = "-2147483648", max = "2147483647";
assert.deepEqual(run(max, binary("Add", 1)), [-2147483648n]);
assert.deepEqual(run(min, binary("Sub", 1)), [2147483647n]);
assert.deepEqual(run(max, binary("Mul", 2147483647)), [1n]);
assert.deepEqual(run(min, binary("Div", -1)), [-2147483648n]);
assert.deepEqual(run(min, binary("Mod", -1)), [0n]);
assert.deepEqual(run("-7", binary("Div", 3)), [-2n]);
assert.deepEqual(run("-7", binary("Mod", 3)), [-1n]);
assert.deepEqual(run("-7\n3", graph(), binary("Less", 0)), [-7n]);
assert.deepEqual(run("-1\n0\n2", graph(["Copy", [1]]), graph()), [1n]);
assert.deepEqual(run("0", binary("Div", 0), graph()), [0n]);
assert.throws(() => run("abc", graph(), graph(["Const", [], 0])), /canonical/);
assert.throws(() => run("0", graph(), binary("Mod", 0)), /division by zero/);
assert.deepEqual(run("0\n".repeat(4194305), graph(["Const", [], 2147483647])), [4194305n * 2147483647n]);
const trap = ["Div", [1, 2]];
const zero = ["Const", [], 0];
assert.deepEqual(run("1", graph(zero, trap, ["Select", [1, 1, 3]])), [1n]);
assert.throws(() => run("0", graph(zero, trap, ["Select", [1, 1, 3]])), /division by zero/);
assert.throws(() => run("1", graph(zero, trap, ["Copy", [1], null, [], [3]])), /division by zero/);
assert.deepEqual(run("1", graph(zero, ["Div", [1, 2], null, [-1]], ["Copy", [1], null, [], [3]])), [1n]);
const histogram = read(encode({ ...base, reduction: "histogram", bins: 2 }));
assert.deepEqual(histogram(Buffer.from("1\n0\n1")), [1n, 2n]);
for (const bad of ["-1", "2"]) assert.throws(() => histogram(Buffer.from(bad)), /Histogram index/);

const rejected = [
    d => { d.schema = "monad.pipeline.v2"; }, d => { d.range.minimum = 2; },
    d => { d.range.cut = d.range.reset; }, d => { d.reset.failure = "abort"; },
    d => { d.cut.ownership = "owned"; }, d => { d.decode.effect = "read"; },
    d => { d.decode.name = "Other.Read"; }, d => { d.decode.failure = "total"; },
    d => { d.filter = {}; }, d => { delete d.filter; }, d => { d.map.input = "text"; },
    d => { d.extra = null; }, d => { d.bins = 2; }, d => { d.reduction = "min"; },
    d => { d.reduction = "histogram"; d.bins = 65537; }, d => { d.map.item.schema = "monad.computation.v2"; },
    d => { d.map.item.exports[0].name = "Other"; }, d => { d.map.item.exports[0].plan.roots = [1, 1]; },
    d => { delete d.map.item.exports[0].plan.steps[0].activity.effect; },
    d => { d.map.item.exports[0].plan.steps[0].activity.literal = 1; },
    d => { d.map.item.exports[0].plan.steps[0].previous = 1; },
    d => { d.map = graph(["Copy", [2]]); }, d => { d.map = graph(["Copy", [1], null, [1]]); },
    d => { d.map = graph(["Copy", [1], null, [], [1, 1]]); },
    d => { d.map = graph(["Bad", [1]], ["Copy", [1]]); },
    d => { d.map = graph(["Const", [], 1, [1]], ["Copy", [2]]); },
    d => { d.map = graph(["Const", [], 1, [-1]], ["Select", [1, 2, 1]]); },
    d => { d.map = graph(["Const", [], 1, [-1]], ["Copy", [1], null, [2]], ["Copy", [1]]); },
    d => { d.map = graph(...Array(256).fill(["Copy", [1]])); }
];
for (const mutate of rejected) {
    const doc = structuredClone(base);
    mutate(doc);
    assert.throws(() => read(encode(doc)), Error, String(mutate));
}
const raw = JSON.stringify(base);
for (const text of [
    raw + "{}", raw.replace('"bins":1', '"bins":1e0'), raw.replace('"bins":1', '"bins":1.0'),
    raw.replace('"bins":1', '"bins":2147483648'), raw.replace('"bins":1', '"b\\u0069ns":1,"bins":1'),
    raw.replace('"literal":0', '"literal":0,"literal":0'), raw.replace('"range":{', '"range":{' + " ".repeat(8192)),
    raw.replace('"map":{', '"map":{' + " ".repeat(1 << 20)), raw + " ".repeat(3 << 20),
    "\ufeff" + raw, "[".repeat(65) + "]".repeat(65), raw.slice(0, -1) + ",}"
]) assert.throws(() => read(Buffer.from(text)));
assert.throws(() => read(Uint8Array.of(255)), /UTF-8/);

// v2: every stage sees the previous map's value. Filter results only gate
// admission. Take counts the items remaining after the final stage.
const map = body => ({ kind: "map", body });
const filter = body => ({ kind: "filter", body });
function v2(stages, take = null) {
    const { map, filter, ...doc } = base;
    return { ...doc, schema: "monad.pipeline.v2", stages, take };
}
const inc = map(binary("Add", 1));
const less = filter(binary("Less", 4));
const chain = v2([inc, inc, less, map(binary("Mul", 3)), filter(graph())], 2);
const apply = (doc, input) => read(encode(doc))(Buffer.from(input));
assert.deepEqual(apply(chain, "9\n-2\n-3\n1\nbad"), [6n]);
assert.deepEqual(apply(chain, "0\n"), [6n]);
assert.deepEqual(apply(v2([filter(graph()), inc], 2), "3\n" + "0\n".repeat(16400) + "4\nbad"), [9n]);
assert.deepEqual(apply(v2([inc], 2147483647), "0\n1"), [3n]);
assert.deepEqual(apply(v2(Array(32).fill(inc)), "0"), [32n]);
assert.deepEqual(apply(v2([inc], 0), "bad"), [0n]);
assert.deepEqual(apply({ ...v2([inc], 1), reduction: "histogram", bins: 2 }, "0\n2\nbad"), [0n, 1n]);
assert.deepEqual(apply(v2([filter(graph()), map(binary("Div", 0))]), "0"), [0n]);
assert.throws(() => apply(v2([map(binary("Div", 0)), filter(graph())]), "0"), /division by zero/);
assert.throws(() => apply(chain, "9\nbad"), /At byte 2/);
const inverse = map(graph(["Const", [], 12], ["Div", [2, 1]]));
const reusable = read(encode(v2([inverse], 1)));
assert.deepEqual(reusable(Buffer.from("3\n0")), [4n]);
assert.throws(() => reusable(Buffer.from("0")), /division by zero/);
assert.deepEqual(reusable(Buffer.from("-4")), [-3n]);

// Multi-byte slot indices, graph sharing and lazy traps after repeated calls.
const deep = graph(...Array.from({ length: 255 }, (_, j) => ["Copy", [j + 1]]));
assert.deepEqual(apply(v2([map(deep)]), "-2147483648\n2"), [-2147483646n]);
const shared = graph(...Array.from({ length: 24 }, (_, j) => ["Add", [j + 1, j + 1]]));
assert.deepEqual(apply(v2([map(shared)]), "1\n2"), [50331648n]);
for (const literal of [-2147483648, -8193, -65, -64, 63, 64, 8192, 2147483647]) {
    assert.deepEqual(apply(v2([map(graph(["Const", [], literal]))]), "0"), [BigInt(literal)]);
}
const wrong = [
    d => { d.stages = []; }, d => { d.stages = Array(33).fill(inc); },
    d => { d.stages = [less]; }, d => { d.stages = [null]; },
    d => { d.stages.push({ ...inc, extra: 0 }); }, d => { d.stages.push({ ...inc, kind: "Map" }); },
    d => { d.stages.push(map(graph(["Divide", [1, 1]]))); },
    d => { delete d.stages[0].body; }, d => { d.stages[0].body = null; },
    d => { delete d.take; }, d => { d.take = -1; }, d => { d.take = 2147483648; },
    d => { d.take = "1"; }, d => { d.take = false; }, d => { d.take = 1.5; },
    d => { d.filter = null; }, d => { d.map = graph(); }
];
for (const mutate of wrong) {
    const doc = structuredClone(v2([inc], 0));
    mutate(doc);
    assert.throws(() => read(encode(doc)), Error, String(mutate));
}
const rawV2 = JSON.stringify(chain);
assert.throws(() => read(Buffer.from(rawV2.replace('"body":{', '"body":{' + " ".repeat(1 << 20)))), /byte limit/);
assert.throws(() => read(Buffer.from(rawV2.replace('"take":2', '"take":0,"take":2'))), /Duplicate/);

// Arithmetic belongs to each stage. A checked fault is local to the
// invocation and must still be avoided by an unselected branch or filter.
const checked = stage => ({ ...stage, arithmetic: "checked-i32" });
const wrap = stage => ({ ...stage, arithmetic: "wrap-i32" });
const v3 = (stages, take = null) => ({ ...v2(stages, take), schema: "monad.pipeline.v3" });
for (const [op, arg, rhs, wrapped] of [
    ["Add", max, 1, -2147483648n], ["Add", min, -1, 2147483647n],
    ["Sub", min, 1, 2147483647n], ["Sub", max, -1, -2147483648n],
    ["Mul", min, -1, -2147483648n], ["Mul", max, 2147483647, 1n],
    ["Mul", min, 2, 0n], ["Div", min, -1, -2147483648n]
]) {
    const stage = map(binary(op, rhs));
    assert.throws(() => apply(v3([checked(stage)]), arg), /overflow/);
    assert.deepEqual(apply(v3([wrap(stage)]), arg), [wrapped]);
}
for (const policy of [checked, wrap]) {
    for (const [op, y, expected] of [["Shl", 31, -2147483648n], ["Shr", 31, -1n],
        ["Ushr", 31, 1n], ["Ushr", 0, -1n], ["BitAnd", 15, 15n], ["BitOr", 2, -1n], ["BitXor", 1, -2n]])
        assert.deepEqual(apply(v3([policy(map(binary(op, y)))]), "-1"), [expected]);
    for (const y of [-1, 32]) for (const op of ["Shl", "Shr", "Ushr", "RotateLeft", "RotateRight"])
        assert.throws(() => apply(v3([policy(map(binary(op, y)))]), "1"), /shift count/);
    for (const op of ["RotateLeft", "RotateRight"]) {
        assert.deepEqual(apply(v3([policy(map(binary(op, 1)))]), "1"), [op === "RotateLeft" ? 2n : -2147483648n]);
        const stage = policy(map(graph(["Const", [], -1985229329], [op, [2, 1]])));
        const rotate = read(encode(v3([stage])));
        for (const n of [-1, 32]) assert.throws(() => rotate(Buffer.from(String(n))), /shift count/);
        for (let n = 0; n < 32; n++) {
            // Extract the rotated window from two copies of the word.
            const offset = BigInt(op === "RotateLeft" ? 32 - n : n);
            const expected = BigInt.asIntN(32, 0x89abcdef89abcdefn >> offset);
            assert.deepEqual(rotate(Buffer.from(String(n))), [expected]);
        }
        const skipped = graph(["Const", [], 32], [op, [1, 2], null, [1]], ["Select", [1, 3, 1]]);
        assert.deepEqual(apply(v3([policy(filter(binary("Less", 32))), policy(map(skipped))]), "0\n32"), [0n]);
        assert.throws(() => apply(v3([policy(map(skipped))]), "1"), /shift count/);
        assert.deepEqual(apply(v3([stage], 1), "0\n32"), [-1985229329n]);
        assert.throws(() => read(encode(v3([policy(map(graph([op, [1]])))]))), /Unsupported/);
    }
}
assert.deepEqual(apply(v3([checked(map(binary("Mod", -1)))]), min), [0n]);
assert.deepEqual(apply(v3([checked(map(binary("Div", 3)))]), "-7"), [-2n]);
assert.deepEqual(apply(v3([checked(map(binary("Mul", 2)))]), "-1073741824"), [-2147483648n]);
assert.deepEqual(apply(v3([wrap(inc), checked(inc)]), max), [-2147483647n]);
assert.deepEqual(apply(v3([checked(inc)], 1), "0\n" + max), [1n]);
assert.throws(() => apply(v3([checked(filter(inc.body)), wrap(inc)]), max), /overflow/);
const overflowing = graph(["Const", [], 2147483647], ["Add", [1, 2]], ["Select", [1, 1, 3]]);
assert.deepEqual(apply(v3([checked(map(overflowing))]), "1"), [1n]);
const barrier = graph(["Const", [], 2147483647], ["Add", [1, 2]], ["Copy", [1], null, [], [3]]);
assert.throws(() => apply(v3([checked(map(barrier))]), "1"), /overflow/);
assert.deepEqual(apply(v3([wrap(less), checked(map(barrier))]), max), [0n]);
const divideMin = checked(map(graph(["Const", [], -2147483648], ["Div", [2, 1]])));
const quotient = read(encode(v3([divideMin])));
assert.throws(() => quotient(Buffer.from("-1")), /overflow/);
assert.throws(() => quotient(Buffer.from("0")), /division by zero/);
assert.deepEqual(quotient(Buffer.from("1")), [-2147483648n]);
const highSlot = graph(...Array.from({ length: 253 }, (_, j) => ["Copy", [j + 1]]),
    ["Const", [], 1], ["Add", [254, 255]]);
assert.throws(() => apply(v3([checked(map(highSlot))]), max), /overflow/);
for (const doc of [v2([checked(inc)]), v3([inc], 0), v3([checked(inc), less], 0),
    v3([{ ...inc, arithmetic: "Checked-i32" }]), v3([{ ...inc, arithmetic: null }]),
    v3([checked(less)]), v3([]), { ...base, arithmetic: "wrap-i32" }])
    assert.throws(() => read(encode(doc)));

function segments(width, stages = [], take = null, predicate = null) {
    return { schema: "give.segments.v1", contract: "Give.Segments.Fixed.v1", ownership: "borrowed-call",
        tail: "reject-demanded", width, reduction: predicate ? "countWhere" : "sumBytes",
        predicate, stages, take, output: "indexed" };
}
const bytes = [0, 0, 0, 2, 0, 4, 0];
const filtered = segments(2, [wrap(filter(graph())), checked(inverse)], 2);
assert.deepEqual(apply(filtered, bytes), [[1n, 6n], [2n, 3n]]);
assert.throws(() => apply({ ...filtered, take: 3 }, bytes), /Incomplete/);
assert.throws(() => apply({ ...filtered, take: null }, bytes), /Incomplete/);
assert.throws(() => apply(segments(2, [checked(inverse)]), [0, 0, 1]), /division by zero/);
assert.deepEqual(apply(segments(2, [checked(inverse)], 1), [1, 2, 0, 0, 1]), [[0n, 4n]]);
assert.deepEqual(apply(segments(2, [], 0, inverse.body), [0, 0, 1]), []);
assert.deepEqual(apply(segments(2), []), []);
assert.deepEqual(apply(segments(2), [255, 255, 128, 129]), [[0n, 510n], [1n, 257n]]);
assert.deepEqual(apply(segments(1, [checked(less)]), [5, 1, 7, 3]), [[1n, 1n], [3n, 3n]]);
assert.deepEqual(apply(segments(1, [checked(map(binary("Sub", 5)))]), [1]), [[0n, -4n]]);
assert.deepEqual(apply(segments(1, Array(32).fill(checked(inc))), [1]), [[0n, 33n]]);
assert.deepEqual(apply(segments(2, [], null, graph()), [0, 255, 127, 128]), [[0n, 1n], [1n, 2n]]);
const bytePredicate = graph(["Const", [], 2147483647], ["Mul", [1, 2]], zero, ["Less", [3, 4]]);
assert.deepEqual(apply(segments(4, [], null, bytePredicate), [1, 2, 3, 255, 255, 4, 128, 0]), [[0n, 1n], [1n, 2n]]);
assert.throws(() => apply(segments(2, [], null, inverse.body), [1, 0]), /division by zero/);
assert.deepEqual(apply(segments(2, [], 1, inverse.body), [3, 255, 0, 0]), [[0n, 1n]]);
assert.throws(() => apply(segments(1, [checked(map(binary("Add", 2147483647)))]), [1]), /overflow/);
assert.deepEqual(apply(segments(1048576), Buffer.alloc(1048576, 255)), [[0n, 267386880n]]);
// The pair cap applies to survivors. Skipped slices can have larger ordinals.
const sparse = Buffer.alloc(1048578);
sparse[sparse.length - 1] = 1;
assert.deepEqual(apply(segments(1, [wrap(filter(graph()))]), sparse), [[1048577n, 1n]]);
assert.throws(() => apply(segments(1), sparse), /1048576 pairs/);

for (const change of [
    { width: 0 }, { width: 1048577 }, { width: 1.5 }, { ownership: "owned" }, { output: "values" },
    { contract: "Other" }, { tail: "discard" }, { reduction: "countWhere" }, { predicate: graph() },
    { reduction: "countWhere", predicate: graph(["Bad", [1]]) }, { reduction: "sum" }, { extra: null },
    { stages: [inc] }, { stages: Array(33).fill(wrap(inc)) }, { stages: [{ ...inc, arithmetic: "wrap" }] },
    { stages: [wrap(map(graph(["Copy", [2]])))] }, { take: -1 }, { take: 2147483648 }
]) assert.throws(() => read(encode({ ...segments(1, [], 0), ...change })));
for (const field of Object.keys(segments(1))) {
    const doc = segments(1);
    delete doc[field];
    assert.throws(() => read(encode(doc)));
}
const oversizedPredicate = JSON.stringify(segments(1, [], 0, graph())).replace('"predicate":{',
    '"predicate":{' + " ".repeat(1 << 20));
assert.throws(() => read(Buffer.from(oversizedPredicate)), /byte limit/);

// v2 packet framing and slices. The prefix is unsigned little-endian,
// including when a subarray starts at a nonzero backing-buffer offset.
const fixed = "Give.Segments.Fixed.v1";
const packets = "Give.Segments.Packets.v1";
const packetPlan = (changes = {}) => ({
    ...segments(5), schema: "give.segments.v2", contract: packets,
    slice: null, predicateArithmetic: null, ...changes
});
function packet(data) {
    const header = Buffer.alloc(4);
    header.writeUInt32LE(data.length);
    return Buffer.concat([header, Buffer.from(data)]);
}
const frames = Buffer.concat([packet([]), packet([0, 255, 2]), packet([3]), packet([])]);
const lengths = packetPlan({ reduction: "lengths" });
const expectedLengths = [[0n, 0n], [1n, 3n], [2n, 1n], [3n, 0n]];
assert.deepEqual(apply(lengths, []), []);
assert.deepEqual(apply(lengths, frames), expectedLengths);
const view = Buffer.concat([Buffer.from([255]), frames, Buffer.from([255])]).subarray(1, 1 + frames.length);
assert.deepEqual(read(encode(lengths))(view), expectedLengths);
assert.deepEqual(apply(packetPlan(), frames), [[0n, 0n], [1n, 257n], [2n, 3n], [3n, 0n]]);
assert.deepEqual(apply({ ...lengths, width: 65537 }, packet(Buffer.alloc(65537))), [[0n, 65537n]]);
assert.deepEqual(apply({ ...lengths, width: 1048576 }, packet(Buffer.alloc(1048576))), [[0n, 1048576n]]);
const selected = { offset: 1, length: 2 };
const sliced = packetPlan({ slice: selected });
assert.deepEqual(apply(sliced, packet([99, 255, 1, 44])), [[0n, 256n]]);
assert.deepEqual(apply({ ...sliced, reduction: "lengths" }, packet([99, 255, 1, 44])), [[0n, 2n]]);
assert.deepEqual(apply({ ...sliced, contract: fixed }, [1, 2, 3, 4, 5]), [[0n, 5n]]);
assert.deepEqual(apply({ ...lengths, contract: fixed }, [1, 2, 3, 4, 5]), [[0n, 5n]]);
assert.throws(() => apply({ ...sliced, contract: fixed }, [1, 2, 3]), /Incomplete/);
const emptySlice = packetPlan({ slice: { offset: 2, length: 0 } });
assert.deepEqual(apply(emptySlice, packet([0, 1])), [[0n, 0n]]);
assert.throws(() => apply(emptySlice, packet([1])), /Slice/);
assert.throws(() => apply(sliced, packet([1, 2])), /Slice/);
assert.throws(() => apply(sliced, [5, 0, 0, 0, 1, 2, 3]), /Incomplete/);

const countPlan = packetPlan({ reduction: "countWhere", predicate: inverse.body, predicateArithmetic: "checked-i32",
    slice: selected, stages: [checked(inc)], take: 1 });
const good = packet([0, 1, 255, 0]);
assert.deepEqual(apply(countPlan, good), [[0n, 2n]]);
assert.deepEqual(apply({ ...countPlan, contract: fixed }, [0, 1, 255, 0, 0]), [[0n, 2n]]);
assert.throws(() => apply(countPlan, packet([0, 1, 0])), /division by zero/);
assert.throws(() => apply(countPlan, packet([0, 0])), /Slice/);
assert.deepEqual(apply({ ...countPlan, slice: null }, packet([])), [[0n, 1n]]);
const overflowPlan = { ...countPlan, predicate: bytePredicate, stages: [], slice: null };
assert.throws(() => apply(overflowPlan, packet([1, 2])), /overflow/);
assert.deepEqual(apply({ ...overflowPlan, predicateArithmetic: "wrap-i32" }, packet([1, 2])), [[0n, 1n]]);
assert.deepEqual(apply({ ...overflowPlan, slice: { offset: 0, length: 1 } }, packet([1, 2])), [[0n, 0n]]);

const limited = { ...lengths, stages: [wrap(filter(graph())), checked(inverse)], take: 2 };
const withTail = Buffer.concat([frames, Buffer.of(0xff)]);
assert.deepEqual(apply(limited, withTail), [[1n, 4n], [2n, 12n]]);
assert.throws(() => apply({ ...limited, take: 3 }, withTail), /header/);
assert.throws(() => apply({ ...lengths, stages: [checked(inverse)] }, withTail), /division by zero/);
for (const bad of [[0], [1, 2], [0, 0, 0], [6, 0, 0, 0], [0, 0, 0, 128], [255, 255, 255, 255], [2, 0, 0, 0, 9]]) {
    assert.throws(() => apply(lengths, bad), /header|width|Incomplete/);
    assert.deepEqual(apply({ ...lengths, take: 0 }, bad), []);
    assert.deepEqual(apply(countPlan, Buffer.concat([good, Buffer.from(bad)])), [[0n, 2n]]);
}

for (const change of [
    { contract: "Give.Segments.Packets.v2" }, { predicateArithmetic: "checked-i32" },
    { reduction: "countWhere" }, { predicate: graph(), reduction: "countWhere" },
    { predicate: graph(), predicateArithmetic: "checked-i32", reduction: "lengths" },
    { predicate: graph(), predicateArithmetic: "wrap-i32" },
    { predicate: graph(), predicateArithmetic: "checked", reduction: "countWhere" },
    { slice: [] }, { slice: {} }, { slice: { offset: 0 } }, { slice: { length: 1 } },
    { slice: { ...selected, extra: 1 } }, { slice: { offset: -1, length: 1 } },
    { slice: { offset: 1, length: -1 } }, { slice: { offset: 4, length: 2 } },
    { slice: { offset: 2147483647, length: 2147483647 } }, { slice: { offset: "1", length: 1 } },
    { width: 0 }, { width: 1048577 }, { stages: [inc] }, { take: -1 }
]) assert.throws(() => read(encode(packetPlan({ take: 0, ...change }))));
for (const key of Object.keys(sliced)) {
    const doc = { ...sliced };
    delete doc[key];
    assert.throws(() => read(encode(doc)));
}
for (const change of [{ slice: null }, { predicateArithmetic: null }, { contract: packets }, { reduction: "lengths" }])
    assert.throws(() => read(encode({ ...segments(1), ...change })));
assert.throws(() => read(Buffer.from(JSON.stringify(sliced).replace('"offset":1', '"offset":0,"offset":1'))), /Duplicate/);

// Count calls at the real Wasm boundary in a separate browser-like global.
if (wasm) {
    const calls = [];
    class Instance {
        constructor(module) {
            assert.deepEqual(WebAssembly.Module.imports(module), []);
            const { run, fault } = new WebAssembly.Instance(module).exports;
            const index = calls.push(0) - 1;
            this.exports = { fault, run(value) { calls[index]++; return run(value); } };
        }
    }
    let headers = 0;
    class CountingView extends DataView {
        getUint32(...args) { headers++; return super.getUint32(...args); }
    }
    const load = WebAssembly => require("node:vm").runInNewContext(
        readFileSync(join(__dirname, "pipeline.js"), "utf8") + "\nGivePipeline",
        { TextEncoder, TextDecoder, Uint8Array, WebAssembly, DataView: CountingView });
    const withoutWasm = load(undefined);
    assert.throws(() => withoutWasm.read(encode(filtered), { wasm: true }), /WebAssembly unavailable/);
    assert.deepEqual(structuredClone(withoutWasm.read(encode(filtered))(Buffer.from(bytes))), [[1n, 6n], [2n, 3n]]);
    const host = load({ Module: WebAssembly.Module, RuntimeError: WebAssembly.RuntimeError, Instance });
    const prepare = doc => host.read(encode(doc), { wasm: true });
    assert.throws(() => prepare(v2([inc, map(graph(["Invalid", [1]]))], 0)), /Unsupported/);
    assert.deepEqual(calls, []);
    assert.deepEqual(Array.from(prepare(v2([inc], 0))(Buffer.from("bad"))), [0n]);
    assert.deepEqual(calls, [0]);
    assert.deepEqual(Array.from(prepare(chain)(Buffer.from("9\n-2\n-3\n1\n5\nbad"))), [6n]);
    assert.deepEqual(calls, [0, 4, 4, 4, 3, 3]);
    calls.length = 0;
    const count = prepare(segments(2, [checked(inc)], 1, inverse.body));
    assert.deepEqual(structuredClone(count(Buffer.from([1, 255, 0, 0]))), [[0n, 2n]]);
    assert.deepEqual(calls, [1, 2]); // one post-stage, two predicate calls
    calls.length = 0;
    prepare({ ...countPlan, take: 0 })(good);
    assert.equal(headers, 0);
    assert.deepEqual(calls, [0, 0]);
    const runPacket = prepare(countPlan);
    assert.throws(() => runPacket(packet([0, 0])), /Slice/);
    assert.deepEqual(calls, [0, 0, 0, 0]);
    headers = 0;
    assert.deepEqual(structuredClone(runPacket(Buffer.concat([good, good]))), [[0n, 2n]]);
    assert.equal(headers, 1);
    assert.deepEqual(calls, [0, 0, 1, 2]);
}

const cli = (...args) => spawnSync(process.execPath, [join(__dirname, "run.cjs"), ...(wasm ? ["--wasm"] : []), ...args], { encoding: "utf8" });
const input = join(mkdtempSync(join(dirname(logPlan), "cli-")), "input.bin");
writeFileSync(input, "100\n400\n500\n500");
const ok = cli(logPlan, input);
assert.equal(ok.status, 0);
assert.equal(ok.stdout, '["1","1","2"]\n');
writeFileSync(input, "200\nbad");
const fail = cli(logPlan, input);
assert.equal(fail.status, 1);
assert.equal(fail.stdout, "");
assert.equal(fail.stderr, "At byte 4: Expected 100..599.\n");
assert.equal(cli().status, 2);
const cliPlan = join(dirname(input), "plan.json");
writeFileSync(cliPlan, encode(chain));
writeFileSync(input, "9\n-2\n-3\n1\nbad");
assert.equal(cli(cliPlan, input).stdout, '["6"]\n');
writeFileSync(cliPlan, encode(v3([checked(inc)])));
writeFileSync(input, "0\n" + max);
const overflow = cli(cliPlan, input);
assert.equal(overflow.status, 1);
assert.equal(overflow.stdout, "");
assert.match(overflow.stderr, /overflow/);
writeFileSync(cliPlan, encode(filtered));
writeFileSync(input, Buffer.from(bytes));
assert.equal(cli(cliPlan, input).stdout, '[["1","6"],["2","3"]]\n');
writeFileSync(cliPlan, encode({ ...filtered, take: null }));
const short = cli(cliPlan, input);
assert.equal(short.status, 1);
assert.equal(short.stdout, "");
assert.match(short.stderr, /Incomplete/);
writeFileSync(cliPlan, encode(limited));
writeFileSync(input, withTail);
assert.equal(cli(cliPlan, input).stdout, '[["1","4"],["2","12"]]\n');
writeFileSync(cliPlan, encode({ ...limited, take: null }));
const headerFailure = cli(cliPlan, input);
assert.equal(headerFailure.status, 1);
assert.equal(headerFailure.stdout, "");
assert.match(headerFailure.stderr, /header/);
console.log("PASS", wasm ? "Wasm" : "JS", "records v1..v3 + segments v1/v2,", vectors.cases.length, "record vectors, generated LogScan, int32 and BigInt reductions, malformed plans, CLI");
