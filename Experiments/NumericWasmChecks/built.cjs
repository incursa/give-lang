// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// From the checkout root run node Experiments/NumericWasmChecks/built.cjs NEW_DIRECTORY
const assert = require("node:assert/strict");
const {execFileSync} = require("node:child_process");
const {createHash} = require("node:crypto");
const fs = require("node:fs");
const path = require("node:path");
require("../PipelineJS/scalar.js");

const out = path.resolve(process.argv[2]);
fs.mkdirSync(out);
const hash = bytes => createHash("sha256").update(bytes).digest("hex");
const range = n => Array.from({length: n}, (_, i) => i);

// These small tables fit a single page and one-byte data length. Compare the
// entire active segment, including the count, memory index and offset.
function instance(bytes, cells) {
    const mod = new WebAssembly.Module(bytes);
    assert.deepEqual(WebAssembly.Module.imports(mod), []);
    assert.deepEqual(WebAssembly.Module.exports(mod), [{name: "run", kind: "function"}]);
    const sections = new Map();
    for (let pos = 8; pos < bytes.length;) {
        const id = bytes[pos++];
        let size = 0, shift = 0, b;
        do {
            b = bytes[pos++];
            size |= (b & 127) << shift;
            shift += 7;
        } while (b & 128);
        sections.set(id, bytes.subarray(pos, pos + size));
        pos += size;
    }
    assert.deepEqual([...sections.keys()], [1, 3, 5, 7, 10, 11]);
    assert.deepEqual([...sections.get(3)], [1, 0]); // only run
    assert.deepEqual([...sections.get(5)], [1, 1, 1, 1]); // private, fixed size
    assert.deepEqual([...sections.get(11)], [1, 0, 0x41, 0, 0x0b, cells.length, ...cells]);
    // No instance may rely on the host's copy of the compiled bytes.
    bytes.fill(0);
    const {run} = new WebAssembly.Instance(mod).exports;
    assert.equal(run.length, 1);
    return run;
}

function compile(name, filename, source, cells) {
    const file = path.join(out, filename);
    fs.writeFileSync(file, source);
    fs.writeFileSync(file + ".json", JSON.stringify({schema: "give.project.v3", source: filename}));
    const plan = execFileSync("./give", ["plan", file]);
    const planFile = path.join(out, name + ".plan.json");
    fs.writeFileSync(planFile, plan);

    // Helpers and their construction loops must disappear before deployment.
    const bodies = JSON.parse(plan).body.exports;
    assert.deepEqual(bodies.map(b => b.name), ["main"]);
    const steps = bodies[0].plan.steps.map(s => s.activity);
    const literals = steps.filter(a => a.name === "Bytes");
    assert.ok(literals.length > 0);
    for (const a of literals) assert.deepEqual(Buffer.from(a.bytes, "base64"), cells);
    for (const a of steps) {
        assert.doesNotMatch(a.name, /^(Iterate|Fold)/);
        if (a.type === "bytes") assert.equal(a.name, "Bytes");
        if (a.type === "view") assert.equal(a.name, "Slice");
        assert.notEqual(a.type, "text");
    }

    const dest = path.join(out, name);
    execFileSync("./give", ["publish", planFile, "wasm", dest]);
    const wasm = fs.readFileSync(path.join(dest, "GiveNumeric.wasm"));
    const api = JSON.parse(fs.readFileSync(path.join(dest, "api.json")));
    assert.equal(api.planSha256, hash(plan));
    assert.equal(api.wasmSha256, hash(wasm));
    const run = instance(Buffer.from(wasm), cells);
    return {name, planFile, dest, plan, wasm, run};
}

