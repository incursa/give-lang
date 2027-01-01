// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Consume the unmodified WasmCompiler check driver's outputs. The driver
// uses checked Give execution as its oracle for each row of cases.json.
import assert from "node:assert/strict";
import {readFileSync} from "node:fs";
import {join, resolve} from "node:path";
import {pathToFileURL} from "node:url";
import {bindCompiler, bindStandalone} from "./bind.mjs";
import {execute, UnsupportedEntry} from "./image.mjs";
import {CompilerRefusal, result} from "./contract.mjs";
import {locations, standaloneImage} from "./fixtures.mjs";

const [, , fixtures, option, directory = fixtures] = process.argv;
const standalone = option === "--standalone";
if (!fixtures || (option !== undefined && !standalone) || process.argv.length > 5)
    throw new Error("Usage: node compare.mjs <compiler check directory> [--standalone [artifact directory]]");
const dir = resolve(fixtures);
const read = file => readFileSync(join(dir, file));
const artifact = name => import(pathToFileURL(join(standalone ? resolve(directory) : dir, name)));
let compile;
if (standalone) {
    const {createStandaloneCompiler} = await artifact("BrowserWasm.Standalone.mjs");
    const image = readFileSync(join(directory, "give-compiler.wasm"));
    const start = bytes => bindStandalone(createStandaloneCompiler, bytes);
    compile = start(image);
    assert.throws(() => start(image.subarray(0, -1)), /compiler.wasm/);
    assert.throws(() => start(read("identity.wasm")), /compiler.wasm/);
    const source = "/*🎸*/ int main(int n){return n;}";
    for (const [fixture, pattern] of [
        [{trap: true}, /compiler trapped/], [{status: 2}, /compiler.*status 2/],
        [{size: -1}, /Invalid program length/], [{size: 1}, /valid WebAssembly/],
        [{offset: 3}, /invalid UTF-16/], [{offset: 55}, /Invalid source offset/],
        [{offsetStatus: 4}, /compiler.*status 4/]
    ]) {
        const failing = start(standaloneImage(fixture));
        assert.throws(() => failing(source), error => {
            assert.ok(!(error instanceof SyntaxError));
            assert.match(error.message, pattern);
            return true;
        });
    }
} else {
    const {createWasmCompiler} = await artifact("compiler.mjs");
    const {instantiateBrowserWasm} = await artifact("BrowserWasm.mjs");
    const image = read("compiler.wasm"), diagnostics = read("offset.wasm");
    const start = (a, b) => bindCompiler(createWasmCompiler, instantiateBrowserWasm, a, b);
    compile = start(image, diagnostics);
    assert.throws(() => start(diagnostics, image), /signature/);
    assert.throws(() => start(image, diagnostics.subarray(0, -1)), /offset.wasm/);
    assert.throws(() => start(image.subarray(0, -1), diagnostics), /compiler.wasm/);
    assert.throws(() => start(read("identity.wasm"), diagnostics), /compiler.wasm/);
}
for (const [source, offset, line, column] of locations) {
    assert.throws(() => compile(source), error => {
        assert.ok(error instanceof CompilerRefusal);
        assert.deepEqual(error.locationFor(source), {offset, line, column});
        return true;
    }, source);
}
const cases = JSON.parse(read("cases.json"));
const sources = JSON.parse(read("sources.json"));
let accepted = 0, arities = 0, refused = 0, calls = 0;
const statuses = new Set();
for (const {source, file, offset} of sources) {
    if (!file) {
        assert.throws(() => compile(source), error =>
            error instanceof SyntaxError && error.locationFor(source)?.offset === offset &&
            error.message.includes("(UTF-16 offset " + offset + ")"), source);
        refused++;
        continue;
    }
    const rows = cases.filter(row => row.File === file);
    assert.ok(rows.length, "Missing reference answers for " + file);
    if (rows[0].Arguments.length !== 1) {
        assert.throws(() => compile(source), error => {
            assert.ok(error instanceof UnsupportedEntry);
            assert.match(error.message, /Use int main\(int\)/);
            assert.equal(error.arity, rows[0].Arguments.length);
            return true;
        }, file);
        arities++;
        continue;
    }
    const bytes = compile(source);
    assert.deepEqual(Buffer.from(bytes), read(file), file);
    for (const row of rows) {
        const pair = execute(bytes, BigInt(row.Arguments[0]));
        assert.deepEqual(pair, [row.Status, row.Expected], file);
        const {output, diagnostics} = result(pair);
        assert.equal(output, row.Status ? "" : String(row.Expected), file);
        assert.equal(diagnostics.length, row.Status ? 1 : 0, file);
        statuses.add(row.Status);
        calls++;
    }
    accepted++;
}
assert.ok(accepted && arities && refused && calls);
for (const status of [0, 1, 2, 3]) assert.ok(statuses.has(status), "Missing status " + status);
console.log("PASS", standalone ? "standalone" : "value host", {accepted, calls, refused, arities});
