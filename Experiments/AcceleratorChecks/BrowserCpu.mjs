// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Exercise the same trusted compiler entries in isolated CPU-only workers.
// Source and emitted programs are data, never JavaScript to evaluate.
import assert from "node:assert/strict";
import {once} from "node:events";
import {readFileSync, statSync} from "node:fs";
import {dirname, join, resolve} from "node:path";
import {pathToFileURL} from "node:url";
import {isMainThread, parentPort, Worker, workerData} from "node:worker_threads";
import {edits} from "./BrowserPrograms.mjs";

const profiles = ["single", "absent", "unavailable", "denied"];

function capabilities(profile) {
    if (profile === "single") return {hardwareConcurrency: 1};
    if (profile === "absent") return {hardwareConcurrency: 8};
    if (profile === "unavailable")
        return {hardwareConcurrency: 8, gpu: {async requestAdapter() { return null; }}};
    assert.equal(profile, "denied");
    return {hardwareConcurrency: 8, get gpu() { throw new Error("GPU access denied"); }};
}

async function compiler(location, standalone) {
    const file = standalone && statSync(location).isFile();
    const directory = file ? dirname(location) : location;
    const load = name => import(pathToFileURL(join(directory, name)).href);
    const read = name => readFileSync(join(directory, name));
    if (standalone) {
        const {createStandaloneCompiler} = await load("BrowserWasm.Standalone.mjs");
        const module = new WebAssembly.Module(file ? readFileSync(location) : read("give-compiler.wasm"));
        assert.deepEqual(WebAssembly.Module.imports(module), [], "Standalone compiler requires imports");
        return createStandaloneCompiler(module);
    }
    const {instantiateBrowserWasm} = await load("BrowserWasm.mjs");
    const {createWasmCompiler} = await load("compiler.mjs");
    return createWasmCompiler(instantiateBrowserWasm, read("compiler.wasm"), read("offset.wasm"));
}

function checkProgram(bytes, calls, context) {
    const module = new WebAssembly.Module(bytes);
    assert.deepEqual(WebAssembly.Module.imports(module), [], context);
    const exports = new WebAssembly.Instance(module).exports;
    assert.deepEqual(Object.keys(exports).sort(), ["main", "run"], context);
    const {run, main} = exports;
    for (const [args, status, value] of calls) {
        const call = `${context} (${args.join(", ")})`;
        assert.equal(run.length, args.length, call);
        assert.equal(main.length, args.length, call);
        assert.deepEqual(run(...args), [status, value], call);
        if (status === 0) assert.equal(main(...args), value, call);
        else assert.throws(() => main(...args), WebAssembly.RuntimeError, call);
    }
}

function checkInvalidInputs(compile, standalone) {
    // Invalid host inputs can't be represented as Give source. Distinguish
    // adapter errors from a source refusal with a diagnostic location.
    const hostedError = /Give status 5/;
    for (const value of [null, "\ud800", 'int main() { return 3; } // \udfff'])
        assert.throws(() => compile(value), standalone ? TypeError : hostedError);
    assert.throws(() => compile(" ".repeat((1 << 20) + 1)), standalone ? RangeError : hostedError);
}

async function run({directory, profile, standalone}) {
    // Set the environment before importing either side of the adapter.
    Object.defineProperty(globalThis, "navigator", {value: Object.freeze(capabilities(profile))});
    const compile = await compiler(directory, standalone);
    const results = [];
    const retained = [];
    for (const edit of edits) {
        const {name, source, calls} = edit;
        const context = `${standalone ? "standalone" : "hosted"} ${profile} ${name}`;
        const {bytes, offset} = compile(source);
        assert.ok(bytes instanceof Uint8Array, context);
        if (!calls) {
            assert.equal(bytes.length, 0, context);
            assert.equal(offset, edit.offset, context);
        } else {
            assert.equal(offset, -1, context);
            checkProgram(bytes, calls, context);
        }
        retained.push(bytes);
        results.push({bytes: bytes.slice(), offset});
        if (results.length === 1) checkInvalidInputs(compile, standalone);
    }
    for (const [i, bytes] of retained.entries())
        assert.deepEqual(bytes, results[i].bytes, `A later edit overwrote ${edits[i].name}`);
    assert.deepEqual(results.at(-1), results[0], "A rejected edit changed subsequent emission");
    return results;
}

async function check(directory, profile, standalone = false) {
    const worker = new Worker(new URL(import.meta.url), {workerData: {directory, profile, standalone}});
    const messages = [];
    worker.on("message", result => messages.push(result));
    const [code] = await once(worker, "exit");
    assert.equal(code, 0, profile);
    assert.equal(messages.length, 1, profile);
    return messages[0];
}

function targets(args) {
    const path = arg => arg && !arg.startsWith("-");
    const hosted = directory => ({directory: resolve(directory), standalone: false});
    const standalone = directory => ({directory: resolve(directory), standalone: true});
    if (args.length === 1 && path(args[0])) return [hosted(args[0])];
    if (args.length === 2 && args[0] === "--standalone" && path(args[1])) return [standalone(args[1])];
    if (args.length === 3 && path(args[0]) && args[1] === "--standalone" && path(args[2]))
        return [hosted(args[0]), standalone(args[2])];
    throw new Error("Expected compiler-output, --standalone directory-or-module, or both");
}

if (isMainThread) {
    const selected = targets(process.argv.slice(2));
    const calls = edits.reduce((n, edit) => n + (edit.calls?.length ?? 0), 0);
    let reference;
    for (const {directory, standalone} of selected) {
        const target = standalone ? "Standalone" : "Hosted";
        for (const profile of profiles) {
            const result = await check(directory, profile, standalone);
            reference ??= result;
            assert.deepEqual(result, reference, `${target} compiler differs for ${profile}`);
        }
        console.log(`${target} CPU workers matched ${edits.length} edits and ${calls} calls across ${profiles.length} environments.`);
    }
    if (selected.length === 2)
        console.log("The import-free compiler matched the two hosted entries in every environment.");
} else {
    parentPort.postMessage(await run(workerData));
}
