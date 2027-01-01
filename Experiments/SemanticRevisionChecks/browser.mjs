// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Run only with a trusted build of the browser compiler and its matching host.
import assert from "node:assert/strict";
import {readFileSync} from "node:fs";
import {join, resolve} from "node:path";
import {pathToFileURL} from "node:url";

const [flag, filter, option, directory, mode, ...rest] = process.argv.slice(2);
if (flag !== "--filter" || !["core", "edits", "records", "loops"].includes(filter) ||
    option !== "--artifacts" || !directory || rest.length || (mode !== undefined && mode !== "--standalone")) {
    console.error("Expected --filter core|edits|records|loops --artifacts <trusted compiler directory> [--standalone]");
    process.exit(2);
}

const file = name => join(resolve(directory), name);
const {loadProgram} = await import(pathToFileURL(file("playground.mjs")));
const standalone = mode === "--standalone";
async function loadCompiler() {
    if (standalone) {
        const {createStandaloneCompiler} = await import(pathToFileURL(file("BrowserWasm.Standalone.mjs")));
        const module = new WebAssembly.Module(readFileSync(file("give-compiler.wasm")));
        assert.deepEqual(WebAssembly.Module.imports(module), []);
        return createStandaloneCompiler(module);
    }
    const {instantiateBrowserWasm} = await import(pathToFileURL(file("BrowserWasm.mjs")));
    const {createWasmCompiler} = await import(pathToFileURL(file("compiler.mjs")));
    return createWasmCompiler(instantiateBrowserWasm,
        readFileSync(file("compiler.wasm")), readFileSync(file("offset.wasm")));
}
const compile = await loadCompiler();

const prefix = "namespace Sample;\n";
const min = -2147483648, max = 2147483647;
const overflow = 1, division = 2, bounds = 3;
const errors = [null, "Overflow", "DivisionByZero", "Bounds"];
let accepted = 0, rejected = 0, calls = 0;

async function exercise(label, source, cases) {
    const {bytes, offset} = compile(source);
    assert.equal(offset, -1, label + " should compile " + source);
    assert.ok(WebAssembly.validate(bytes), label);
    const module = new WebAssembly.Module(bytes);
    assert.deepEqual(WebAssembly.Module.imports(module), [], label);
    assert.deepEqual(WebAssembly.Module.exports(module).map(e => [e.name, e.kind]).sort(),
        [["main", "function"], ["run", "function"]], label);
    const raw = new WebAssembly.Instance(module).exports;
    const program = await loadProgram(bytes);
    for (const [args, value, status = 0] of cases) {
        const context = label + "(" + args.join(", ") + ")";
        assert.equal(raw.run.length, args.length, context);
        assert.deepEqual(raw.run(...args), [status, value], context);
        assert.deepEqual(program.evaluate(...args), {status, value, error: errors[status]}, context);
        if (status === 0) assert.equal(raw.main(...args), value, context);
        else assert.throws(() => raw.main(...args), WebAssembly.RuntimeError, context);
        calls++;
    }
    accepted++;
    return {bytes: bytes.slice(), program};
}

function refuse(label, source, expected) {
    const {bytes, offset} = compile(source);
    assert.equal(bytes.length, 0, label + " published a program");
    assert.ok(Number.isInteger(offset) && offset >= 0 && offset <= source.length, label);
    if (expected !== undefined) assert.equal(offset, expected, label);
    rejected++;
}

if (filter === "core") {
    const unary = expression => prefix + "public int main(int x){return " + expression + ";}";
    const unchanged = [[[min], min], [[0], 0], [[max], max]];
    await exercise("right group", unary("x + (1 - 1)"), unchanged);
    await exercise("left group", unary("(x + 1) - 1"), [[[min], min], [[0], 0], [[max], 0, overflow]]);
    await exercise("signed divide", unary("x / -1"), [[[min], 0, overflow], [[max], -max], [[0], 0]]);
    await exercise("shift count", unary("1 << x"), [
        [[-1], 0, bounds], [[0], 1], [[30], 1073741824], [[31], min], [[32], 0, bounds]
    ]);
    const row = "record Row{int keep;int other;} ";
    const read = "int Read(Row r,bool take){return if(take){r.keep}else{r.other};} ";
    const head = prefix + row + read + "public int main(int x,int take){";
    // Exactly one field fails at each boundary. Selecting the other field must still succeed.
    const cases = [[[0, 1], 1], [[0, 0], 0, division], [[max, 0], 0], [[max, 1], 0, overflow],
        [[-3, 1], -2], [[-3, 0], -4]];
    await exercise("direct record", head + "return Read(Row(x+1,12/x),take!=0);}", cases);
    await exercise("stored record", head + "var r=Row(x+1,12/x);return Read(r,take!=0);}", cases);
    refuse("wrong record", prefix + row + "record Other{int keep;int other;} " + read +
        "public int main(int x){return Read(Other(x,0),true);}");
    refuse("wrong argument type", head + "return Read(Row(x,0),take);}");
}