function check(build, inputs, expected) {
    const {name, planFile, dest, plan, run} = build;
    const csv = inputs.join("\n") + "\n";
    const answers = inputs.map(n => expected(n).join(",")).join("\n") + "\n";
    assert.equal(execFileSync("./give", ["batch", planFile], {input: csv, encoding: "utf8"}), answers, name);
    assert.equal(execFileSync(process.execPath, [path.join(dest, "run.cjs")],
        {input: csv, encoding: "utf8"}), answers, name);

    const requests = inputs.map((n, i) => JSON.stringify({id: String(i), entry: "Probe.Read", args: [String(n)]}));
    const replies = execFileSync("./give", ["serve", planFile, "--scalar", "Probe.Read", "--checked"],
        {input: requests.join("\n") + "\n", encoding: "utf8"}).trim().split("\n");
    assert.equal(replies.length, inputs.length);
    const inputBytes = Buffer.from(plan);
    const readers = [false, true].map(proof => GiveScalar.read(inputBytes, {proof}));
    inputBytes.fill(0);
    for (const [i, n] of inputs.entries()) {
        const [status, value] = expected(n);
        const where = name + " input " + n;
        const failure = {0: null, 3: "Bounds", 5: "InvalidValue"}[status];
        assert.deepEqual(JSON.parse(replies[i]), {id: String(i), value: status ? null : String(value),
            failure, calls: [], publication: null}, where);
        assert.deepEqual(run(BigInt(n)), [status, BigInt(value)], where);
        for (const read of readers) {
            let result;
            try { result = [0, read(BigInt(n))]; }
            catch (e) {
                if (typeof e.code !== "bigint") throw e;
                result = [Number(e.code), 0n];
            }
            assert.deepEqual(result, [status, BigInt(value)], where);
        }
    }
    console.log("PASS", name, inputs.length, "rows");
}

// The encoder owns Alphabet. Exercise the decoder unchanged, including the
// digit and non-letter shortcuts. Expected A..Z cells are independent of it.
const decoder = fs.readFileSync("examples/fastid/scalars/built/Alphabet.gv", "utf8");
const codec = fs.readFileSync("examples/fastid/library/Codec.gv", "utf8");
const declaration = codec.match(/private\s+const\s+string\s+Alphabet\s*=\s*"[^"]*";/);
assert.ok(declaration, "Missing FastId encoder alphabet");
const letters = Buffer.from([10,11,12,13,14,15,16,17,1,18,19,1,20,21,0,22,23,24,25,26,255,27,28,29,30,31]);
const digit = compile("digits", "Digit.gv", decoder + "\n" + declaration[0] +
    "\npublic int main(int n) { return Digit((char)n); }\n", letters);
check(digit, [...range(128), -1, 0xd7ff, 0xd800, 0xdfff, 0xe000, 0x10ffff, 0x110000, 65, 85], n => {
    if (n < 0 || n > 0x10ffff || (n >= 0xd800 && n <= 0xdfff)) return [5, 0];
    if (n >= 48 && n <= 57) return [0, n - 48];
    const cell = letters[n - 65];
    return [0, cell === undefined || cell === 255 ? -1 : cell];
});

const program = `namespace Tables;
private int Cell(int i) { return (37 * i + 11) % 256; }
private bytes Build() {
    var result = Utf8("");
    for (var i=0; i<64; i++) { result = ConcatBytes(result, Byte(Cell(i))); }
    return result;
}
private const bytes Table = Build();
private const bytes Twin = Build();
public int main(int n) {
    var bad = Table[999];
    if (n == -2) { return bad; }
    if (n == -3) { return ByteAt(Twin, 999); }
    if (n == -1) { return 777; }
    return Table[n] + Table[n] + Twin[n];
}
`;

// Derive the oracle by stepping through octets. Neither the compiler's plan
// nor its published bytes supply any expected value.
function loop(name, source, first) {
    const cells = Buffer.alloc(64);
    cells[0] = first;
    for (let i = 1; i < cells.length; i++) cells[i] = (cells[i - 1] + 37) & 255;
    const build = compile(name, "Loop.gv", source, cells);
    check(build, [-2147483648, -3, -2, -1, ...range(64), 64, 2147483647, -1, 0, 63], n => {
        if (n === -1) return [0, 777];
        if (n === -3) return [5, 0];
        if (n < 0 || n >= cells.length) return [3, 0];
        return [0, 3 * cells[n]];
    });
    return build;
}

// Rebuild the same path after changing only the helper. Old instances keep
// their original cells. Restoring the helper must reproduce both artifacts.
const original = loop("original", program, 11);
const changed = loop("changed", program.replace("+ 11", "+ 12"), 12);
assert.notDeepEqual(original.plan, changed.plan);
assert.notDeepEqual(original.wasm, changed.wasm);
// The final segment is the only place where the changed cells belong.
assert.deepEqual(original.wasm.subarray(0, -64), changed.wasm.subarray(0, -64));
assert.deepEqual(original.run(0n), [0, 33n]);
const restored = loop("restored", program, 11);
assert.deepEqual(changed.run(0n), [0, 36n]);
assert.deepEqual(restored.plan, original.plan);
assert.deepEqual(restored.wasm, original.wasm);
console.log("PASS compiler-built table storage, guarded reads and helper invalidation");
