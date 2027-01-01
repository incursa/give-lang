// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import assert from "node:assert/strict";
import {readFileSync, writeFileSync} from "node:fs";
import {gzipSync} from "node:zlib";
import {Worker} from "node:worker_threads";
import {once} from "node:events";
import {join} from "node:path";
import {pathToFileURL} from "node:url";
import {createCompiler} from "./host.mjs";
import {loadProgram} from "./playground.mjs";

// Execute the exact offline worker payload in a fresh realm. This also
// catches missing embedded resources and classic-script bundling errors.
async function checkWorker(html) {
    const code = html.match(/<script id="worker" type="text\/plain">([\s\S]*?)<\/script>/)?.[1];
    assert.ok(code);
    const thread = new Worker(`
        const {parentPort} = require("node:worker_threads");
        const self = {postMessage: (data, transfer) => parentPort.postMessage(data, transfer)};
        ${code}
        parentPort.on("message", data => self.onmessage({data}));
    `, {eval: true});
    async function edit(source, args = []) {
        const response = once(thread, "message", {signal: AbortSignal.timeout(60000)});
        thread.postMessage({source, args});
        const [result] = await response;
        assert.equal(result.problem, undefined, source);
        return result;
    }
    try {
        const sample = "int main(int x){return x*2;}";
        const valid = await edit(sample, [21]);
        assert.deepEqual(valid.result, {status: 0, value: 42, error: null});
        assert.equal((await loadProgram(valid.bytes)).main(-3), -6);
        const reserved = "/*🎸*/ int Sum(int a,int b){return a+b;} int main(){return Sum(7,3);}";
        assert.deepEqual(await edit(reserved), {offset: reserved.indexOf("Sum")});
        assert.deepEqual(await edit(sample), {arity: 1});
        const overflow = await edit(sample, [2147483647]);
        assert.equal(overflow.result.error, "Overflow");
        const requirement = "int main(int x){return Require(x>0,42/x);}";
        const failed = await edit(requirement, [0]);
        assert.deepEqual(failed.result, {status: 4, value: 0, error: "Contract"});
        assert.equal((await edit(requirement, [2])).result.value, 21);
        const projected = await edit("record Box<T>{T item;} int main(int n){return Box<int>(Recover(1/n,42)).item;}", [0]);
        assert.deepEqual(projected.result, {status: 0, value: 42, error: null});
        const update = await edit("int main(int n){int[] a=Append(int[](),n);var b=ReplaceAt(a,0,42);return a[^1]+b[0];}", [5]);
        assert.deepEqual(update.result, {status: 0, value: 47, error: null});
        assert.equal((await loadProgram(update.bytes)).main(-41), 1);
        const bounds = await edit("int main(int n){return Append(int[](),1)[^n];}", [0]);
        assert.deepEqual(bounds.result, {status: 3, value: 0, error: "Bounds"});
        const corrected = await edit("int main(){return 617;}");
        assert.equal(corrected.result.value, 617);
        assert.equal((await loadProgram(corrected.bytes)).main(), 617);
        console.log("Offline worker compiled edits, rejected invalid input and returned executable download bytes.");
    } finally {
        await thread.terminate();
    }
}