if (filter === "edits") {
    const head = prefix + "/* \u{1F30D} */\r\npublic int main(int x){return x + ";
    const good = head + "7;}";
    const original = await exercise("original", good, [[[2], 9], [[max], 0, overflow]]);
    for (const start of [head, head.replace("\r\n", "\n"), head.replace("\u{1F30D}", "A")])
        refuse("missing operand", start + ";}", start.length);
    refuse("unresolved name", head + "unknown;}");
    refuse("wrong arity", prefix + "int Id(int x){return x;} public int main(){return Id(1,2);}");
    refuse("empty document", "", 0);
    if (standalone) {
        // The encoder would otherwise silently replace the lone surrogate with U+FFFD.
        assert.throws(() => compile("/*\uD800*/" + good), TypeError);
        assert.throws(() => compile("/*\uDC00*/" + good), TypeError);
    }
    await exercise("replacement", head + "9;}", [[[2], 11]]);
    const reopened = await exercise("reopened", good, [[[2], 9]]);
    assert.deepEqual(reopened.bytes, original.bytes);
    assert.equal(original.program.main(2), 9);
    for (const args of [[], [1, 2], [0.5], [max + 1], [min - 1], [NaN]])
        assert.throws(() => original.program.evaluate(...args), RangeError);
    await assert.rejects(loadProgram(original.bytes.slice(0, -1)), /Invalid WebAssembly/);
}

if (filter === "records") {
    const row = prefix + "record Row{int keep;int other;} ";
    const make = row + "Row Make(int x){return Row(x+1,12/x);} ";
    const head = make + "public int main(int x){";
    const cases = [[[0], 1], [[-3], -2], [[max], 0, overflow]];
    await exercise("producer", head + "return Make(x).keep;}", cases);
    await exercise("local", head + "var r=Make(x);return r.keep;}", cases);
    await exercise("swap", head + "var r=Make(x);r=Row(r.other,r.keep);return r.other;}", cases);
    await exercise("before write", head + "var r=Make(x);var saved=r;r=Row(7,8);return saved.other;}",
        [[[0], 0, division], [[-3], -4], [[max], 0]]);
    await exercise("after write", head + "var r=Make(x);r=Row(7,8);return r.other;}",
        [[[0], 8], [[-3], 8], [[max], 8]]);
    const other = row + "record Other{int keep;int other;} ";
    refuse("wrong result", other + "Row Make(int x){return Other(x,1);} public int main(){return Make(0).keep;}");
    refuse("wrong assignment", other + "public int main(){var r=Row(1,2);r=Other(1,2);return r.keep;}");
    refuse("unknown binding", head + "r=Make(x);return x;}");
}

if (filter === "loops") {
    const head = prefix + "public int main(int n){";
    const sum = "var s=0;for(var i=0;i<n;i++){for(var j=0;j<i;j++){s+=i-j;}}return s;}";
    // For each i, the inner loop adds the first i positive integers.
    const cases = [[[-2], 0], [[0], 0], [[1], 0], [[2], 1], [[4], 10], [[6], 35]];
    await exercise("nested", head + sum, cases);
    await exercise("helper", head + "return T(n);} int T(int n){" + sum, cases);
    const update = head + "var s=7;for(var i=0;i<n;i++){s=12/(i-1);}";
    await exercise("last write", update + "return s;}", [[[0], 7], [[1], -12], [[2], 0, division], [[3], 12]]);
    await exercise("overwritten", update + "s=9;return s;}", [[[0], 9], [[2], 9]]);
    refuse("leaked index", head + "var s=0;for(var i=0;i<n;i++){s+=i;}return i;}");
    refuse("wrong body type", head + "var s=0;for(var i=0;i<n;i++){s=true;}return s;}");
}

console.log(standalone ? "standalone" : "hosted", filter, {accepted, rejected, calls});
