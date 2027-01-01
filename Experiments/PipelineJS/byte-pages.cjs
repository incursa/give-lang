// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// From the checkout after a Release build of Library. Keep generated plans
// outside the sources. A failing run leaves them available for inspection.
const assert = require("node:assert/strict");
const {spawnSync} = require("node:child_process");
const {createHash} = require("node:crypto");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");
require("../Text/browser.js");
require("./scalar.js");
assert(process.argv[2], "Supply a new output directory.");
const out = path.resolve(process.argv[2]);
fs.mkdirSync(out);

function compile(...args) {
    const tool = "Experiments/Library/bin/Release/net10.0/Monad.Library.dll";
    const result = spawnSync("dotnet", [tool, ...args], {timeout:30000});
    if (result.error) throw result.error;
    assert.equal(result.status, 0, args.join(" ") + "\n" + result.stderr);
    return result.stdout;
}
function source(name, body) {
    const file = path.join(out, name + ".gv");
    fs.writeFileSync(file, "namespace Packet;\npublic " + body + "\n");
    fs.writeFileSync(file+".json", JSON.stringify({schema:"give.project.v3",source:path.basename(file)}));
    const plan = compile("project-plan", file);
    fs.writeFileSync(file+".plan.json", plan);
    return plan;
}
const root = "Experiments/TypesBcl/Binary/";
const fields = compile("pack", "Give.Binary", root+"TextFields.gv");
const pin = path.join(out, "fields.json");
fs.writeFileSync(pin, fields);
const labels = compile("link", pin, createHash("sha256").update(fields).digest("hex"), root+"LabelPage.gv");
const saved = JSON.parse(fs.readFileSync(root+"LabelPage.gv.tests.json")).cases;
const add = source("Append", `bytes main(bytes data) {
    var output = Byte(0);
    foreach (var b in data) { output = ConcatBytes(output, Byte(b)); }
    return ReplaceByte(output, 0, ByteCount(data) % 251);
}`);
const reverse = source("Prepend", `bytes main(bytes data) {
    var output = Utf8("");
    foreach (var b in data) { output = ConcatBytes(Byte(b), output); }
    return output;
}`);
const patch = source("Overwrite", `bytes main(bytes data) {
    var n = ByteCount(data);
    var value = data;
    for (var i = 0; i < n; i++) { value = ReplaceByte(value, (41 * i) % n, i % 251); }
    return value;
}`);
const nested = source("Across", `bytes main(bytes data) {
    var pair = ConcatBytes(data, data);
    var n = ByteCount(pair);
    var changed = ReplaceByte(pair, ByteCount(data), 123);
    var window = Retain(Slice(Slice(changed, 1, n - 2), 2, n - 6));
    return ConcatBytes(window, pair);
}`);
const walk = source("Walk", `int main(bytes data) {
    var output = ConcatBytes(data, data);
    var total = 0;
    foreach (var b in output) { total += b; }
    return total + ByteAt(Slice(output, 5, ByteCount(data)), 1);
}`);
const join = source("Join", "bytes main(bytes data) { return ConcatBytes(data, data); }");
const branch = source("JoinTree", `bytes main(bytes data) {
    var acc = data;
    for (var i=0; i<5; i++) {
        var both = ConcatBytes(acc, acc);
        acc = ReplaceByte(both, (i * 71) % ByteCount(both), i);
    }
    return acc;
}`);

let count = 0;
const compare = (a,b) => {
    assert(a instanceof Uint8Array);
    assert.deepEqual(Buffer.from(a), Buffer.from(b));
    count++;
};
for (const proof of [true,false]) {
    const read = plan => GiveScalar.read(plan, {proof});
    const print = read(labels);
    for (const row of saved) {
        const bytes = Buffer.from(row.input, "base64");
        if (row.failure) assert.throws(() => print(bytes), {code:{Contract:4n,InvalidValue:5n}[row.failure]});
        else compare(print(bytes), Buffer.from(row.value, "base64"));
    }
    const append = read(add), prepend = read(reverse), overwrite = read(patch), twin = read(join);
    const across = read(nested), sum = read(walk), tree = read(branch);
    for (const n of [0,1,2,3,4,31,32,33,63,64,67,73,79,131,257,1024,2048,8192,16385]) {
        const original = Buffer.from(Array.from({length:n},(_,i) => (i * 11 + 1) % 241));
        const input = Buffer.from(original);
        const expected = Buffer.from(input);
        for (let i=0; i<n; i++) expected[i*41%n] = i%251;
        compare(overwrite(input), expected);
        compare(append(input), Buffer.concat([Buffer.of(n%251), input]));
        compare(prepend(input), Buffer.from(input).reverse());
        const doubled = Buffer.concat([input,input]);
        const value = twin(input);
        compare(value, doubled);
        value.fill(0);
        compare(input, original);
        if (n >= 6) {
            const edited = Buffer.from(doubled);
            edited[n] = 123;
            compare(across(input), Buffer.concat([edited.subarray(3,edited.length-3), doubled]));
            assert.equal(sum(input), BigInt(doubled.reduce((a,b)=>a+b, 0)+doubled[6]));
        }
        if (n) {
            let rec = Buffer.from(input);
            for (let i=0; i<5; i++) {
                rec = Buffer.concat([rec,rec]);
                rec[i*71%rec.length] = i;
            }
            compare(tree(input), rec);
        }
        compare(input, original);
    }
    compare(twin(Buffer.alloc(524288)), Buffer.alloc(1048576));
    assert.throws(() => twin(Buffer.alloc(524289)), {code:5n});
    assert.throws(() => GiveScalar.read(add, {proof,maxIterations:64})(Buffer.alloc(65)), /quota/);
}

// Count actual typed array storage, excluding subarray views. A whole
// growing prefix per visit would exceed this generous linear bound.
let allocated = 0;
class Measured extends Uint8Array {
    constructor(...args) {
        super(...args);
        if (!(args[0] instanceof ArrayBuffer)) allocated += this.byteLength;
    }
}
// Keep Uint8Array.prototype intact for the reader's cross-realm brand checks.
const counted = new Proxy(Uint8Array, {construct(_target, args) { return new Measured(...args); }});
const context = {Uint8Array:counted, TextDecoder, TextEncoder, atob, btoa, applyText};
vm.runInNewContext(fs.readFileSync(path.join(__dirname, "scalar.js"), "utf8"), context);
const n = 16384, totals = [];
for (const plan of [add, reverse, patch]) {
    const run = context.GiveScalar.read(plan);
    allocated = 0;
    const answer = run(Buffer.alloc(n));
    assert(answer.length >= n && allocated >= n && allocated <= n*40, "bytes allocated " + allocated);
    totals.push(allocated);
}
console.log("PASS byte pages", count, "comparisons, 16,384 visits allocated", totals, "typed array bytes");