const work = process.argv[2];
const read = name => readFileSync(join(work, name));
if (process.argv[3] === "--validate") {
    const bytes = read("output.wasm");
    const exports = WebAssembly.Module.exports(new WebAssembly.Module(bytes));
    if (exports.length === 1 || exports.some(e => e.name === "memory")) {
        const {bind} = await import("../../ConsolePortable/GiveConsole.mjs");
        const run = bind(bytes);
        console.log(`Validated Console module with ${run.length} input(s).`);
    } else {
        const program = await loadProgram(bytes);
        console.log(`Validated import-free module with ${program.arity} input(s).`);
    }
} else {
    const programs = new Map();
    const tests = JSON.parse(read("cases.json"));
    const statuses = [0, 0, 0, 0, 0, 0];
    for (const {File, Arguments, Status, Expected} of tests) {
        if (!programs.has(File)) programs.set(File, await loadProgram(read(File)));
        const program = programs.get(File);
        const result = program.evaluate(...Arguments);
        const context = `${File}(${Arguments.join(", ")})`;
        assert.deepEqual([result.status, result.value], [Status, Expected], context);
        if (Status === 0) assert.equal(program.main(...Arguments), Expected, context);
        else assert.throws(() => program.main(...Arguments), WebAssembly.RuntimeError, context);
        statuses[Status]++;
    }
    assert.ok(statuses.slice(0, process.argv.includes("--standard-library") ? 6 : 5).every(n => n > 0));
    const identity = programs.get("identity.wasm");
    for (const args of [[], [0, 1], [1.5], [NaN], ["123"], [2147483648], [-2147483649]])
        assert.throws(() => identity.evaluate(...args), RangeError);
    await assert.rejects(loadProgram(read("identity.wasm").subarray(0, -1)), /Invalid WebAssembly/);
    await assert.rejects(loadProgram(read("digit.wasm")), /main and run/);
    console.log(`Node matched all ${tests.length} calls across ${programs.size} Give-emitted modules. ` +
        `Success, overflow, division by zero, bounds, contract, invalid value: ${statuses.join(", ")}.`);

    // These are independent positive controls for the three existing backends.
    function control(name) {
        return new WebAssembly.Instance(new WebAssembly.Module(read(name))).exports;
    }
    const digit = control("digit.wasm");
    const compile = createCompiler(JSON.parse(read("browser.json")), digit, control("integers.wasm"));
    const sources = JSON.parse(read("sources.json"));
    for (const {source, file, offset} of sources) {
        const result = compile(source);
        assert.equal(result.offset, offset, source);
        assert.deepEqual(Buffer.from(result.bytes), file ? read(file) : Buffer.alloc(0), source);
    }
    console.log(`Browser adapter matched all ${sources.length} compiler outputs and refusal offsets.`);
    const edges = [-2147483648, -8193, -8192, -65, -64, -1, 0, 63, 64, 127, 128, 8192, 2147483647];
    for (const n of edges)
        assert.deepEqual(digit.run(n), [0, (n & 127) | (n < -64 || n > 63 ? 128 : 0)]);
    assert.equal(control("contacts.wasm").evaluate(0), 21);
    const add = control("add.wasm");
    assert.equal(add["Increment.3"](4, add["Increment.2"](0, 0)), 7);
    console.log("ConsoleWasm signed digit, WasmEmitter contacts and PlanWasm add controls passed.");

    const browser = process.argv.includes("--browser");
    if (browser) {
        const artifact = name => import(pathToFileURL(join(work, name)));
        const {instantiateBrowserWasm} = await artifact("BrowserWasm.mjs");
        const {createWasmCompiler} = await artifact("compiler.mjs");
        const image = read("compiler.wasm"), diagnostics = read("offset.wasm");
        const start = (a, b) => createWasmCompiler(instantiateBrowserWasm, a, b);
        assert.throws(() => start(diagnostics, image), /signature/);
        assert.throws(() => start(image.subarray(0, -1), diagnostics), WebAssembly.CompileError);
        assert.throws(() => start(read("identity.wasm"), diagnostics), /browser compiler entry/);
        const compiled = start(image, diagnostics);
        assert.throws(() => compiled("\ud800"), /status 5/);
        for (const {source, file, offset} of sources) {
            const result = compiled(source);
            assert.equal(result.offset, offset, source);
            assert.deepEqual(Buffer.from(result.bytes), file ? read(file) : Buffer.alloc(0), source);
        }
        // A failed edit and changes to the caller's buffer can't affect a later compilation.
        const first = sources[0];
        compiled(first.source).bytes.fill(0);
        assert.deepEqual(Buffer.from(compiled(first.source).bytes), read(first.file));
        console.log(`BrowserWasm compiler matched all ${sources.length} outputs and rejection offsets.`);
    } else {
        console.log("Package adapter only. Supply -BrowserBackend to compile the compiler to Wasm.");
    }

    const standalone = process.argv.includes("--standalone");
    if (standalone) {
        const {createStandaloneCompiler} = await import(pathToFileURL(join(work, "BrowserWasm.Standalone.mjs")));
        const module = await WebAssembly.compile(read("give-compiler.wasm"));
        assert.deepEqual(WebAssembly.Module.imports(module), []);
        assert.deepEqual(WebAssembly.Module.customSections(module, "give.browser.values"), []);
        const direct = createStandaloneCompiler(module);
        if (process.argv.includes("--diagnostics")) {
            const {checkDiagnostics} = await import("./diagnostics.mjs");
            await checkDiagnostics(module, direct);
        }
        assert.throws(() => createStandaloneCompiler(new WebAssembly.Module(read("compiler.wasm"))), /import-free/);
        assert.throws(() => direct("\ud800"), /Unicode/);
        const prefix = "/*" + "字".repeat((1 << 20) + 1) + "🎸*/";
        const identity = "int main(int n){return n;}";
        const saved = direct(prefix + identity);
        assert.deepEqual(saved.bytes, direct(identity).bytes);
        assert.equal((await loadProgram(saved.bytes)).main(7), 7);
        const broken = prefix + identity.replace("return n", "return missing");
        const rejected = direct(broken);
        assert.equal(rejected.bytes.length, 0);
        assert.equal(rejected.offset, broken.indexOf("missing"));
        assert.deepEqual(direct(identity).bytes, saved.bytes);
        const {run, memory} = new WebAssembly.Instance(module).exports;
        const window = new Uint8Array(memory.buffer);
        window.set([0xf0, 0x80, 0x80, 0x80]);
        assert.deepEqual(run(4), [5, 0]);
        assert.deepEqual(run(-1), [5, 0]);
        assert.deepEqual(run(window.length + 1), [5, 0]);
        assert.equal(memory.grow(1), 16);
        assert.deepEqual(run(memory.buffer.byteLength + 1), [5, 0]);
        // A chain emits linear code. Holding every prefix used to exhaust
        // the compiler's byte column before the program could run.
        for (const count of [256, 512, 4096]) {
            const source = "int main(int x){return x" + "+1".repeat(count) + ";}";
            const {bytes, offset} = direct(source);
            assert.equal(offset, -1);
            const chain = await loadProgram(bytes);
            assert.equal(chain.main(1), count + 1);
            assert.equal(chain.evaluate(2147483647).status, 1);
        }
        const emitted = new Map();
        for (const {source, file, offset} of sources) {
            const result = direct(source);
            assert.equal(result.offset, offset, source);
            assert.deepEqual(Buffer.from(result.bytes), file ? read(file) : Buffer.alloc(0), source);
            if (file) emitted.set(file, await loadProgram(result.bytes));
        }
        for (const {File, Arguments, Status, Expected} of tests) {
            const result = emitted.get(File).evaluate(...Arguments);
            assert.deepEqual([result.status, result.value], [Status, Expected], File);
        }
        console.log(`Import-free Give compiler matched ${sources.length} edits and ${tests.length} program calls.`);
    }

    if (process.argv.includes("--page")) {
        const {compilerNotices} = await import("../../BrowserWasm/notices.mjs");
        const asset = name => readFileSync(new URL(name, import.meta.url), "utf8");
        const compressed = name => gzipSync(read(name)).toString("base64");
        let html = asset("page.html");
        let runtime;
        if (browser) {
            runtime = standalone ? read("BrowserWasm.Standalone.mjs").toString() :
                read("BrowserWasm.mjs").toString() + "\n" + read("compiler.mjs").toString();
            const note = standalone ?
                "The compiler has no imports. JavaScript copies the source and reads back the result." :
                "A JavaScript value host supplies text, bytes, columns and storage.";
            const entry = standalone ?
                `createStandaloneCompiler(await WebAssembly.compile(await expand("${compressed("give-compiler.wasm")}")))` :
                `createWasmCompiler(instantiateBrowserWasm,
        await expand("${compressed("compiler.wasm")}"), await expand("${compressed("offset.wasm")}"))`;
            html = html.replace(/<!-- GIVE_ENGINE -->[\s\S]*?<!-- GIVE_ENGINE_END -->/, () =>
                `<p>The Give lexer, parser, checker and emitter run as WebAssembly in a worker.
${note}
The generated program is a separate import-free Wasm module. No source is sent to a server.</p>`)
                .replace(/\/\* GIVE_START \*\/[\s\S]*?\/\* GIVE_START_END \*\//, () =>
                    `async function start() {
    async function expand(encoded) {
        const stream = new Blob([binary(encoded)]).stream().pipeThrough(new DecompressionStream("gzip"));
        return new Uint8Array(await new Response(stream).arrayBuffer());
    }
    return ${entry};
}`);
        } else {
            runtime = asset("host.mjs");
            html = html.replace("GIVE_PACKAGE", compressed("browser.json"))
                .replace("GIVE_DIGIT", read("digit.wasm").toString("base64"))
                .replace("GIVE_INTEGERS", read("integers.wasm").toString("base64"));
        }
        const code = runtime + "\n" + asset("playground.mjs");
        html = html.replace("/* GIVE_RUNTIME */", () => code.replace(/^export /gm, ""));
        // The offline page may be the only file distributed. Keep attribution outside the worker.
        const notices = [...compilerNotices].map(([name, bytes]) => {
            const text = bytes.toString("utf8").replaceAll("&", "&amp;").replaceAll("<", "&lt;").replaceAll(">", "&gt;");
            return `<h2>${name}</h2><pre>${text}</pre>`;
        }).join("\n");
        html = html.replace("<!-- GIVE_NOTICES -->", () =>
            `<details><summary>Licenses and notices</summary>\n${notices}\n</details>`);
        assert.ok(html.includes(notices), "Missing compiler notices in offline page.");
        assert.doesNotMatch(html, /GIVE_PACKAGE|GIVE_DIGIT|GIVE_INTEGERS|GIVE_RUNTIME/);
        if (browser) assert.doesNotMatch(html, /packageData|createCompiler\(/);
        if (standalone) assert.doesNotMatch(html, /instantiateBrowserWasm|createWasmCompiler/);
        await checkWorker(html);
        writeFileSync(join(work, "playground.html"), html, {flag: "wx"});
    }
}
