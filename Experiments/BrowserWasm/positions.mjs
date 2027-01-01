// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Check both artifact profiles against the driver's original point, with
// optional independent editor diagnostics from the matching checkout.
import assert from "node:assert/strict";
import {existsSync, readFileSync, writeFileSync} from "node:fs";
import {join, resolve} from "node:path";
import {pathToFileURL} from "node:url";
import {bindCompiler, bindStandalone} from "./bind.mjs";
import {CompilerRefusal} from "./contract.mjs";
import {paddedSource, locations, refusalEdits} from "./fixtures.mjs";

const args = process.argv.slice(2);
const directory = args.shift();
const editor = args[0] && !args[0].startsWith("--") ? args.shift() : undefined;
const report = args[1];
if (!directory || directory.startsWith("--") || (args.length && (args.length !== 2 || args[0] !== "--points" || !report)))
    throw new Error("Usage: node positions.mjs <compiler check directory> [editor diagnostics module] [--points file]");
if (report && existsSync(report)) throw new Error("Choose a new file for the source point report.");
const file = name => resolve(join(directory, name));
const read = name => readFileSync(file(name));
const artifact = name => import(pathToFileURL(file(name)));
const {createStandaloneCompiler} = await artifact("BrowserWasm.Standalone.mjs");
const {createWasmCompiler} = await artifact("compiler.mjs");
const {instantiateBrowserWasm} = await artifact("BrowserWasm.mjs");
const compilers = [
    bindStandalone(createStandaloneCompiler, read("give-compiler.wasm")),
    bindCompiler(createWasmCompiler, instantiateBrowserWasm, read("compiler.wasm"), read("offset.wasm"))
];
const diagnostics = editor && await import(pathToFileURL(resolve(editor)));
if (editor) {
    assert.equal(typeof diagnostics.CompilerRefusal, "function", "Expected the editor's CompilerRefusal");
    assert.equal(typeof diagnostics.watchDiagnostics, "function", "Expected the editor's diagnostic handler");
}

// Supply a textarea-shaped event target. Use the real editor handler to
// reject a stale revision, publish one point and clear it on the next edit.
function checkDisplay(source, error, caret) {
    const input = new EventTarget(), output = {};
    input.value = source.replace(/\r\n?/g, "\n");
    let selection;
    input.setSelectionRange = (start, end) => { selection = [start, end]; };
    const view = diagnostics.watchDiagnostics(input, output);
    try {
        const stale = view.begin(source), publish = view.begin(source);
        assert.equal(stale(error), false);
        assert.equal(output.textContent, "");
        assert.equal(selection, undefined);
        assert.equal(publish(error), true);
        assert.equal(output.textContent, error.message);
        assert.deepEqual(selection, [caret, caret]);
        input.dispatchEvent(new Event("input"));
        assert.equal(output.textContent, "");
        assert.equal(publish(error), false);
    } finally { view.dispose(); }
}

const sources = JSON.parse(read("sources.json"));
const identity = sources.find(row => row.file === "identity.wasm");
assert.ok(identity, "Expected an identity program");
function verifyRecovery() {
    for (const compile of compilers)
        assert.deepEqual(Buffer.from(compile(identity.source)), read(identity.file));
}

// Several boundaries can refer to the same input in a large source.
const documents = new Map();
function collect(source, point, index) {
    if (!documents.has(source)) documents.set(source, []);
    const caret = source.slice(0, point.offset).replace(/\r\n/g, "\n").length;
    documents.get(source).push({...point, caret, index});
}

function checkRefusal(source, point, caret, index) {
    if (editor) {
        const original = new diagnostics.CompilerRefusal(source, point.offset);
        assert.deepEqual(original.locationFor(source), point);
    }
    for (const compile of compilers) {
        assert.throws(() => compile(source), error => {
            assert.ok(error instanceof CompilerRefusal, error.message);
            const actual = error.locationFor(source);
            assert.deepEqual(actual, point, source);
            if (editor) checkDisplay(source, error, caret);
            if (report && compile === compilers[0]) collect(source, actual, index);
            assert.equal(error.locationFor(source + " "), null);
            assert.ok(error.message.includes("line " + point.line + ", column " + point.column +
                " (UTF-16 offset " + point.offset + ")"));
            return true;
        }, source);
    }
}

let count = 0;
verifyRecovery();
for (const {source, offset, index} of refusalEdits(sources)) {
    const lines = source.slice(0, offset).split(/\r\n?|\n/);
    const point = {offset, line: lines.length, column: lines.at(-1).length + 1};
    checkRefusal(source, point, lines.join("\n").length, index);
    count++;
}
assert.ok(count, "Missing compiler refusals");
for (const [source, offset, line, column, caret] of locations)
    checkRefusal(source, {offset, line, column}, caret);
const padded = paddedSource(identity.source);
assert.equal(padded.length, 16384);
for (const compile of compilers) {
    assert.deepEqual(Buffer.from(compile(padded + " ")), read(identity.file));
    assert.deepEqual(Buffer.from(compile(padded)), read(identity.file));
}
verifyRecovery();
if (report) {
    for (const source of ["\ufeffa🎸\r\nb\u0301\n\n字\r\t\n", "/*\u2028*/\t💡\r\n💡\n\u0000", "\n".repeat(16384)]) {
        const step = source.length > 1000 ? 64 : 1;
        for (let offset = 0; offset <= source.length; offset += step) {
            if (!source.slice(0, offset).isWellFormed() || source.slice(offset - 1, offset + 1) === "\r\n") continue;
            collect(source, new CompilerRefusal(source, offset).locationFor(source));
        }
    }
    const reportData = Array.from(documents, ([source, points]) => ({source, points}));
    writeFileSync(report, JSON.stringify(reportData), {flag: "wx"});
}
console.log("PASS", count, "original and shifted refusal points and", locations.length, "boundary cases per compiler,",
    "recovery in a large source", editor ? "and editor display parity" : "(no editor supplied)");
